using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The shift and cash screens' one path: this terminal's own database. The shift the drawer is in, opening it,
/// closing it, the movements in and out, and the record of a drawer opened with no sale are all answered in
/// process. The server fallback the screen used to carry is gone - an installed machine has no server - so a
/// database that cannot answer says so instead, and a write is refused rather than posted against a drawer
/// nobody can read.
/// </summary>
public sealed class ShiftGateway(
    Func<IShiftRepository>? repositoryFactory,
    SessionContext session,
    Func<Pharmacy.Infrastructure.Persistence.PmsDbContext>? contextFactory = null)
{
    public string? UnavailableReason { get; private set; }

    /// <summary>
    /// What the screen says when this terminal cannot reach its own database: what was tried, and what to do.
    /// </summary>
    public string UnreachableSentence =>
        "This terminal cannot reach its own database"
        + (string.IsNullOrWhiteSpace(UnavailableReason) ? "." : " (" + UnavailableReason + ").")
        + " Check that the database is running on this machine, then try again. Nothing was sent to a server.";

    private ApiResult<T> Unreachable<T>() =>
        ApiResult<T>.Fail(new ApiErrorBody("NO_DATABASE", UnreachableSentence, null), 503);

    /// <summary>
    /// What a shift write answers when the terminal's own database threw. It is not "nothing happened": the
    /// drawer in front of the cashier is the only one that knows what it holds, and the server does not.
    /// </summary>
    private static ApiResult<T> Refuse<T>() =>
        ApiResult<T>.Fail(
            new ApiErrorBody("READ_FAILED",
                "This terminal could not read its own shift, so the drawer cannot be trusted to a write. "
                + "Nothing was posted. Try again once the database answers.", null), 503);

    private bool NotConfigured()
    {
        UnavailableReason ??= repositoryFactory is null
            ? "no database connection is configured on this terminal"
            : "no branch is signed in on this terminal";
        return true;
    }

    public async Task<ApiResult<ShiftDetailDto>> GetCurrentShiftDetailAsync(CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || session.BranchId is not { } branchId)
        {
            NotConfigured();
            return Unreachable<ShiftDetailDto>();
        }

        ShiftDetail? shift;
        try
        {
            shift = await repositoryFactory().GetCurrentAsync(branchId, session.RegisterId, cancellationToken);
            UnavailableReason = null;
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<ShiftDetailDto>();
        }

        return shift is null
            ? ApiResult<ShiftDetailDto>.Fail(
                new ApiErrorBody("NO_OPEN_SHIFT", "No shift is open for this register.", null), 404)
            : ApiResult<ShiftDetailDto>.Ok(Map(shift), 200);
    }

    /// <summary>The last closed shift, whose counted drawer is the float the next one opens with.</summary>
    public async Task<ShiftDetailDto?> GetLastClosedAsync(CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || session.BranchId is not { } branchId)
        {
            NotConfigured();
            return null;
        }

        try
        {
            var shift = await repositoryFactory().GetLastClosedAsync(branchId, session.RegisterId, cancellationToken);
            UnavailableReason = null;
            return shift is null ? null : Map(shift);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return null;
        }
    }

    public async Task<ApiResult<ShiftDetailDto>> OpenShiftDetailAsync(decimal openingAmount,
        CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            NotConfigured();
            return Unreachable<ShiftDetailDto>();
        }

        ShiftWriteResult result;
        try
        {
            result = await repositoryFactory().OpenAsync(branchId, userId, session.RegisterId, openingAmount,
                cancellationToken);
            UnavailableReason = null;
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Refuse<ShiftDetailDto>();
        }

        return result.Success && result.Shift is not null
            ? ApiResult<ShiftDetailDto>.Ok(Map(result.Shift), 200)
            : ApiResult<ShiftDetailDto>.Fail(
                new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
    }

    public async Task<ApiResult<ShiftDetailDto>> CloseShiftAsync(Guid shiftId, decimal closingAmount,
        CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || session.UserId is not { } userId)
        {
            NotConfigured();
            return Unreachable<ShiftDetailDto>();
        }

        ShiftWriteResult result;
        try
        {
            result = await repositoryFactory().CloseAsync(shiftId, userId, closingAmount, cancellationToken);
            UnavailableReason = null;
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Refuse<ShiftDetailDto>();
        }

        return result.Success && result.Shift is not null
            ? ApiResult<ShiftDetailDto>.Ok(Map(result.Shift), 200)
            : ApiResult<ShiftDetailDto>.Fail(
                new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
    }

    public async Task<ApiResult<CashMovementDto>> AddCashMovementAsync(string kind, decimal amount, string reason,
        Guid? shiftId, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            NotConfigured();
            return Unreachable<CashMovementDto>();
        }

        CashMovementWriteResult result;
        try
        {
            result = await repositoryFactory().AddMovementAsync(branchId, userId, shiftId, kind, amount, reason,
                cancellationToken);
            UnavailableReason = null;
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Refuse<CashMovementDto>();
        }

        if (!result.Success)
        {
            return ApiResult<CashMovementDto>.Fail(
                new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
        }

        return ApiResult<CashMovementDto>.Ok(
            new CashMovementDto(result.MovementId, result.ShiftId, result.MovementType, result.SignedAmount, reason,
                DateTimeOffset.Now, result.CreatedByName, result.Kind), 200);
    }

    /// <summary>
    /// A drawer opened with no sale. No money moves and the shift's expected cash is untouched; the record is
    /// what the day-close sheet and the shift's own movement list show.
    /// </summary>
    public async Task<ApiResult<CashMovementDto>> RecordDrawerOpenAsync(string reason, Guid? shiftId,
        CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            NotConfigured();
            return Unreachable<CashMovementDto>();
        }

        CashMovementWriteResult result;
        try
        {
            result = await repositoryFactory().RecordDrawerOpenAsync(branchId, userId, shiftId, reason,
                cancellationToken);
            UnavailableReason = null;
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Refuse<CashMovementDto>();
        }

        if (!result.Success)
        {
            return ApiResult<CashMovementDto>.Fail(
                new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
        }

        return ApiResult<CashMovementDto>.Ok(new CashMovementDto(result.MovementId, result.ShiftId,
            result.MovementType, result.SignedAmount, reason, DateTimeOffset.Now, result.CreatedByName,
            result.Kind), 200);
    }

    public async Task<ApiResult<IReadOnlyList<CashMovementDto>>> GetCashMovementsAsync(Guid? shiftId,
        CancellationToken cancellationToken)
    {
        // The drawer's history is the shop's money, and the API asked finance.view for it. The refusal is the
        // screen's own: a user without the grant is told so. The shift a cashier is standing in is a different
        // read and is not behind this - the till needs it to sell.
        if (await RefuseAsync(cancellationToken) is { } refusal)
        {
            return ApiResult<IReadOnlyList<CashMovementDto>>.Fail(refusal, 403);
        }

        if (repositoryFactory is null || session.BranchId is not { } branchId)
        {
            NotConfigured();
            return Unreachable<IReadOnlyList<CashMovementDto>>();
        }

        IReadOnlyList<CashMovementLine> movements;
        try
        {
            movements = await repositoryFactory().ListMovementsAsync(branchId, shiftId, cancellationToken);
            UnavailableReason = null;
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<IReadOnlyList<CashMovementDto>>();
        }

        IReadOnlyList<CashMovementDto> mapped = movements
            .Select(movement => new CashMovementDto(movement.Id, movement.ShiftId, movement.MovementType,
                movement.Amount, movement.Description, movement.CreatedAt, movement.CreatedByName,
                KindOf(movement.MovementType)))
            .ToList();
        return ApiResult<IReadOnlyList<CashMovementDto>>.Ok(mapped, 200);
    }

    /// <summary>The screen shows a movement as in, out or expense, so the stored type is translated back.</summary>
    private static string KindOf(string movementType) => movementType switch
    {
        "EXPENSE" => "expense",
        "ADJUSTMENT" => "adjustment",
        _ => movementType.ToLowerInvariant()
    };

    /// <summary>
    /// The refusal a user without finance.view gets on the drawer's history, or null when they may read it.
    /// </summary>
    private async Task<ApiErrorBody?> RefuseAsync(CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.UserId is not { } userId)
        {
            return null;
        }

        try
        {
            await using var database = contextFactory();
            if (await Pharmacy.Infrastructure.Persistence.InProcessPermissions.HasAsync(database, userId,
                    "finance.view", cancellationToken))
            {
                return null;
            }

            return new ApiErrorBody("FORBIDDEN", "The drawer's history needs the finance.view permission.", null);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static ShiftDetailDto Map(ShiftDetail shift) =>
        new(shift.Id, shift.RegisterId, shift.BranchId, shift.OpeningAmount, shift.ExpectedClosingAmount,
            shift.ActualClosingAmount, shift.Variance, shift.OpenedAt, shift.ClosedAt, shift.Status,
            shift.CashTotal, shift.InstapayTotal, shift.WalletTotal, shift.CreditTotal, shift.ExpensesTotal,
            shift.CashInTotal, shift.CashOutTotal, shift.RefundTotal, shift.ExpectedCash, shift.OpenedByName,
            shift.ClosedByName);
}
