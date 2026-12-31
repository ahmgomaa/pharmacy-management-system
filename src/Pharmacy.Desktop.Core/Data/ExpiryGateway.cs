using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The expiry screen's one path: this terminal's own database. The list, the quarantine, the release and the
/// draft supplier return are all answered in process. The server fallback the screen used to carry is gone - an
/// installed machine has no server to ask - so a database that cannot answer says so on the status line instead.
/// </summary>
public sealed class ExpiryGateway(Func<IExpiryRepository>? repositoryFactory,
    SessionContext session,
    Func<ISupplierReturnWriteRepository>? returnRepositoryFactory = null,
    Func<PmsDbContext>? contextFactory = null)
{
    public string? UnavailableReason { get; private set; }

    /// <summary>
    /// Whether the last read carried the purchase cost, which is inventory.view_cost's. The screen asks this
    /// rather than the session's permission list: the roles table is what the read itself asked, so the column
    /// and the rows cannot disagree about which account is looking.
    /// </summary>
    public bool ShowsCost { get; private set; }

    /// <summary>
    /// What the screen says when this terminal cannot reach its own database: what was tried, and what to do.
    /// </summary>
    public string UnreachableSentence =>
        "This terminal cannot reach its own database"
        + (string.IsNullOrWhiteSpace(UnavailableReason) ? "." : " (" + UnavailableReason + ").")
        + " Check that the database is running on this machine, then try again. Nothing was sent to a server.";

    private ApiResult<T> Unreachable<T>() =>
        ApiResult<T>.Fail(new ApiErrorBody("NO_DATABASE", UnreachableSentence, null), 503);

    public async Task<ApiResult<IReadOnlyList<ExpiryAlertDto>>> GetAlertsAsync(int days, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason ??= repositoryFactory is null
                ? "no database connection is configured on this terminal"
                : "no branch is signed in on this terminal";
            return Unreachable<IReadOnlyList<ExpiryAlertDto>>();
        }

        try
        {
            var repository = repositoryFactory();
            var rows = await repository.GetAlertsAsync(branchId, days, cancellationToken);

            if (rows.Count == 0 && !await repository.BranchExistsAsync(branchId, cancellationToken))
            {
                // The session's branch matches nothing in this database: the terminal is pointed at the wrong
                // one, or the session was built by hand. An empty pharmacy reported from that is a lie, and
                // there is no server left to ask, so the screen says which of the two is wrong.
                UnavailableReason = null;
                return ApiResult<IReadOnlyList<ExpiryAlertDto>>.Fail(
                    new ApiErrorBody("WRONG_DATABASE",
                        "This terminal's database has no branch with the session's id. Check that the terminal is "
                        + "pointed at this pharmacy's database, then open the screen again. Nothing was sent to a server.",
                        null), 503);
            }

            // The cost of what is about to expire is inventory.view_cost's, asked of the roles table the way
            // every other in-process guard asks it. Without it the list still answers - it is the shelf's
            // working list - and each batch comes back with no cost, so the money is not in the rows the screen
            // holds at all.
            //
            // A gateway built with no context factory has no permission system behind it to ask: that is the
            // demo repository and the unit fixtures. The installed program always hands one in (ModuleRegistry),
            // and a terminal whose database cannot be reached answers "unreachable" before a row exists, so the
            // only path that keeps a cost without asking is the one with no accounts at all.
            var seesCost = contextFactory is null;
            if (contextFactory is not null)
            {
                if (session.UserId is { } userId)
                {
                    await using var database = contextFactory();
                    seesCost = await InProcessPermissions.HasAsync(database, userId, "inventory.view_cost",
                        cancellationToken);
                }
            }

            UnavailableReason = null;
            ShowsCost = seesCost;
            IReadOnlyList<ExpiryAlertDto> alerts = rows
                .Select(row => new ExpiryAlertDto(row.Sku, row.NameAr, row.NameEn, row.BatchNumber, row.ExpiryDate,
                    row.OnHand, row.BatchId, seesCost ? row.UnitCost : (decimal?)null, row.Status, row.DaysLeft, row.ProductId,
                    row.ExpiryStated))
                .ToList();
            return ApiResult<IReadOnlyList<ExpiryAlertDto>>.Ok(alerts, 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<IReadOnlyList<ExpiryAlertDto>>();
        }
    }

    public async Task<ApiResult<string>> QuarantineAsync(Guid batchId, string reason, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            UnavailableReason ??= repositoryFactory is null
                ? "no database connection is configured on this terminal"
                : "no branch or user is signed in on this terminal";
            return Unreachable<string>();
        }

        try
        {
            var result = await repositoryFactory().QuarantineAsync(batchId, userId, branchId, reason, cancellationToken);
            UnavailableReason = null;
            return result.Success
                ? ApiResult<string>.Ok(result.BatchNumber, 200)
                : ApiResult<string>.Fail(new ApiErrorBody(result.ErrorCode ?? "INVALID_REQUEST",
                    result.ErrorMessage ?? "The batch could not be quarantined.", null), result.StatusCode);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<string>();
        }
    }

    public async Task<ApiResult<string>> ReleaseAsync(Guid batchId, string reason, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            UnavailableReason ??= repositoryFactory is null
                ? "no database connection is configured on this terminal"
                : "no branch or user is signed in on this terminal";
            return Unreachable<string>();
        }

        try
        {
            var result = await repositoryFactory().ReleaseAsync(batchId, userId, branchId, reason, cancellationToken);
            UnavailableReason = null;
            return result.Success
                ? ApiResult<string>.Ok(result.BatchNumber, 200)
                : ApiResult<string>.Fail(new ApiErrorBody(result.ErrorCode ?? "INVALID_REQUEST",
                    result.ErrorMessage ?? "The batch could not be released.", null), result.StatusCode);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<string>();
        }
    }

    /// <summary>
    /// A draft supplier return for a whole batch: the claim a pharmacy makes on its supplier for stock that is
    /// about to expire. A draft moves nothing - the stock leaves only when it is posted - and it is written in
    /// this terminal's own tables, the same repository the API used.
    /// </summary>
    public async Task<ApiResult<string>> CreateDraftReturnAsync(Guid batchId, decimal quantity, string reason,
        CancellationToken cancellationToken)
    {
        if (returnRepositoryFactory is null || session.UserId is not { } userId || session.BranchId is not { } branchId)
        {
            UnavailableReason ??= returnRepositoryFactory is null
                ? "no database connection is configured on this terminal"
                : "no branch or user is signed in on this terminal";
            return Unreachable<string>();
        }

        try
        {
            var result = await returnRepositoryFactory().CreateAsync(new SupplierReturnWriteRequest(null,
                reason, "EXPIRY", true, [new SupplierReturnWriteLine(batchId, quantity)], branchId, userId),
                cancellationToken);
            UnavailableReason = null;
            return result.Success && result.Return is { } created
                ? ApiResult<string>.Ok(created.Number, 200)
                : ApiResult<string>.Fail(new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null),
                    result.StatusCode);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<string>();
        }
    }
}
