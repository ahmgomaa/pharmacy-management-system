using Pharmacy.Application.Abstractions;
using Xunit;

namespace Pharmacy.UnitTests;

/// <summary>
/// The receivables arithmetic. The demo client used to hand the screen a date and a day count that were never
/// consistent with each other, so a balance of 320 could read as 42 days old and sit in the 0-30 bucket. One
/// calculator now does both, and this is the arithmetic it has to keep.
/// </summary>
public sealed class ReceivablesCalculatorTests
{
    private static readonly DateTimeOffset Today = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Customer = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void A_payment_settles_the_oldest_invoice_and_the_rest_is_aged_from_its_own_day()
    {
        var lines = new List<ReceivableLedgerLine>
        {
            Line(debit: 320m, credit: 0m, daysAgo: 45),
            Line(debit: 180m, credit: 0m, daysAgo: 10),
            Line(debit: 0m, credit: 120m, daysAgo: 3)
        };

        var owed = ReceivablesCalculator.Compute(lines, Today);

        var row = Assert.Single(owed);
        // 320 + 180 - 120 = 380 still owed, and the 45-day invoice is the oldest open one.
        Assert.Equal(380m, row.Balance);
        Assert.Equal(45, row.DaysOutstanding);
        // The 45-day invoice is paid down to 200, which is the 31-60 bucket; the 180 sits in 0-30.
        Assert.Equal(180m, row.Current);
        Assert.Equal(200m, row.Days31To60);
        Assert.Equal(0m, row.Days61To90);
        Assert.Equal(row.Balance, row.Current + row.Days31To60 + row.Days61To90 + row.Over90);
    }

    [Fact]
    public void A_customer_who_owes_nothing_is_not_listed()
    {
        var lines = new List<ReceivableLedgerLine>
        {
            Line(debit: 100m, credit: 0m, daysAgo: 20),
            Line(debit: 0m, credit: 100m, daysAgo: 5)
        };

        Assert.Empty(ReceivablesCalculator.Compute(lines, Today));
    }

    private static ReceivableLedgerLine Line(decimal debit, decimal credit, int daysAgo) =>
        new(Customer, "CUS-00001", "Ahmed Gamal", "01001234567", 500m, false, Today.AddDays(-daysAgo), debit, credit);
}
