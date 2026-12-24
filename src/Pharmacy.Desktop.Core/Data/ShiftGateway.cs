using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The shift and cash screens' adapter, the same shape as the till's: the database answers in process when
/// it can, the server answers while it still exists, and a fallback never happens without a reason the
/// status line can show.
/// </summary>
public sealed class ShiftGateway(
    IApiClient apiClient,
    Func<IShiftRepository>? repositoryFactory,
    SessionContext session,
    Func<Pharmacy.Infrastructure.Persistence.PmsDbContext>? contextFactory = null)
{
    public string? UnavailableReason { get; private set; }

    /// <summary>
    /// Whether the database answered the first time this gateway asked. A terminal whose database is down
    /// has to say so on the screen rather than throw on the next keystroke, and asking once keeps that
    /// answer honest without probing the server on every call.
    /// </summary>
    private bool? _databaseAnswered;

    /// <summary>
    /// True when the terminal's own database was there and the read threw. It is not the same as "no database":
    /// with no database the shift screens have always been served by the server, and with a database that threw
    /// they used to be too - which is how a second shift could be opened against the same drawer.
    /// </summary>
    private bool _readFailed;

    /// <summary>
    /// What a shift write answers when the terminal's own database threw: not "no database", and never the
    /// server, because the server does not know what the drawer in front of the cashier already holds.
    /// </summary>
    private static ApiResult<T> Refuse<T>() =>
        ApiResult<T>.Fail(
            new ApiErrorBody("READ_FAILED",
                "This terminal could not read its own shift, so the drawer cannot be trusted to a write. "
                + "Nothing was posted. Try again once the database answers.", null), 503);

    public async Task<ApiResult<ShiftDetailDto>> GetCurrentShiftDetailAsync(CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId)
        {
            return await apiClient.GetCurrentShiftDetailAsync(cancellationToken);
        }

        ShiftDetail? shift;
        try
        {
            shift = await repository.GetCurrentAsync(branchId, session.RegisterId, cancellationToken);
        }
        catch (Exception exception)
        {
            return ApiResult<ShiftDetailDto>.Fail(
                new ApiErrorBody("DATABASE_ERROR", exception.GetBaseException().Message, null), 503);
        }

        return shift is null
            ? ApiResult<ShiftDetailDto>.Fail(
                new ApiErrorBody("NO_OPEN_SHIFT", "No shift is open for this register.", null), 404)
            : ApiResult<ShiftDetailDto>.Ok(Map(shift), 200);
    }

    /// <summary>The last closed shift, whose counted drawer is the float the next one opens with.</summary>
    public async Task<ShiftDetailDto?> GetLastClosedAsync(CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId)
        {
            return null;
        }

        try
        {
            var shift = await repository.GetLastClosedAsync(branchId, session.RegisterId, cancellationToken);
            return shift is null ? null : Map(shift);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }

    public async Task<ApiResult<ShiftDetailDto>> OpenShiftDetailAsync(decimal openingAmount,
        CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository
            || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            if (_readFailed)
            {
                return Refuse<ShiftDetailDto>();
            }

            return await apiClient.OpenShiftDetailAsync(openingAmount, cancellationToken);
        }

        var result = await repository.OpenAsync(branchId, userId, session.RegisterId, openingAmount,
            cancellationToken);
        return result.Success && result.Shift is not null
            ? ApiResult<ShiftDetailDto>.Ok(Map(result.Shift), 200)
            : ApiResult<ShiftDetailDto>.Fail(
                new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
    }

    public async Task<ApiResult<ShiftDetailDto>> CloseShiftAsync(Guid shiftId, decimal closingAmount,
        CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.UserId is not { } userId)
        {
            if (_readFailed)
            {
                return Refuse<ShiftDetailDto>();
            }

            return await apiClient.CloseShiftAsync(shiftId, closingAmount, cancellationToken);
        }

        var result = await repository.CloseAsync(shiftId, userId, closingAmount, cancellationToken);
        return result.Success && result.Shift is not null
            ? ApiResult<ShiftDetailDto>.Ok(Map(result.Shift), 200)
            : ApiResult<ShiftDetailDto>.Fail(
                new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
    }

    public async Task<ApiResult<CashMovementDto>> AddCashMovementAsync(string kind, decimal amount, string reason,
        Guid? shiftId, CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository
            || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            if (_readFailed)
            {
                return Refuse<CashMovementDto>();
            }

            return await apiClient.AddCashMovementAsync(kind, amount, reason, shiftId, cancellationToken);
        }

        var result = await repository.AddMovementAsync(branchId, userId, shiftId, kind, amount, reason,
            cancellationToken);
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
        if (await OpenAsync(cancellationToken) is not { } repository
            || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            return ApiResult<CashMovementDto>.Fail(
                new ApiErrorBody("NO_DATABASE", "A drawer is opened against the terminal's own shift.", null), 503);
        }

        var result = await repository.RecordDrawerOpenAsync(branchId, userId, shiftId, reason, cancellationToken);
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
        // screen's own: a user without the grant is told so, and is not sent to the server for the same rows.
        // The shift a cashier is standing in is a different read and is not behind this - the till needs it to
        // sell, and a guard that stopped a cashier selling would be worse than the gap it closes.
        if (await RefuseAsync(cancellationToken) is { } refusal)
        {
            return ApiResult<IReadOnlyList<CashMovementDto>>.Fail(refusal, 403);
        }

        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId)
        {
            return await apiClient.GetCashMovementsAsync(shiftId, cancellationToken);
        }

        var movements = await repository.ListMovementsAsync(branchId, shiftId, cancellationToken);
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
    /// The refusal a user without finance.view gets on the drawer's history, or null when they may read it. Null
    /// also when the question cannot be asked in process, which leaves the caller on the path it was on.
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

    private async Task<IShiftRepository?> OpenAsync(CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            return null;
        }

        if (session.BranchId is null)
        {
            UnavailableReason = "the session has no branch yet";
            return null;
        }

        if (_databaseAnswered is false)
        {
            return null;
        }

        try
        {
            var repository = repositoryFactory();
            _databaseAnswered ??= await repository.CanReadAsync(cancellationToken);
            if (_databaseAnswered is true)
            {
                UnavailableReason = null;
                return repository;
            }

            UnavailableReason = "the database did not answer";
            return null;
        }
        catch (Exception exception)
        {
            _databaseAnswered = false;
            _readFailed = true;
            UnavailableReason = exception.Message;
            return null;
        }
    }
}
