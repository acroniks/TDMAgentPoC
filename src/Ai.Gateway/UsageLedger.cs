using System.Collections.Concurrent;

namespace Ai.Gateway;

public sealed record KeyUsage(string KeyName, long Requests, long InputTokens, long OutputTokens, decimal SpendUsd, decimal BudgetUsd)
{
    public decimal RemainingUsd => Math.Max(0, BudgetUsd - SpendUsd);
}

/// <summary>
/// Running spend per virtual key. In memory, so a restart resets budgets: fine for a POC,
/// swap for a database table before anyone relies on the numbers.
/// </summary>
public sealed class UsageLedger
{
    private readonly ConcurrentDictionary<string, KeyUsage> _usage = new();

    public KeyUsage Get(VirtualKey key) =>
        _usage.GetOrAdd(key.Name, _ => new KeyUsage(key.Name, 0, 0, 0, 0, key.BudgetUsd)) with { BudgetUsd = key.BudgetUsd };

    /// <summary>
    /// Checked before forwarding. Requests already in flight can push spend slightly past the cap;
    /// acceptable for a soft budget, not for billing.
    /// </summary>
    public bool HasBudget(VirtualKey key) => Get(key).SpendUsd < key.BudgetUsd;

    public KeyUsage Record(VirtualKey key, long inputTokens, long outputTokens, decimal costUsd) =>
        _usage.AddOrUpdate(key.Name,
            _ => new KeyUsage(key.Name, 1, inputTokens, outputTokens, costUsd, key.BudgetUsd),
            (_, u) => u with
            {
                Requests = u.Requests + 1,
                InputTokens = u.InputTokens + inputTokens,
                OutputTokens = u.OutputTokens + outputTokens,
                SpendUsd = u.SpendUsd + costUsd,
            });

    public IReadOnlyList<KeyUsage> All(IEnumerable<VirtualKey> keys) => keys.Select(Get).ToList();
}
