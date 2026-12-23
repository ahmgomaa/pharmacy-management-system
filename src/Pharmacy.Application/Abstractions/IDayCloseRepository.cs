namespace Pharmacy.Application.Abstractions;

/// <summary>
/// One business day at the counter, as the day-close report states it: what came in by tender, what went out,
/// what the drawer should hold and what was counted. The arithmetic is the shift close's own, read from the
/// same payments and cash movements, so the day and the shift cannot disagree about the drawer.
/// </summary>
/// <summary>One drawer movement of the day, as the day-close sheet lists it.</summary>
public sealed record DayCloseMovement(string Kind, decimal Amount, string? Reason, DateTimeOffset At);

public sealed record DayCloseReport(
    DateOnly BusinessDate,
    string BranchName,
    int Receipts,
    decimal SalesTotal,
    decimal CashSales,
    decimal InstapaySales,
    decimal WalletSales,
    decimal CreditSales,
    decimal Refunds,
    decimal Expenses,
    decimal CashIn,
    decimal CashOut,
    decimal OpeningFloat,
    decimal ExpectedDrawer,
    decimal CountedDrawer,
    int ShiftsOpened,
    int ShiftsClosed,
    IReadOnlyList<DayCloseMovement> Movements)
{
    /// <summary>
    /// Whether the drawer was actually counted: a shift still open has no count, and a difference against a
    /// count nobody has taken is a lie the sheet must not tell at ten at night.
    /// </summary>
    public bool HasCount => ShiftsClosed > 0;

    /// <summary>What the drawer is over or short by. Positive is over.</summary>
    public decimal Variance => CountedDrawer - ExpectedDrawer;

    public bool IsBalanced => Variance == 0m;
}

/// <summary>The day-close report's figures, read from the terminal's own tables for one business day.</summary>
public interface IDayCloseRepository
{
    Task<DayCloseReport> GetAsync(Guid branchId, DateOnly businessDate, CancellationToken cancellationToken = default);
}
