using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace Ai.Gateway;

/// <summary>
/// OpenAI-compatible endpoints. The body is forwarded as-is apart from the model name, so tools,
/// response_format, temperature etc. pass through without the gateway needing to understand them.
/// </summary>
public static class ChatCompletions
{
    public const string UpstreamClient = "upstream";

    public static void MapGatewayEndpoints(this WebApplication app)
    {
        app.MapPost("/v1/chat/completions", HandleAsync);
        app.MapGet("/v1/models", ListModels);
        app.MapGet("/admin/usage", AdminUsage);
    }

    private static async Task<IResult> HandleAsync(
        HttpContext ctx, IOptionsMonitor<GatewayOptions> options, UsageLedger ledger,
        IHttpClientFactory httpFactory, ILoggerFactory loggers, CancellationToken ct)
    {
        var log = loggers.CreateLogger("Gateway");
        var o = options.CurrentValue;
        var sw = Stopwatch.StartNew();
        ctx.Response.Headers["x-gateway-request-id"] = ctx.TraceIdentifier;

        // 1. Who is calling.
        if (Authenticate(ctx, o) is not { } key)
            return Error(401, "Invalid or missing gateway key. Send 'Authorization: Bearer <virtual key>'.", "invalid_request_error", "invalid_api_key");

        // 2. What they're asking for.
        JsonObject body;
        try { body = await JsonNode.ParseAsync(ctx.Request.Body, cancellationToken: ct) as JsonObject ?? throw new JsonException(); }
        catch (JsonException) { return Error(400, "Request body must be a JSON object.", "invalid_request_error", "invalid_json"); }

        var alias = body["model"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(alias))
            return Error(400, "'model' is required.", "invalid_request_error", "missing_model");
        if (body["stream"]?.GetValue<bool>() == true)
            return Error(400, "Streaming is not supported by this gateway yet. Send stream=false.", "invalid_request_error", "stream_not_supported");

        // 3. Is this key allowed to do it.
        if (!key.AllowedModels.Contains(alias, StringComparer.OrdinalIgnoreCase))
            return Log(log, key, alias, 403, sw, Error(403, $"Key '{key.Name}' may not use model '{alias}'. Allowed: {string.Join(", ", key.AllowedModels)}.", "permission_error", "model_not_allowed"));
        if (!o.Models.TryGetValue(alias, out var route) || !o.Providers.TryGetValue(route.Provider, out var provider))
            return Log(log, key, alias, 404, sw, Error(404, $"Model '{alias}' is not configured on this gateway.", "invalid_request_error", "model_not_found"));
        if (!ledger.HasBudget(key))
        {
            var u = ledger.Get(key);
            return Log(log, key, alias, 429, sw, Error(429, $"Budget exhausted for key '{key.Name}': spent ${u.SpendUsd:0.00####} of ${u.BudgetUsd:0.00####}.", "insufficient_quota", "budget_exceeded"));
        }
        if (string.IsNullOrWhiteSpace(provider.ApiKey))
            return Log(log, key, alias, 502, sw, Error(502, $"Provider '{route.Provider}' has no API key configured on the gateway.", "api_error", "provider_not_configured"));

        // 4. Forward with the real model name and the real key.
        body["model"] = route.UpstreamModel;
        using var upstreamReq = new HttpRequestMessage(HttpMethod.Post, provider.BaseUrl.TrimEnd('/') + "/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        upstreamReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey);

        HttpResponseMessage upstream;
        try
        {
            upstream = await httpFactory.CreateClient(UpstreamClient).SendAsync(upstreamReq, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning("Upstream {Provider} unreachable: {Error}", route.Provider, e.Message);
            return Log(log, key, alias, 502, sw, Error(502, $"Upstream provider '{route.Provider}' is unreachable or timed out.", "api_error", "upstream_unavailable"));
        }

        using (upstream)
        {
            var text = await upstream.Content.ReadAsStringAsync(ct);

            if (!upstream.IsSuccessStatusCode)
            {
                // A 401/403 from upstream means the *gateway's* key is wrong, not the caller's. Don't blame the client.
                if (upstream.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                {
                    log.LogError("Upstream {Provider} rejected the gateway's API key ({Status}).", route.Provider, (int)upstream.StatusCode);
                    return Log(log, key, alias, 502, sw, Error(502, $"The gateway's credentials for '{route.Provider}' were rejected. Contact the gateway owner.", "api_error", "upstream_auth_failed"));
                }
                // Other upstream errors (400 bad request, 429 rate limit, 5xx) are already OpenAI-shaped: pass through.
                Log(log, key, alias, (int)upstream.StatusCode, sw, null);
                return Results.Content(text, "application/json", Encoding.UTF8, (int)upstream.StatusCode);
            }

            // 5. Meter it.
            var (inputTokens, outputTokens) = ReadUsage(text);
            var cost = inputTokens * route.InputPerMillion / 1_000_000m + outputTokens * route.OutputPerMillion / 1_000_000m;
            var usage = ledger.Record(key, inputTokens, outputTokens, cost);

            ctx.Response.Headers["x-gateway-cost-usd"] = cost.ToString("0.000000");
            ctx.Response.Headers["x-gateway-budget-remaining-usd"] = usage.RemainingUsd.ToString("0.0000");
            log.LogInformation(
                "{RequestId} key={Key} model={Alias}->{Upstream} status=200 in={In} out={Out} cost=${Cost:0.000000} spent=${Spent:0.000000}/{Budget:0.00} {Ms}ms",
                ctx.TraceIdentifier, key.Name, alias, route.UpstreamModel, inputTokens, outputTokens, cost, usage.SpendUsd, key.BudgetUsd, sw.ElapsedMilliseconds);

            return Results.Content(text, "application/json", Encoding.UTF8, 200);
        }
    }

    private static IResult ListModels(HttpContext ctx, IOptionsMonitor<GatewayOptions> options)
    {
        if (Authenticate(ctx, options.CurrentValue) is not { } key)
            return Error(401, "Invalid or missing gateway key.", "invalid_request_error", "invalid_api_key");
        return Results.Ok(new
        {
            @object = "list",
            data = key.AllowedModels.Select(m => new { id = m, @object = "model", owned_by = "gateway" }),
        });
    }

    private static IResult AdminUsage(HttpContext ctx, IOptionsMonitor<GatewayOptions> options, UsageLedger ledger)
    {
        var o = options.CurrentValue;
        if (string.IsNullOrWhiteSpace(o.AdminKey)) return Results.NotFound();
        if (!FixedEquals(BearerToken(ctx), o.AdminKey))
            return Error(401, "Invalid admin key.", "invalid_request_error", "invalid_api_key");
        return Results.Ok(ledger.All(o.Keys));
    }

    private static VirtualKey? Authenticate(HttpContext ctx, GatewayOptions o)
    {
        var token = BearerToken(ctx);
        if (token is null) return null;
        // Compare against every key in constant time so timing doesn't leak which prefix matched.
        VirtualKey? match = null;
        foreach (var k in o.Keys)
            if (FixedEquals(token, k.Key)) match = k;
        return match is { Disabled: false } ? match : null;
    }

    private static string? BearerToken(HttpContext ctx)
    {
        var h = ctx.Request.Headers.Authorization.ToString();
        return h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? h["Bearer ".Length..].Trim() : null;
    }

    private static bool FixedEquals(string? a, string? b) =>
        a is not null && b is not null &&
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));

    private static (long Input, long Output) ReadUsage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("usage", out var u)) return (0, 0);
            long Read(string name) => u.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;
            return (Read("prompt_tokens"), Read("completion_tokens"));
        }
        catch (JsonException) { return (0, 0); }
    }

    /// <summary>OpenAI-shaped error so OpenAI SDKs surface the message properly.</summary>
    private static IResult Error(int status, string message, string type, string code) =>
        Results.Json(new { error = new { message, type, code } }, statusCode: status);

    private static IResult Log(ILogger log, VirtualKey key, string alias, int status, Stopwatch sw, IResult? result)
    {
        log.LogInformation("key={Key} model={Alias} status={Status} {Ms}ms", key.Name, alias, status, sw.ElapsedMilliseconds);
        return result!;
    }
}
