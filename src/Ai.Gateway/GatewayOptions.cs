namespace Ai.Gateway;

/// <summary>Bound from the "Gateway" config section. Secrets belong in appsettings.Local.json or env vars.</summary>
public sealed class GatewayOptions
{
    /// <summary>Upstream providers by name, e.g. "openai".</summary>
    public Dictionary<string, ProviderOptions> Providers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Model aliases clients may ask for, mapped to a provider and upstream model, with prices.</summary>
    public Dictionary<string, ModelRoute> Models { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Virtual keys handed to clients. The real provider keys are never given out.</summary>
    public List<VirtualKey> Keys { get; set; } = [];

    /// <summary>Bearer token for /admin endpoints. Empty disables them.</summary>
    public string? AdminKey { get; set; }

    /// <summary>Upstream request timeout.</summary>
    public int UpstreamTimeoutSeconds { get; set; } = 120;
}

public sealed class ProviderOptions
{
    /// <summary>OpenAI-compatible base URL, e.g. https://api.openai.com/v1 (Azure OpenAI v1 endpoints also fit).</summary>
    public string BaseUrl { get; set; } = "";
    public string? ApiKey { get; set; }
}

public sealed class ModelRoute
{
    public string Provider { get; set; } = "";
    /// <summary>Model name sent upstream. Lets you swap models without touching clients.</summary>
    public string UpstreamModel { get; set; } = "";
    /// <summary>USD per million input (prompt) tokens.</summary>
    public decimal InputPerMillion { get; set; }
    /// <summary>USD per million output (completion) tokens.</summary>
    public decimal OutputPerMillion { get; set; }
}

public sealed class VirtualKey
{
    public string Key { get; set; } = "";
    /// <summary>Who/what the key is for. Shows up in logs and usage, never the key itself.</summary>
    public string Name { get; set; } = "";
    public string[] AllowedModels { get; set; } = [];
    /// <summary>Spend cap in USD for the life of the process. 0 or less = blocked.</summary>
    public decimal BudgetUsd { get; set; }
    public bool Disabled { get; set; }
}
