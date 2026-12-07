using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tdm.McpServer;

// DTOs mirror the TDM API contract. Enum values are kept as strings so this server
// doesn't break if the real TDM API adds values the fake one doesn't have.

public sealed record AccountDto(string AccountNumber, string Type, decimal Balance);

public sealed record CustomerDto(
    string Id, string FirstName, string LastName, DateOnly DateOfBirth, string Province,
    string Segment, string Environment, IReadOnlyList<AccountDto> Accounts, DateTimeOffset CreatedAt,
    string Status, string? ReservedBy, string? ReservationId);

public sealed record SearchResultDto(int Total, int Returned, IReadOnlyList<CustomerDto> Customers);

public sealed record ReservationDto(
    string Id, string CustomerId, string ReservedBy, string? Purpose,
    DateTimeOffset ReservedAt, DateTimeOffset ExpiresAt, DateTimeOffset? ReleasedAt);

public sealed record NewAccountDto(string Type, decimal Balance);

public sealed record CreateCustomerDto(
    string FirstName, string LastName, string DateOfBirth, string Province,
    string? Segment, string Environment, IReadOnlyList<NewAccountDto>? Accounts);

public sealed record CreateReservationDto(
    IReadOnlyList<string> CustomerIds, string ReservedBy, string? Purpose, int? DurationDays);

public sealed record CustomerSearch(
    string? Environment = null, string? Segment = null, string? Status = null, string? Province = null,
    string? Name = null, string? AccountType = null, int? MinAccounts = null, int? Limit = null);

/// <summary>A non-success response from the TDM API, with a message fit to show the model.</summary>
public sealed class TdmApiException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>Typed client for the TDM REST API. Knows nothing about MCP or guardrails.</summary>
public sealed class TdmApiClient(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public async Task<SearchResultDto> SearchCustomersAsync(CustomerSearch s, CancellationToken ct)
    {
        var query = new Dictionary<string, string?>
        {
            ["environment"] = s.Environment, ["segment"] = s.Segment, ["status"] = s.Status,
            ["province"] = s.Province, ["name"] = s.Name, ["accountType"] = s.AccountType,
            ["minAccounts"] = s.MinAccounts?.ToString(), ["limit"] = s.Limit?.ToString(),
        };
        var qs = string.Join('&', query.Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
            .Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value!)}"));

        return await SendAsync<SearchResultDto>(new(HttpMethod.Get, $"customers/search?{qs}"), ct);
    }

    public async Task<CustomerDto?> GetCustomerAsync(string id, CancellationToken ct)
    {
        try { return await SendAsync<CustomerDto>(new(HttpMethod.Get, $"customers/{Uri.EscapeDataString(id)}"), ct); }
        catch (TdmApiException e) when (e.Status == HttpStatusCode.NotFound) { return null; }
    }

    public Task<CustomerDto> CreateCustomerAsync(CreateCustomerDto body, CancellationToken ct) =>
        SendAsync<CustomerDto>(new(HttpMethod.Post, "customers") { Content = JsonContent.Create(body, options: Json) }, ct);

    public Task<IReadOnlyList<ReservationDto>> ReserveAsync(CreateReservationDto body, CancellationToken ct) =>
        SendAsync<IReadOnlyList<ReservationDto>>(new(HttpMethod.Post, "reservations") { Content = JsonContent.Create(body, options: Json) }, ct);

    public Task<IReadOnlyList<ReservationDto>> ListReservationsAsync(string reservedBy, bool activeOnly, CancellationToken ct) =>
        SendAsync<IReadOnlyList<ReservationDto>>(new(HttpMethod.Get,
            $"reservations?reservedBy={Uri.EscapeDataString(reservedBy)}&activeOnly={(activeOnly ? "true" : "false")}"), ct);

    public async Task<ReservationDto?> GetReservationAsync(string id, CancellationToken ct)
    {
        try { return await SendAsync<ReservationDto>(new(HttpMethod.Get, $"reservations/{Uri.EscapeDataString(id)}"), ct); }
        catch (TdmApiException e) when (e.Status == HttpStatusCode.NotFound) { return null; }
    }

    public Task<ReservationDto> ReleaseReservationAsync(string id, CancellationToken ct) =>
        SendAsync<ReservationDto>(new(HttpMethod.Delete, $"reservations/{Uri.EscapeDataString(id)}"), ct);

    private async Task<T> SendAsync<T>(HttpRequestMessage req, CancellationToken ct)
    {
        using var res = await http.SendAsync(req, ct);
        if (res.IsSuccessStatusCode)
            return (await res.Content.ReadFromJsonAsync<T>(Json, ct))!;

        throw new TdmApiException(res.StatusCode, await DescribeErrorAsync(res, ct));
    }

    /// <summary>Flattens a ProblemDetails body (title, field errors, conflicts) into one readable line.</summary>
    private static async Task<string> DescribeErrorAsync(HttpResponseMessage res, CancellationToken ct)
    {
        var fallback = $"TDM API returned {(int)res.StatusCode} {res.ReasonPhrase}.";
        try
        {
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            var parts = new List<string>();

            if (root.TryGetProperty("title", out var title)) parts.Add(title.GetString() ?? "");
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
                foreach (var field in errors.EnumerateObject())
                    parts.Add($"{field.Name}: {string.Join(" ", field.Value.EnumerateArray().Select(v => v.GetString()))}");
            if (root.TryGetProperty("conflicts", out var conflicts) && conflicts.ValueKind == JsonValueKind.Array)
                foreach (var c in conflicts.EnumerateArray())
                    parts.Add($"{c.GetProperty("customerId").GetString()} is held by {c.GetProperty("reservedBy").GetString()} " +
                              $"until {c.GetProperty("expiresAt").GetDateTimeOffset():yyyy-MM-dd}.");
            if (root.TryGetProperty("customerIds", out var missing) && missing.ValueKind == JsonValueKind.Array)
                parts.Add($"Unknown IDs: {string.Join(", ", missing.EnumerateArray().Select(v => v.GetString()))}.");

            parts.RemoveAll(string.IsNullOrWhiteSpace);
            return parts.Count > 0 ? string.Join(" ", parts) : fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }
}
