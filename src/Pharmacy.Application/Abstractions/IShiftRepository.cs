namespace Pharmacy.Application.Abstractions;

/// <summary>
/// A shift and the money in its drawer, in process. It is the same arithmetic the API applied while it
/// existed: the expected cash at close is the opening float plus the cash sales plus the signed drawer
/// movements, and the variance is what was counted against that. That number is what a pharmacist checks
/// at the end of the day, so it is computed once, here, and read back from the database rather than added
/// up on a screen.
/// </summary>
public interface IShiftRepository
{
    /// <summary>Whether the database answers at all, so a terminal without one falls back deliberately.</summary>
    Task<bool> CanReadAsync(CancellationToken cancellationToken = default);

    Task<ShiftWriteResult> OpenAsync(Guid branchId, Guid userId, Guid? registerId, decimal openingAmount,
        CancellationToken cancellationToken = default);

    Task<ShiftWriteResult> CloseAsync(Guid shiftId, Guid userId, decimal actualClosingAmount,
        CancellationToken cancellationToken = default);

    Task<ShiftDetail?> GetCurrentAsync(Guid branchId, Guid? registerId, CancellationToken cancellationToken = default);

    Task<ShiftDetail?> GetAsync(Guid shiftId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The last shift this register closed. The float a new shift opens with is the drawer it inherited, and a
    /// shift that opened at zero asked the cashier to remember yesterday's count.
    /// </summary>
    Task<ShiftDetail?> GetLastClosedAsync(Guid branchId, Guid? registerId, CancellationToken cancellationToken = default);

    Task<CashMovementWriteResult> AddMovementAsync(Guid branchId, Guid userId, Guid? shiftId, string kind,
        decimal amount, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// A drawer opened with no sale: no money moves, and the shift's expected cash is unchanged by it. It is
    /// recorded where the shift's movements are read, so the day-close sheet shows the drawer was opened and why.
    /// </summary>
    Task<CashMovementWriteResult> RecordDrawerOpenAsync(Guid branchId, Guid userId, Guid? shiftId, string reason,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CashMovementLine>> ListMovementsAsync(Guid branchId, Guid? shiftId,
        CancellationToken cancellationToken = default);
}

public sealed record ShiftDetail(Guid Id, Guid RegisterId, Guid BranchId, decimal OpeningAmount,
    decimal? ExpectedClosingAmount, decimal? ActualClosingAmount, decimal? Variance, DateTimeOffset OpenedAt,
    DateTimeOffset? ClosedAt, string Status, int RowVersion, decimal CashTotal, decimal InstapayTotal,
    decimal WalletTotal, decimal CreditTotal, decimal ExpensesTotal, decimal CashInTotal, decimal CashOutTotal,
    decimal RefundTotal, decimal MovementsTotal, decimal ExpectedCash, string? OpenedByName, string? ClosedByName);

public sealed record ShiftWriteResult(bool Success, ShiftDetail? Shift, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static ShiftWriteResult Fail(string code, string message, int statusCode) =>
        new(false, null, code, message, statusCode);
}

public sealed record CashMovementWriteResult(bool Success, Guid MovementId, Guid ShiftId, string Kind,
    decimal SignedAmount, string MovementType, string? CreatedByName = null, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static CashMovementWriteResult Fail(string code, string message, int statusCode) =>
        new(false, Guid.Empty, Guid.Empty, string.Empty, 0m, string.Empty, null, code, message, statusCode);
}

public sealed record CashMovementLine(Guid Id, Guid? ShiftId, string MovementType, decimal Amount,
    string? Description, DateTimeOffset CreatedAt, string? CreatedByName);
