using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The demo client behind the shift and cash screens, served the way the real repository serves it: the screens
/// read a repository, so the tests give them one over the same demo drawer. A call this fake cannot answer throws
/// rather than answering empty - an empty shift would look like a drawer nobody opened and hide a missing read.
/// </summary>
internal sealed class DemoShiftRepository(DemoApiClient client) : IShiftRepository
{
    public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public async Task<ShiftDetail?> GetCurrentAsync(Guid branchId, Guid? registerId,
        CancellationToken cancellationToken = default)
    {
        var result = await client.GetCurrentShiftDetailAsync(cancellationToken);
        return result.Value is null ? null : Map(result.Value);
    }

    public async Task<ShiftDetail?> GetAsync(Guid shiftId, CancellationToken cancellationToken = default)
    {
        var result = await client.GetCurrentShiftDetailAsync(cancellationToken);
        return result.Value is null ? null : Map(result.Value);
    }

    public Task<ShiftDetail?> GetLastClosedAsync(Guid branchId, Guid? registerId,
        CancellationToken cancellationToken = default) => Task.FromResult<ShiftDetail?>(null);

    public async Task<ShiftWriteResult> OpenAsync(Guid branchId, Guid userId, Guid? registerId, decimal openingAmount,
        CancellationToken cancellationToken = default)
    {
        var result = await client.OpenShiftDetailAsync(openingAmount, cancellationToken);
        return result is { IsSuccess: true, Value: { } opened }
            ? new ShiftWriteResult(true, Map(opened))
            : ShiftWriteResult.Fail(result.Error?.Code ?? "INVALID_REQUEST",
                result.Error?.Message ?? "The shift could not be opened.", 400);
    }

    public async Task<ShiftWriteResult> CloseAsync(Guid shiftId, Guid userId, decimal actualClosingAmount,
        CancellationToken cancellationToken = default)
    {
        var result = await client.CloseShiftAsync(shiftId, actualClosingAmount, cancellationToken);
        return result is { IsSuccess: true, Value: { } closed }
            ? new ShiftWriteResult(true, Map(closed))
            : ShiftWriteResult.Fail(result.Error?.Code ?? "INVALID_REQUEST",
                result.Error?.Message ?? "The shift could not be closed.", 400);
    }

    public async Task<CashMovementWriteResult> AddMovementAsync(Guid branchId, Guid userId, Guid? shiftId, string kind,
        decimal amount, string? reason, CancellationToken cancellationToken = default)
    {
        var result = await client.AddCashMovementAsync(kind, amount, reason, shiftId ?? Guid.Empty, cancellationToken);
        return result is { IsSuccess: true, Value: { } movement }
            ? new CashMovementWriteResult(true, movement.Id, movement.ShiftId ?? Guid.Empty, kind,
                kind.Equals("out", StringComparison.OrdinalIgnoreCase)
                    || kind.Equals("expense", StringComparison.OrdinalIgnoreCase)
                ? -amount
                : amount, kind.ToUpperInvariant(),
                movement.CreatedByName)
            : CashMovementWriteResult.Fail(result.Error?.Code ?? "INVALID_REQUEST",
                result.Error?.Message ?? "The movement could not be recorded.", 400);
    }

    public Task<CashMovementWriteResult> RecordDrawerOpenAsync(Guid branchId, Guid userId, Guid? shiftId,
        string reason, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public async Task<IReadOnlyList<CashMovementLine>> ListMovementsAsync(Guid branchId, Guid? shiftId,
        CancellationToken cancellationToken = default)
    {
        var result = await client.GetCashMovementsAsync(shiftId, cancellationToken);
        var movements = result.Value ?? throw new InvalidOperationException(
            "The demo client refused the cash movements: " + result.Error?.Message);
        return movements.Select(movement => new CashMovementLine(movement.Id, movement.ShiftId,
            movement.MovementType, movement.Amount, movement.Description, movement.CreatedAt,
            movement.CreatedByName)).ToList();
    }

    private static ShiftDetail Map(ShiftDetailDto shift) =>
        new(shift.Id, shift.RegisterId, shift.BranchId, shift.OpeningAmount, shift.ExpectedClosingAmount,
            shift.ActualClosingAmount, shift.Variance, shift.OpenedAt, shift.ClosedAt, shift.Status,
            0, shift.CashTotal, shift.InstapayTotal, shift.WalletTotal, shift.CreditTotal,
            shift.ExpensesTotal, shift.CashInTotal, shift.CashOutTotal, shift.RefundTotal, 0m,
            shift.ExpectedCash, shift.OpenedByName, shift.ClosedByName);
}
