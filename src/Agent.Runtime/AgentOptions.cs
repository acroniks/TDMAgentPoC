namespace Agent.Runtime;

public sealed class ModelOptions
{
    /// <summary>"openai" = any OpenAI-compatible endpoint (LiteLLM, the Rust gateway). "scripted" = offline fake.</summary>
    public string Provider { get; set; } = "openai";
    /// <summary>Base URL of the gateway's OpenAI-compatible API, e.g. http://localhost:5170/v1 for Ai.Gateway.</summary>
    public string BaseUrl { get; set; } = "http://localhost:5170/v1";
    /// <summary>Gateway virtual key. Prefer setting via env var Model__ApiKey rather than in a file.</summary>
    public string? ApiKey { get; set; }
    /// <summary>Model name as the gateway knows it.</summary>
    public string Model { get; set; } = "gpt-4o-mini";
}

public sealed class McpOptions
{
    public string Url { get; set; } = "http://localhost:5180/mcp";
}

public sealed class AgentOptions
{
    /// <summary>The requestor. Sent to the MCP server as X-Tdm-User. Prompted for if empty.</summary>
    public string? User { get; set; }
    /// <summary>Upper bound on model→tool→model rounds in one user turn, so a confused model can't loop forever.</summary>
    public int MaxToolRounds { get; set; } = 8;
    /// <summary>
    /// "ask" (default) prompts the user. "approve-all" / "deny-all" answer automatically,
    /// for scripted tests and evals only. Never use approve-all with real users.
    /// </summary>
    public string ApprovalMode { get; set; } = "ask";
    /// <summary>Tools that need approval even if the server marks them read-only.</summary>
    public string[] AlwaysConfirm { get; set; } = [];
    /// <summary>Tools that never need approval even if the server marks them as changing data.</summary>
    public string[] NeverConfirm { get; set; } = [];
}
