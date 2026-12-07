namespace FakeTdm.Api;

public sealed record CustomerQuery(
    TestEnvironment? Environment,
    CustomerSegment? Segment,
    CustomerStatus? Status,
    string? Province,
    string? Name,
    AccountType? AccountType,
    int? MinAccounts,
    int Limit);

public sealed record ReservationQuery(string? ReservedBy, string? CustomerId, bool ActiveOnly);

/// <summary>Outcome of a reservation attempt. Exactly one of the fields is set.</summary>
public sealed record ReserveOutcome(
    IReadOnlyList<Reservation>? Created = null,
    IReadOnlyList<string>? NotFound = null,
    IReadOnlyList<Reservation>? Conflicts = null);

/// <summary>
/// In-memory stand-in for the TDM database: a customers table and a reservations table
/// that links customer IDs to users. One lock covers both, like a transaction would.
/// Restarting the process resets everything to the seed data.
/// </summary>
public sealed class TdmStore(TimeProvider clock)
{
    private readonly Lock _lock = new();
    private readonly List<Customer> _customers = SeedData.Customers();
    private readonly List<Reservation> _reservations = SeedData.Reservations();
    private int _nextCustomer = SeedData.Customers().Count + 1;
    private int _nextAccount = SeedData.Customers().Sum(c => c.Accounts.Count) + 1;
    private int _nextReservation = SeedData.Reservations().Count + 1;

    // ---- Customers ----

    public SearchResult Search(CustomerQuery q)
    {
        lock (_lock)
        {
            var active = ActiveByCustomer();
            IEnumerable<Customer> hits = _customers;

            if (q.Environment is { } env) hits = hits.Where(c => c.Environment == env);
            if (q.Segment is { } seg) hits = hits.Where(c => c.Segment == seg);
            if (q.Status is { } status)
                hits = hits.Where(c => active.ContainsKey(c.Id) == (status == CustomerStatus.Reserved));
            if (!string.IsNullOrWhiteSpace(q.Province))
                hits = hits.Where(c => c.Province.Equals(q.Province, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(q.Name))
                hits = hits.Where(c => $"{c.FirstName} {c.LastName}".Contains(q.Name, StringComparison.OrdinalIgnoreCase));

            // accountType alone = has at least one of that type.
            // minAccounts counts accounts of accountType if given, otherwise all accounts.
            if (q.AccountType is not null || q.MinAccounts is not null)
            {
                var min = q.MinAccounts ?? 1;
                hits = hits.Where(c => c.Accounts.Count(a => q.AccountType is null || a.Type == q.AccountType) >= min);
            }

            var all = hits.ToList();
            var page = all.Take(q.Limit).Select(c => CustomerResponse.From(c, active.GetValueOrDefault(c.Id))).ToList();
            return new SearchResult(all.Count, page.Count, page);
        }
    }

    public CustomerResponse? GetCustomer(string id)
    {
        lock (_lock)
        {
            var c = FindCustomer(id);
            return c is null ? null : CustomerResponse.From(c, ActiveFor(c.Id));
        }
    }

    public CustomerResponse CreateCustomer(CreateCustomerRequest req)
    {
        lock (_lock)
        {
            var accounts = (req.Accounts ?? [])
                .Select(a => new Account($"ACC-{_nextAccount++:D6}", a.Type, a.Balance))
                .ToList();

            var customer = new Customer(
                Id: $"CUST-{_nextCustomer++:D4}",
                FirstName: req.FirstName!.Trim(),
                LastName: req.LastName!.Trim(),
                DateOfBirth: req.DateOfBirth!.Value,
                Province: req.Province!.Trim().ToUpperInvariant(),
                Segment: req.Segment ?? CustomerSegment.Retail,
                Environment: req.Environment!.Value,
                Accounts: accounts,
                CreatedAt: clock.GetUtcNow());

            _customers.Add(customer);
            return CustomerResponse.From(customer, active: null);
        }
    }

    // ---- Reservations ----

    /// <summary>All-or-nothing: if any ID is unknown or already held, nothing is reserved.</summary>
    public ReserveOutcome Reserve(IReadOnlyList<string> customerIds, string reservedBy, string? purpose, TimeSpan duration)
    {
        lock (_lock)
        {
            var customers = customerIds.Select(id => (id, customer: FindCustomer(id))).ToList();

            var missing = customers.Where(x => x.customer is null).Select(x => x.id).ToList();
            if (missing.Count > 0) return new(NotFound: missing);

            var conflicts = customers.Select(x => ActiveFor(x.customer!.Id)).OfType<Reservation>().ToList();
            if (conflicts.Count > 0) return new(Conflicts: conflicts);

            var now = clock.GetUtcNow();
            var created = customers
                .Select(x => new Reservation($"RES-{_nextReservation++:D4}", x.customer!.Id, reservedBy.Trim(),
                    string.IsNullOrWhiteSpace(purpose) ? null : purpose.Trim(), now, now + duration, ReleasedAt: null))
                .ToList();

            _reservations.AddRange(created);
            return new(Created: created);
        }
    }

    public IReadOnlyList<Reservation> ListReservations(ReservationQuery q)
    {
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            IEnumerable<Reservation> rows = _reservations;
            if (!string.IsNullOrWhiteSpace(q.ReservedBy))
                rows = rows.Where(r => r.ReservedBy.Equals(q.ReservedBy.Trim(), StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(q.CustomerId))
                rows = rows.Where(r => r.CustomerId.Equals(q.CustomerId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (q.ActiveOnly) rows = rows.Where(r => r.IsActive(now));
            return rows.OrderByDescending(r => r.ReservedAt).ToList();
        }
    }

    public Reservation? GetReservation(string id)
    {
        lock (_lock)
            return _reservations.FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Marks a reservation released. Returns null if it doesn't exist; idempotent otherwise.</summary>
    public Reservation? Release(string id)
    {
        lock (_lock)
        {
            var i = _reservations.FindIndex(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (i < 0) return null;
            var r = _reservations[i];
            if (r.ReleasedAt is not null) return r;
            return _reservations[i] = r with { ReleasedAt = clock.GetUtcNow() };
        }
    }

    // ---- Helpers (call under lock) ----

    private Customer? FindCustomer(string id) =>
        _customers.FirstOrDefault(c => c.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));

    private Reservation? ActiveFor(string customerId)
    {
        var now = clock.GetUtcNow();
        return _reservations.FirstOrDefault(r => r.CustomerId == customerId && r.IsActive(now));
    }

    private Dictionary<string, Reservation> ActiveByCustomer()
    {
        var now = clock.GetUtcNow();
        return _reservations.Where(r => r.IsActive(now)).ToDictionary(r => r.CustomerId);
    }
}
