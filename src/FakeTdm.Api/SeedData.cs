namespace FakeTdm.Api;

/// <summary>Obviously-fake customers. Never put real data here.</summary>
public static class SeedData
{
    private static readonly DateTimeOffset Seeded = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static List<Customer> Customers()
    {
        var acct = 1;
        Account A(AccountType t, decimal bal) => new($"ACC-{acct++:D6}", t, bal);

        return
        [
            new("CUST-0001", "Ada", "Testwell", new(1985, 3, 14), "ON", CustomerSegment.Retail, TestEnvironment.Qa,
                [A(AccountType.Chequing, 2_450.10m), A(AccountType.Chequing, 310.00m), A(AccountType.Savings, 12_000m)], Seeded),
            new("CUST-0002", "Ben", "Mockford", new(1992, 7, 2), "BC", CustomerSegment.Retail, TestEnvironment.Qa,
                [A(AccountType.Chequing, 845.55m), A(AccountType.CreditCard, -1_204.33m)], Seeded),
            new("CUST-0003", "Chloe", "Stubbs", new(1978, 11, 23), "AB", CustomerSegment.Wealth, TestEnvironment.Uat,
                [A(AccountType.Chequing, 25_000m), A(AccountType.Savings, 310_000m), A(AccountType.Mortgage, -480_000m)], Seeded),
            new("CUST-0004", "Dev", "Fakely", new(2001, 1, 9), "QC", CustomerSegment.Retail, TestEnvironment.Dev,
                [A(AccountType.Savings, 150.00m)], Seeded),
            new("CUST-0005", "Erin", "Sampleton", new(1969, 5, 30), "ON", CustomerSegment.SmallBusiness, TestEnvironment.Qa,
                [A(AccountType.Chequing, 58_210.00m), A(AccountType.Chequing, 4_100.00m), A(AccountType.LineOfCredit, -15_000m)], Seeded),
            new("CUST-0006", "Faisal", "Dummett", new(1988, 9, 17), "NS", CustomerSegment.Retail, TestEnvironment.Uat,
                [A(AccountType.Chequing, 1_020.75m), A(AccountType.Chequing, 99.99m), A(AccountType.CreditCard, -560.00m)], Seeded),
            new("CUST-0007", "Grace", "Placeholder", new(1995, 12, 4), "MB", CustomerSegment.Retail, TestEnvironment.Dev,
                [A(AccountType.Chequing, 3_333.33m), A(AccountType.Savings, 7_500m), A(AccountType.CreditCard, 0m)], Seeded),
            new("CUST-0008", "Hiro", "Testa", new(1974, 4, 21), "ON", CustomerSegment.Wealth, TestEnvironment.Qa,
                [A(AccountType.Savings, 890_000m), A(AccountType.Mortgage, -1_200_000m), A(AccountType.LineOfCredit, -50_000m)], Seeded),
        ];
    }

    public static List<Reservation> Reservations() =>
    [
        // Active: CUST-0005 is held by another tester, so searches show it as Reserved.
        new("RES-0001", "CUST-0005", "qa.tester1", "Business banking regression",
            Seeded, DateTimeOffset.UtcNow.AddDays(5), ReleasedAt: null),
        // Released: history only, CUST-0002 is available again.
        new("RES-0002", "CUST-0002", "qa.tester2", "Credit card smoke test",
            Seeded, Seeded.AddDays(7), ReleasedAt: Seeded.AddDays(1)),
    ];
}
