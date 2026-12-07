using ModelContextProtocol.Client;

namespace Agent.Runtime;

/// <summary>Answers every approval the same way. For automated tests and evals only.</summary>
public sealed class FixedApprover(bool answer) : IApprover
{
    public Task<bool> ApproveAsync(McpClientTool tool, IDictionary<string, object?> arguments, CancellationToken ct)
    {
        ConsoleUi.WriteLine(answer ? ConsoleColor.DarkGreen : ConsoleColor.DarkYellow,
            $"  [auto-{(answer ? "approved" : "denied")}] {tool.Name} {AgentLoop.Describe(arguments)}");
        return Task.FromResult(answer);
    }
}

/// <summary>
/// Decides which tool calls need the user's approval before they run.
/// Default comes from the MCP server's own annotations: read-only tools run freely,
/// anything else (reserve, create, release) needs a yes. Config can override per tool.
/// </summary>
public sealed class ApprovalPolicy(AgentOptions options)
{
    public bool RequiresApproval(McpClientTool tool)
    {
        if (options.AlwaysConfirm.Contains(tool.Name, StringComparer.OrdinalIgnoreCase)) return true;
        if (options.NeverConfirm.Contains(tool.Name, StringComparer.OrdinalIgnoreCase)) return false;

        // Missing annotations = unknown = treat as changing data. Fail safe.
        return tool.ProtocolTool.Annotations?.ReadOnlyHint != true;
    }
}
