using Microsoft.Extensions.Options;
using ModelContextProtocol;

namespace Tdm.McpServer;

/// <summary>
/// Hard limits enforced in code, whatever the model asks for. Configured under "Guardrails".
/// </summary>
public sealed class GuardrailOptions
{
    /// <summary>
    /// No default on purpose: config binding appends to an initialised array rather than replacing it,
    /// and a guardrail should fail closed. Startup fails if this is empty (see Program.cs).
    /// </summary>
    public string[] AllowedEnvironments { get; set; } = [];
    public int MaxSearchResults { get; set; } = 10;
    public int MaxReservePerCall { get; set; } = 5;
    public int MaxAccountsPerCustomer { get; set; } = 5;
    public int MaxReservationDays { get; set; } = 14;
}

public sealed class Guardrails(IOptions<GuardrailOptions> options)
{
    private readonly GuardrailOptions _o = options.Value;

    public GuardrailOptions Options => _o;

    public string AllowedList => string.Join(", ", _o.AllowedEnvironments);

    public bool IsAllowed(string environment) =>
        _o.AllowedEnvironments.Contains(environment.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns the environment in its canonical casing, or throws if it isn't allowlisted.</summary>
    public string RequireAllowedEnvironment(string? environment)
    {
        if (string.IsNullOrWhiteSpace(environment))
            throw Blocked($"An environment is required. Allowed: {AllowedList}.");

        var match = _o.AllowedEnvironments.FirstOrDefault(e => e.Equals(environment.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw Blocked(
            $"Environment '{environment}' is not allowed. This tool only works with test environments: {AllowedList}. " +
            "Do not retry with a different spelling; tell the user the request was refused.");
    }

    public int ClampSearchLimit(int? requested) => Math.Clamp(requested ?? 5, 1, _o.MaxSearchResults);

    /// <summary>Caps how many records one call may touch. <paramref name="action"/> is e.g. "reserved".</summary>
    public void RequireBatchSize(int count, string action)
    {
        if (count < 1) throw Blocked($"Provide at least one ID to be {action}.");
        if (count > _o.MaxReservePerCall)
            throw Blocked($"At most {_o.MaxReservePerCall} records can be {action} per call; {count} were requested. " +
                          "Ask the user to narrow the request.");
    }

    public static McpException Blocked(string message) => new($"Blocked by guardrail: {message}");
}
