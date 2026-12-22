using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The stock count screen's reads that the database can answer itself: the approver picker and the batches of
/// an item. The rest of the screen - building the sheet, starting the count, posting and approving it - is
/// still on the server and comes next; each call here falls back to it, so nothing regresses while the screen
/// moves over one call at a time.
/// </summary>
public sealed class StockCountGateway(IApiClient apiClient, Func<IStockCountWriteRepository>? countFactory,
    Func<ISaleRepository>? saleFactory, SessionContext session)
{
    public string? UnavailableReason { get; private set; }

    private bool? _databaseAnswered;

    private async Task<bool> AvailableAsync(IStockCountWriteRepository repository, CancellationToken cancellationToken)
    {
        if (_databaseAnswered is { } known)
        {
            return known;
        }

        try
        {
            _databaseAnswered = await repository.CanReadAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            _databaseAnswered = false;
            UnavailableReason = exception.Message;
        }

        return _databaseAnswered is true;
    }

    public async Task<ApiResult<IReadOnlyList<ApproverDto>>> GetApproversAsync(CancellationToken cancellationToken)
    {
        if (countFactory is null)
        {
            return await apiClient.GetApproversAsync(cancellationToken);
        }

        try
        {
            var repository = countFactory();
            if (!await AvailableAsync(repository, cancellationToken))
            {
                return await apiClient.GetApproversAsync(cancellationToken);
            }

            var approvers = await repository.GetApproversAsync(cancellationToken);
            IReadOnlyList<ApproverDto> mapped = approvers
                .Select(approver => new ApproverDto(approver.Id, approver.Username, approver.FullName))
                .ToList();
            return ApiResult<IReadOnlyList<ApproverDto>>.Ok(mapped, 200);
        }
        catch (Exception exception)
        {
            return ApiResult<IReadOnlyList<ApproverDto>>.Fail(
                new ApiErrorBody("DATABASE_ERROR", exception.GetBaseException().Message, null), 503);
        }
    }

    public async Task<ApiResult<IReadOnlyList<BatchDto>>> GetBatchesAsync(Guid productId, CancellationToken cancellationToken)
    {
        if (saleFactory is null || session.BranchId is not { } branchId)
        {
            return await apiClient.GetBatchesAsync(productId, cancellationToken);
        }

        try
        {
            var repository = saleFactory();
            var batches = await repository.GetBatchesAsync(productId, branchId, cancellationToken);
            IReadOnlyList<BatchDto> mapped = batches
                .Select(batch => new BatchDto(batch.Id, productId, batch.BatchNumber, batch.ExpiryDate, batch.Status,
                    batch.OnHand, batch.UnitCost))
                .ToList();
            return ApiResult<IReadOnlyList<BatchDto>>.Ok(mapped, 200);
        }
        catch (Exception exception)
        {
            return ApiResult<IReadOnlyList<BatchDto>>.Fail(
                new ApiErrorBody("DATABASE_ERROR", exception.GetBaseException().Message, null), 503);
        }
    }
}
