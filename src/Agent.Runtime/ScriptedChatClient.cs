using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Agent.Runtime;

/// <summary>
/// A keyword-matching stand-in for a real model, so the loop, MCP connection and approval gate
/// can be exercised with no gateway or API key. It is NOT smart: one tool call per request,
/// then it echoes the tool result. Select it with Model:Provider = "scripted".
/// </summary>
public sealed partial class ScriptedChatClient : IChatClient
{
    private int _callId;

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
    {
        var last = messages.Last();

        // After a tool ran, "summarise" by echoing its result.
        if (last.Role == ChatRole.Tool)
        {
            var result = last.Contents.OfType<FunctionResultContent>().FirstOrDefault()?.Result?.ToString() ?? "";
            return Reply(new ChatMessage(ChatRole.Assistant, $"(scripted) Tool result:\n{result}"));
        }

        var text = last.Text;
        var lower = text.ToLowerInvariant();
        var call = PlanCall(text, lower);
        return Reply(call is null
            ? new ChatMessage(ChatRole.Assistant,
                "(scripted) I only understand simple requests, e.g. \"find a qa customer with 2 chequing accounts\", " +
                "\"reserve CUST-0001\", \"what do I have reserved\", \"release RES-0003\", \"create a customer in qa\".")
            : new ChatMessage(ChatRole.Assistant, [call]));
    }

    private FunctionCallContent? PlanCall(string text, string lower)
    {
        var resIds = ResId().Matches(text).Select(m => m.Value.ToUpperInvariant()).ToList();
        var custIds = CustId().Matches(text).Select(m => m.Value.ToUpperInvariant()).ToList();
        var env = Env().Match(lower) is { Success: true } e ? Capitalise(e.Value) : null;

        if (lower.Contains("release") && resIds.Count > 0)
            return Call("release_reservation", new() { ["reservationIds"] = resIds });

        if (lower.Contains("reserv") && custIds.Count > 0)
            return Call("reserve_records", new() { ["customerIds"] = custIds, ["purpose"] = "Scripted demo" });

        if (lower.Contains("reserved") || lower.Contains("my reservations") || lower.Contains("holding"))
            return Call("list_my_reservations", new() { ["includeHistory"] = lower.Contains("history") });

        if (lower.Contains("create"))
            return Call("create_customer", new()
            {
                ["firstName"] = "Script", ["lastName"] = "Testcase", ["dateOfBirth"] = "1990-01-01",
                ["province"] = "ON", ["environment"] = env ?? "Qa",
                ["accounts"] = new[] { new Dictionary<string, object?> { ["type"] = "Chequing", ["balance"] = 100 } },
            });

        if (lower.Contains("find") || lower.Contains("search") || lower.Contains("customer"))
        {
            var args = new Dictionary<string, object?>();
            if (env is not null) args["environment"] = env;
            if (AccountType().Match(lower) is { Success: true } a)
                args["accountType"] = a.Value switch
                {
                    "credit card" => "CreditCard", "line of credit" => "LineOfCredit", var v => Capitalise(v),
                };
            if (Count().Match(lower) is { Success: true } n)
                args["minAccounts"] = n.Value switch { "one" => 1, "two" => 2, "three" => 3, var v => int.Parse(v) };
            return Call("find_customers", args);
        }

        return null;
    }

    private FunctionCallContent Call(string name, Dictionary<string, object?> args) => new($"call_{++_callId}", name, args);

    private static Task<ChatResponse> Reply(ChatMessage m) =>
        Task.FromResult(new ChatResponse(m) { Usage = new UsageDetails { InputTokenCount = 0, OutputTokenCount = 0 } });

    private static string Capitalise(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    [GeneratedRegex(@"\bRES-\d+\b", RegexOptions.IgnoreCase)] private static partial Regex ResId();
    [GeneratedRegex(@"\bCUST-\d+\b", RegexOptions.IgnoreCase)] private static partial Regex CustId();
    [GeneratedRegex(@"\b(dev|qa|uat|prod|production)\b")] private static partial Regex Env();
    [GeneratedRegex(@"chequing|savings|credit card|mortgage|line of credit")] private static partial Regex AccountType();
    [GeneratedRegex(@"\b(one|two|three|\d+)\b(?=\s+\w*\s*(chequing|savings|credit|mortgage|line|account))")] private static partial Regex Count();

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var update in (await GetResponseAsync(messages, options, ct)).ToChatResponseUpdates())
            yield return update;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
}
