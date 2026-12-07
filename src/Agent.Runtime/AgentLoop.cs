using System.Text.Json;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Agent.Runtime;

/// <summary>Asks the human whether a proposed tool call may run.</summary>
public interface IApprover
{
    Task<bool> ApproveAsync(McpClientTool tool, IDictionary<string, object?> arguments, CancellationToken ct);
}

/// <summary>Where the loop reports what it's doing. Console for now; tracing later (plan step 6).</summary>
public interface IAgentObserver
{
    void ToolCalling(string name, IDictionary<string, object?> arguments);
    void ToolResult(string name, bool isError, string text);
    void ToolDeclined(string name);
    void ModelUsage(UsageDetails? usage);
}

/// <summary>
/// The agent loop. One instance per conversation. It owns the chat history and the two
/// connections: the chat client (model, via the gateway) and the MCP tools (actions, via the MCP server).
/// The model only ever *asks* for tool calls; this class decides whether to run them.
/// </summary>
public sealed class AgentLoop(
    IChatClient chat,
    IReadOnlyList<McpClientTool> tools,
    ApprovalPolicy policy,
    IApprover approver,
    IAgentObserver observer,
    AgentOptions options,
    string systemPrompt)
{
    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false };

    private readonly Dictionary<string, McpClientTool> _tools = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
    private readonly List<ChatMessage> _history = [new(ChatRole.System, systemPrompt)];
    private readonly ChatOptions _chatOptions = new() { Tools = [.. tools] };

    public void Reset() => _history.RemoveRange(1, _history.Count - 1);

    /// <summary>Runs one user turn to completion and returns the model's final reply.</summary>
    public async Task<string> RunTurnAsync(string userInput, CancellationToken ct)
    {
        _history.Add(new ChatMessage(ChatRole.User, userInput));

        for (var round = 0; round < options.MaxToolRounds; round++)
        {
            var response = await chat.GetResponseAsync(_history, _chatOptions, ct);
            observer.ModelUsage(response.Usage);
            _history.AddMessages(response);

            var calls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToList();
            if (calls.Count == 0)
                return response.Text;

            var results = new List<AIContent>();
            foreach (var call in calls)
                results.Add(new FunctionResultContent(call.CallId, await ExecuteAsync(call, ct)));
            _history.Add(new ChatMessage(ChatRole.Tool, results));
        }

        return $"(Stopped: reached the limit of {options.MaxToolRounds} tool rounds for one request. Try rephrasing or splitting it up.)";
    }

    private async Task<string> ExecuteAsync(FunctionCallContent call, CancellationToken ct)
    {
        var args = call.Arguments ?? new Dictionary<string, object?>();

        if (!_tools.TryGetValue(call.Name, out var tool))
        {
            observer.ToolResult(call.Name, isError: true, "unknown tool");
            return $"Error: there is no tool named '{call.Name}'. Available: {string.Join(", ", _tools.Keys)}.";
        }

        if (policy.RequiresApproval(tool) && !await approver.ApproveAsync(tool, args, ct))
        {
            observer.ToolDeclined(tool.Name);
            return "The user declined this action, so it was not performed. Do not retry it. " +
                   "Ask the user what they would like to do instead.";
        }

        observer.ToolCalling(tool.Name, args);
        try
        {
            var readOnlyArgs = args as IReadOnlyDictionary<string, object?> ?? new Dictionary<string, object?>(args);
            var result = await tool.CallAsync(readOnlyArgs, cancellationToken: ct);
            var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));
            var isError = result.IsError == true;
            observer.ToolResult(tool.Name, isError, text);
            return isError ? $"Error: {text}" : text;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Transport failures etc. Tell the model plainly rather than crashing the conversation.
            observer.ToolResult(tool.Name, isError: true, e.Message);
            return $"Error: the tool call failed before reaching the server ({e.GetType().Name}). Tell the user and do not retry.";
        }
    }

    public static string Describe(IDictionary<string, object?> args) => JsonSerializer.Serialize(args, Compact);
}
