using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The expiry screen's adapter: the database answers in process when it can, the server answers while it
/// still exists, and the fallback is never silent - the reason reaches the status line. The probe is asked
/// once for the life of the gateway, so a terminal whose database is down says so once rather than throwing
/// on every keystroke.
/// </summary>
public sealed class ExpiryGateway(IApiClient apiClient, Func<IExpiryRepository>? repositoryFactory,
    SessionContext session,
    Func<ISupplierReturnWriteRepository>? returnRepositoryFactory = null)
{
    public string? UnavailableReason { get; private set; }

    private bool? _databaseAnswered;

    private async Task<IExpiryRepository?> OpenAsync(CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            return null;
        }

        if (_databaseAnswered == false)
        {
            return null;
        }

        if (_databaseAnswered == true)
        {
            return repositoryFactory();
        }

        var repository = repositoryFactory();
        _databaseAnswered = await repository.CanReadAsync(cancellationToken);
        if (_databaseAnswered == false)
        {
            UnavailableReason = "the database did not answer";
            return null;
        }

        return repository;
    }

    public async Task<ApiResult<IReadOnlyList<ExpiryAlertDto>>> GetAlertsAsync(int days, CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId)
        {
            return await apiClient.GetExpiryAlertsAsync(days, cancellationToken);
        }

        var rows = await repository.GetAlertsAsync(branchId, days, cancellationToken);
        if (rows.Count == 0 && !await repository.BranchExistsAsync(branchId, cancellationToken))
        {
            // The session's branch may match nothing in this database - a terminal pointed at the wrong
            // one, or a session built by hand. Reporting an empty pharmacy from that is worse than asking
            // the server, so it is asked; only when it also finds nothing is the answer an empty one, and
            // then the reason is on the status line rather than implied by three empty tables. A branch this
            // database does know gets no server call: an empty shelf is an answer.
            var server = await apiClient.GetExpiryAlertsAsync(days, cancellationToken);
            if (server.IsSuccess && server.Value is { Count: > 0 })
            {
                return server;
            }

            if (!server.IsSuccess)
            {
                UnavailableReason = server.Error?.Message ?? "the server did not answer";
            }

            return ApiResult<IReadOnlyList<ExpiryAlertDto>>.Ok([], 200);
        }

        IReadOnlyList<ExpiryAlertDto> alerts = rows
            .Select(row => new ExpiryAlertDto(row.Sku, row.NameAr, row.NameEn, row.BatchNumber, row.ExpiryDate,
                row.OnHand, row.BatchId, row.UnitCost, row.Status, row.DaysLeft, row.ProductId, row.ExpiryStated))
            .ToList();
        return ApiResult<IReadOnlyList<ExpiryAlertDto>>.Ok(alerts, 200);
    }

    public async Task<ApiResult<string>> QuarantineAsync(Guid batchId, string reason, CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository
            || session.BranchId is not { } branchId
            || session.UserId is not { } userId)
        {
            return await apiClient.QuarantineBatchAsync(batchId, reason, cancellationToken);
        }

        var result = await repository.QuarantineAsync(batchId, userId, branchId, reason, cancellationToken);
        return result.Success
            ? ApiResult<string>.Ok(result.BatchNumber, 200)
            : ApiResult<string>.Fail(new ApiErrorBody(result.ErrorCode ?? "INVALID_REQUEST", result.ErrorMessage ?? "The batch could not be quarantined.", null), result.StatusCode);
    }

    public async Task<ApiResult<string>> ReleaseAsync(Guid batchId, string reason, CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository
            || session.BranchId is not { } branchId
            || session.UserId is not { } userId)
        {
            return await apiClient.ReleaseBatchAsync(batchId, reason, cancellationToken);
        }

        var result = await repository.ReleaseAsync(batchId, userId, branchId, reason, cancellationToken);
        return result.Success
            ? ApiResult<string>.Ok(result.BatchNumber, 200)
            : ApiResult<string>.Fail(new ApiErrorBody(result.ErrorCode ?? "INVALID_REQUEST", result.ErrorMessage ?? "The batch could not be released.", null), result.StatusCode);
    }

    /// <summary>
    /// A draft supplier return for a whole batch: the claim a pharmacy makes on its supplier for stock that is
    /// about to expire. A draft moves nothing - the stock leaves only when it is posted - and the write is the
    /// same repository the API used, so a terminal with no server can still make the claim. The server answers
    /// only when this terminal has no return repository or the write could not be attempted at all.
    /// </summary>
    public async Task<ApiResult<string>> CreateDraftReturnAsync(Guid batchId, decimal quantity, string reason,
        CancellationToken cancellationToken)
    {
        if (returnRepositoryFactory is not null && session.UserId is { } userId && session.BranchId is { } branchId)
        {
            try
            {
                var result = await returnRepositoryFactory().CreateAsync(new SupplierReturnWriteRequest(null,
                    reason, "EXPIRY", true, [new SupplierReturnWriteLine(batchId, quantity)], branchId, userId),
                    cancellationToken);

                if (result.Success && result.Return is { } created)
                {
                    return ApiResult<string>.Ok(created.Number, 200);
                }

                return ApiResult<string>.Fail(new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null),
                    result.StatusCode);
            }
            catch (Exception exception)
            {
                UnavailableReason = exception.GetBaseException().Message;
            }
        }

        var server = await apiClient.CreateDraftSupplierReturnAsync(batchId, quantity, reason, cancellationToken);
        return server.IsSuccess && server.Value is { } draft
            ? ApiResult<string>.Ok(draft.ReturnNumber, 200)
            : ApiResult<string>.Fail(server.Error, (int)server.StatusCode);
    }
}
