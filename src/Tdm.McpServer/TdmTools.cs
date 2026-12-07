using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Tdm.McpServer;

public enum Segment { Retail, SmallBusiness, Wealth }

public enum AccountKind { Chequing, Savings, CreditCard, Mortgage, LineOfCredit }

public sealed record NewAccount(
    [property: Description("Account type.")] AccountKind Type,
    [property: Description("Opening balance. Use negative values for amounts owed (credit card, mortgage, line of credit).")] decimal Balance);

// Compact shapes returned to the model: only what it needs to reason and reply.
public sealed record CustomerSummary(
    string Id, string Name, string Environment, string Segment, string Province, string Status,
    string? ReservedBy, IReadOnlyList<AccountSummary> Accounts);

public sealed record AccountSummary(string Type, decimal Balance);

public sealed record FindCustomersResult(int Returned, int Limit, string? Note, IReadOnlyList<CustomerSummary> Customers);

public sealed record ReserveResult(string ReservedFor, IReadOnlyList<ReservationSummary> Reservations);

public sealed record ReservationSummary(string ReservationId, string CustomerId, DateTimeOffset ExpiresAt);

public sealed record MyReservation(
    string ReservationId, string CustomerId, string? Purpose, string State,
    DateTimeOffset ReservedAt, DateTimeOffset ExpiresAt, DateTimeOffset? ReleasedAt);

public sealed record MyReservationsResult(string User, int Count, IReadOnlyList<MyReservation> Reservations);

public sealed record ReleaseResult(string User, IReadOnlyList<string> Released, IReadOnlyList<string> AlreadyReleased);

[McpServerToolType]
public sealed class TdmTools(TdmApiClient api, Guardrails rails, CallerIdentity caller)
{
    private const int ApiMaxLimit = 50;

    [McpServerTool(Name = "find_customers", Title = "Find test customers", ReadOnly = true, OpenWorld = false)]
    [Description("""
        Search the test data catalogue for synthetic bank customers that match the given attributes.
        Use this first whenever the user describes the kind of customer they need (for example
        "a retail customer in Ontario with two chequing accounts"). Returns customer IDs plus each
        customer's accounts and whether it is already reserved. This tool only reads; it does not
        reserve anything. All filters are optional and combine with AND.
        """)]
    public async Task<FindCustomersResult> FindCustomers(
        [Description("Test environment to search: Dev, Qa or Uat. Omit to search every allowed environment.")]
        string? environment = null,
        [Description("Customer segment.")]
        Segment? segment = null,
        [Description("Two-letter Canadian province code, e.g. ON, BC, QC.")]
        string? province = null,
        [Description("Part of the customer's first or last name.")]
        string? name = null,
        [Description("Only return customers holding this account type.")]
        AccountKind? accountType = null,
        [Description("Minimum number of accounts. Counts only accountType accounts when accountType is set, otherwise all accounts. " +
                     "For \"two chequing accounts\" use accountType=Chequing, minAccounts=2.")]
        int? minAccounts = null,
        [Description("When true (default) only return customers nobody has reserved. Set false to also see reserved ones.")]
        bool onlyAvailable = true,
        [Description("Maximum customers to return (default 5, capped by server policy).")]
        int? limit = null,
        CancellationToken ct = default)
    {
        var env = environment is null ? null : rails.RequireAllowedEnvironment(environment);
        var take = rails.ClampSearchLimit(limit);

        var result = await Call(() => api.SearchCustomersAsync(new CustomerSearch(
            Environment: env,
            Segment: segment?.ToString(),
            Status: onlyAvailable ? "Available" : null,
            Province: province,
            Name: name,
            AccountType: accountType?.ToString(),
            MinAccounts: minAccounts,
            // Without an environment we over-fetch, then drop anything outside the allowlist.
            Limit: env is null ? ApiMaxLimit : take), ct));

        var customers = result.Customers
            .Where(c => rails.IsAllowed(c.Environment))
            .Take(take)
            .Select(Summarize)
            .ToList();

        string? note = customers.Count switch
        {
            0 => "No matching customers. Consider relaxing a filter, or offer to create one with create_customer.",
            _ when limit > take => $"Results capped at {take} by server policy.",
            _ => null,
        };
        return new FindCustomersResult(customers.Count, take, note, customers);
    }

    [McpServerTool(Name = "reserve_records", Title = "Reserve test customers", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("""
        Reserve one or more test customers for the current user so nobody else uses them during testing.
        Only call this with customer IDs returned by find_customers or create_customer, and only after the
        user has agreed to reserve those specific records. Reservation is all-or-nothing: if any ID is
        unknown or already reserved by someone else, nothing is reserved and the error says why.
        The user the records are reserved for is determined by the server, not by this call.
        """)]
    public async Task<ReserveResult> ReserveRecords(
        [Description("Customer IDs to reserve, e.g. [\"CUST-0001\"].")]
        string[] customerIds,
        [Description("Short reason for the reservation, e.g. the test case or ticket. Shown to other testers.")]
        string purpose,
        [Description("How many days to hold the records (default 7, capped by server policy).")]
        int? durationDays = null,
        CancellationToken ct = default)
    {
        var user = RequireUser();

        var ids = customerIds.Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim().ToUpperInvariant()).Distinct().ToList();
        rails.RequireBatchSize(ids.Count, "reserved");

        // Environment allowlist applies to reservations too, so look each record up first.
        foreach (var id in ids)
        {
            var customer = await Call(() => api.GetCustomerAsync(id, ct))
                ?? throw new McpException($"Customer {id} does not exist. Nothing was reserved. Use find_customers to get valid IDs.");
            if (!rails.IsAllowed(customer.Environment))
                throw Guardrails.Blocked($"{id} is in environment '{customer.Environment}', which is not allowed ({rails.AllowedList}). Nothing was reserved.");
        }

        var days = durationDays is null ? (int?)null : Math.Clamp(durationDays.Value, 1, rails.Options.MaxReservationDays);
        var created = await Call(() => api.ReserveAsync(new CreateReservationDto(ids, user, purpose, days), ct));

        return new ReserveResult(user, created.Select(r => new ReservationSummary(r.Id, r.CustomerId, r.ExpiresAt)).ToList());
    }

    [McpServerTool(Name = "create_customer", Title = "Create a test customer", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("""
        Create a new synthetic test customer, optionally with accounts. Use this only when find_customers
        found nothing suitable and the user has confirmed they want a new record. Names should be obviously
        fake. The new customer is unreserved; call reserve_records afterwards if the user wants to hold it.
        """)]
    public async Task<CustomerSummary> CreateCustomer(
        [Description("First name (use an obviously fake name).")]
        string firstName,
        [Description("Last name (use an obviously fake name).")]
        string lastName,
        [Description("Date of birth as yyyy-MM-dd. Customer must be at least 18.")]
        string dateOfBirth,
        [Description("Two-letter Canadian province code, e.g. ON.")]
        string province,
        [Description("Test environment to create the customer in: Dev, Qa or Uat.")]
        string environment,
        [Description("Customer segment (default Retail).")]
        Segment? segment = null,
        [Description("Accounts to open for the customer.")]
        NewAccount[]? accounts = null,
        CancellationToken ct = default)
    {
        var env = rails.RequireAllowedEnvironment(environment);

        if (!DateOnly.TryParseExact(dateOfBirth, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new McpException($"dateOfBirth '{dateOfBirth}' must be in yyyy-MM-dd format.");
        if (accounts is { Length: var n } && n > rails.Options.MaxAccountsPerCustomer)
            throw Guardrails.Blocked($"At most {rails.Options.MaxAccountsPerCustomer} accounts per customer; {n} were requested.");

        var created = await Call(() => api.CreateCustomerAsync(new CreateCustomerDto(
            firstName, lastName, dateOfBirth, province, segment?.ToString(), env,
            accounts?.Select(a => new NewAccountDto(a.Type.ToString(), a.Balance)).ToList()), ct));

        return Summarize(created);
    }

    [McpServerTool(Name = "list_my_reservations", Title = "List my reservations", ReadOnly = true, OpenWorld = false)]
    [Description("""
        List the test customers the current user has reserved. Use this when the user asks what they
        are holding, before releasing records, or to find a reservation ID. By default only active
        reservations are returned; set includeHistory to also see released and expired ones.
        """)]
    public async Task<MyReservationsResult> ListMyReservations(
        [Description("When true, also include released and expired reservations. Default false.")]
        bool includeHistory = false,
        CancellationToken ct = default)
    {
        var user = RequireUser();
        var rows = await Call(() => api.ListReservationsAsync(user, activeOnly: !includeHistory, ct));
        var now = DateTimeOffset.UtcNow;

        var items = rows.Select(r => new MyReservation(
            r.Id, r.CustomerId, r.Purpose,
            State: r.ReleasedAt is not null ? "Released" : r.ExpiresAt <= now ? "Expired" : "Active",
            r.ReservedAt, r.ExpiresAt, r.ReleasedAt)).ToList();

        return new MyReservationsResult(user, items.Count, items);
    }

    [McpServerTool(Name = "release_reservation", Title = "Release reservations", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("""
        Release one or more of the current user's reservations so the customers become available to
        other testers. Pass reservation IDs (RES-...) from list_my_reservations or reserve_records, not
        customer IDs. Only the user's own reservations can be released; if any ID is unknown or belongs
        to someone else, nothing is released. Releasing an already-released reservation is harmless.
        Confirm with the user before releasing.
        """)]
    public async Task<ReleaseResult> ReleaseReservation(
        [Description("Reservation IDs to release, e.g. [\"RES-0003\"].")]
        string[] reservationIds,
        CancellationToken ct = default)
    {
        var user = RequireUser();
        var ids = reservationIds.Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim().ToUpperInvariant()).Distinct().ToList();
        rails.RequireBatchSize(ids.Count, "released");

        // Check every ID before releasing any, so a bad ID doesn't leave a half-done release.
        var found = new List<ReservationDto>();
        foreach (var id in ids)
        {
            var r = await Call(() => api.GetReservationAsync(id, ct));
            if (r is null)
                throw new McpException(id.StartsWith("CUST-")
                    ? $"{id} is a customer ID. Pass reservation IDs (RES-...); use list_my_reservations to find them. Nothing was released."
                    : $"Reservation {id} does not exist. Nothing was released.");
            if (!r.ReservedBy.Equals(user, StringComparison.OrdinalIgnoreCase))
                throw Guardrails.Blocked($"{id} belongs to {r.ReservedBy}, not {user}. You can only release your own reservations. Nothing was released.");
            found.Add(r);
        }

        var released = new List<string>();
        var already = new List<string>();
        foreach (var r in found)
        {
            if (r.ReleasedAt is not null) { already.Add(r.Id); continue; }
            await Call(() => api.ReleaseReservationAsync(r.Id, ct));
            released.Add(r.Id);
        }
        return new ReleaseResult(user, released, already);
    }

    private string RequireUser() => caller.UserId ?? throw new McpException(
        $"No user identity on this connection. The MCP client must send the {CallerIdentity.HeaderName} header.");

    private static CustomerSummary Summarize(CustomerDto c) => new(
        c.Id, $"{c.FirstName} {c.LastName}", c.Environment, c.Segment, c.Province, c.Status, c.ReservedBy,
        c.Accounts.Select(a => new AccountSummary(a.Type, a.Balance)).ToList());

    /// <summary>Turns API and network failures into tool errors the model can read and act on.</summary>
    private static async Task<T> Call<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (TdmApiException e) { throw new McpException(e.Message); }
        catch (HttpRequestException) { throw new McpException("The TDM API is unreachable right now. Tell the user and try again later."); }
    }
}
