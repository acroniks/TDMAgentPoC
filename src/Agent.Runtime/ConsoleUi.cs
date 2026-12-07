using System.Text.Json;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;

namespace Agent.Runtime;

/// <summary>Console front end: shows tool activity and asks for approval.</summary>
public sealed class ConsoleUi : IApprover, IAgentObserver
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private long _inputTokens, _outputTokens;

    public Task<bool> ApproveAsync(McpClientTool tool, IDictionary<string, object?> arguments, CancellationToken ct)
    {
        var title = tool.ProtocolTool.Annotations?.Title ?? tool.Name;
        var destructive = tool.ProtocolTool.Annotations?.DestructiveHint == true;

        WriteLine(ConsoleColor.Yellow, $"\n  The agent wants to: {title}  ({tool.Name}){(destructive ? "  [destructive]" : "")}");
        foreach (var line in JsonSerializer.Serialize(arguments, Pretty).Split('\n'))
            WriteLine(ConsoleColor.Yellow, "    " + line);

        while (true)
        {
            Write(ConsoleColor.Yellow, "  Allow? [y/n] ");
            var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
            if (answer is "y" or "yes") return Task.FromResult(true);
            if (answer is "n" or "no" or null) return Task.FromResult(false);
        }
    }

    public void ToolCalling(string name, IDictionary<string, object?> arguments) =>
        WriteLine(ConsoleColor.DarkGray, $"  → {name} {AgentLoop.Describe(arguments)}");

    public void ToolResult(string name, bool isError, string text)
    {
        var preview = text.ReplaceLineEndings(" ");
        if (preview.Length > 160) preview = preview[..160] + "…";
        WriteLine(isError ? ConsoleColor.Red : ConsoleColor.DarkGray, $"  ← {name} {(isError ? "ERROR " : "")}{preview}");
    }

    public void ToolDeclined(string name) => WriteLine(ConsoleColor.DarkYellow, $"  ✗ {name} declined by user");

    public void ModelUsage(UsageDetails? usage)
    {
        _inputTokens += usage?.InputTokenCount ?? 0;
        _outputTokens += usage?.OutputTokenCount ?? 0;
    }

    public string UsageSummary => $"tokens this session: {_inputTokens} in / {_outputTokens} out";

    public static void WriteLine(ConsoleColor color, string text) { Write(color, text); Console.WriteLine(); }

    public static void Write(ConsoleColor color, string text)
    {
        var old = Console.ForegroundColor;
        Console.ForegroundColor = color;
        Console.Write(text);
        Console.ForegroundColor = old;
    }
}
