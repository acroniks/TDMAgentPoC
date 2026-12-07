namespace FakeTdm.Api;

public enum TestEnvironment { Dev, Qa, Uat }

public enum CustomerSegment { Retail, SmallBusiness, Wealth }

/// <summary>Derived from the reservations table, never stored on the customer.</summary>
public enum CustomerStatus { Available, Reserved }

public enum AccountType { Chequing, Savings, CreditCard, Mortgage, LineOfCredit }

// ---- Tables ----

public sealed record Account(string AccountNumber, AccountType Type, decimal Balance);

/// <summary>Customers table. Holds the test data itself and nothing about who is using it.</summary>
public sealed record Customer(
    string Id,
    string FirstName,
    string LastName,
    DateOnly DateOfBirth,
    string Province,
    CustomerSegment Segment,
    TestEnvironment Environment,
    IReadOnlyList<Account> Accounts,
    DateTimeOffset CreatedAt);

/// <summary>
/// Reservations table. Links a customer (data) ID to a user. Rows are never deleted:
/// releasing sets ReleasedAt, so the table doubles as a history of who used what.
/// </summary>
public sealed record Reservation(
    string Id,
    string CustomerId,
    string ReservedBy,
    string? Purpose,
    DateTimeOffset ReservedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? ReleasedAt)
{
    public bool IsActive(DateTimeOffset now) => ReleasedAt is null && ExpiresAt > now;
}

// ---- API shapes ----

/// <summary>A customer joined with its active reservation, if any.</summary>
public sealed record CustomerResponse(
    string Id,
    string FirstName,
    string LastName,
    DateOnly DateOfBirth,
    string Province,
    CustomerSegment Segment,
    TestEnvironment Environment,
    IReadOnlyList<Account> Accounts,
    DateTimeOffset CreatedAt,
    CustomerStatus Status,
    string? ReservedBy,
    string? ReservationId)
{
    public static CustomerResponse From(Customer c, Reservation? active) => new(
        c.Id, c.FirstName, c.LastName, c.DateOfBirth, c.Province, c.Segment, c.Environment,
        c.Accounts, c.CreatedAt,
        active is null ? CustomerStatus.Available : CustomerStatus.Reserved,
        active?.ReservedBy, active?.Id);
}

public sealed record NewAccount(AccountType Type, decimal Balance);

public sealed record CreateCustomerRequest(
    string? FirstName,
    string? LastName,
    DateOnly? DateOfBirth,
    string? Province,
    CustomerSegment? Segment,
    TestEnvironment? Environment,
    IReadOnlyList<NewAccount>? Accounts);

public sealed record SearchResult(int Total, int Returned, IReadOnlyList<CustomerResponse> Customers);

public sealed record CreateReservationRequest(
    IReadOnlyList<string>? CustomerIds,
    string? ReservedBy,
    string? Purpose,
    int? DurationDays);
