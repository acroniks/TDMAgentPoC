using System.ClientModel;
using Agent.Runtime;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using ModelContextProtocol.Client;
using OpenAI;

// Config: appsettings.json < appsettings.Local.json (git-ignored) < env vars (Model__ApiKey) < --Model:Provider=scripted
var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: false)
    .AddJsonFile("appsettings.Local.json", optional: true)
    .AddEnvironmentVariables()
    .AddCommandLine(args)
    .Build();

var modelOptions = config.GetSection("Model").Get<ModelOptions>() ?? new();
var mcpOptions = config.GetSection("Mcp").Get<McpOptions>() ?? new();
var agentOptions = config.GetSection("Agent").Get<AgentOptions>() ?? new();

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

// ---- Who is asking. In a real deployment this comes from the requestor's login, not a prompt. ----
var user = agentOptions.User;
if (string.IsNullOrWhiteSpace(user))
{
    Console.Write($"TDM user ID [{Environment.UserName}]: ");
    var typed = Console.ReadLine()?.Trim();
    user = string.IsNullOrEmpty(typed) ? Environment.UserName : typed;
}

// ---- Branch 1: actions, via the MCP server. The runtime (not the model) sets the user header. ----
McpClient mcp;
try
{
    mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(mcpOptions.Url),
        Name = "tdm",
        AdditionalHeaders = new Dictionary<string, string> { ["X-Tdm-User"] = user },
    }), cancellationToken: cts.Token);
}
catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
{
    ConsoleUi.WriteLine(ConsoleColor.Red, $"Could not reach the MCP server at {mcpOptions.Url}: {e.Message}");
    return 1;
}
await using var _ = mcp;
var tools = await mcp.ListToolsAsync(cancellationToken: cts.Token);

// ---- Branch 2: the model, via the gateway (any OpenAI-compatible endpoint). ----
IChatClient chat = modelOptions.Provider.ToLowerInvariant() switch
{
    "scripted" => new ScriptedChatClient(),
    "openai" => new OpenAIClient(
            new ApiKeyCredential(string.IsNullOrWhiteSpace(modelOptions.ApiKey) ? "no-key" : modelOptions.ApiKey),
            new OpenAIClientOptions { Endpoint = new Uri(modelOptions.BaseUrl) })
        .GetChatClient(modelOptions.Model)
        .AsIChatClient(),
    var other => throw new InvalidOperationException($"Unknown Model:Provider '{other}'. Use 'openai' or 'scripted'."),
};

var policy = new ApprovalPolicy(agentOptions);
var ui = new ConsoleUi();
var systemPrompt = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "SystemPrompt.md")).Replace("{{user}}", user);
IApprover approver = agentOptions.ApprovalMode.ToLowerInvariant() switch
{
    "ask" => ui,
    "approve-all" => new FixedApprover(true),
    "deny-all" => new FixedApprover(false),
    var other => throw new InvalidOperationException($"Unknown Agent:ApprovalMode '{other}'. Use ask, approve-all or deny-all."),
};
if (approver is FixedApprover)
    ConsoleUi.WriteLine(ConsoleColor.Magenta, $"ApprovalMode={agentOptions.ApprovalMode}: approvals are automatic (testing only).");
var agent = new AgentLoop(chat, [.. tools], policy, approver, ui, agentOptions, systemPrompt);

// ---- Console front end ----
ConsoleUi.WriteLine(ConsoleColor.Cyan, $"TDM agent  |  user: {user}  |  model: {(modelOptions.Provider == "scripted" ? "scripted (offline)" : $"{modelOptions.Model} via {modelOptions.BaseUrl}")}");
ConsoleUi.WriteLine(ConsoleColor.Cyan, $"MCP: {mcpOptions.Url}  |  tools: {string.Join(", ", tools.Select(t => policy.RequiresApproval(t) ? t.Name + "*" : t.Name))}");
ConsoleUi.WriteLine(ConsoleColor.DarkGray, "* = asks for your approval.  Commands: /reset  /usage  /exit");

while (!cts.IsCancellationRequested)
{
    ConsoleUi.Write(ConsoleColor.Green, "\nyou> ");
    var input = Console.ReadLine();
    if (input is null || input.Trim() is "/exit" or "/quit") break;
    if (string.IsNullOrWhiteSpace(input)) continue;
    if (input.Trim() == "/reset") { agent.Reset(); ConsoleUi.WriteLine(ConsoleColor.DarkGray, "(conversation cleared)"); continue; }
    if (input.Trim() == "/usage") { ConsoleUi.WriteLine(ConsoleColor.DarkGray, ui.UsageSummary); continue; }

    try
    {
        var reply = await agent.RunTurnAsync(input, cts.Token);
        ConsoleUi.Write(ConsoleColor.Cyan, "\nagent> ");
        Console.WriteLine(reply);
    }
    catch (OperationCanceledException) { break; }
    // Gateway/model errors: bad key, budget exceeded, gateway down. Report and keep the session alive.
    // The OpenAI client wraps repeated failures from its retry policy in an AggregateException.
    catch (Exception e) when (ModelError(e) is { } inner)
    {
        ConsoleUi.WriteLine(ConsoleColor.Red, inner switch
        {
            ClientResultException { Status: > 0 } c => $"Model call failed ({c.Status}): {c.Message}",
            _ => $"Could not reach the model gateway at {modelOptions.BaseUrl}: {inner.Message}",
        });
    }
}

return 0;

static Exception? ModelError(Exception e) => e switch
{
    AggregateException a => a.InnerExceptions.Select(ModelError).FirstOrDefault(x => x is not null),
    ClientResultException or HttpRequestException => e,
    _ => null,
};
