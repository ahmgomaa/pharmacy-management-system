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

    public async Task<ApiResult<StockCountDetailDto>> CreateAsync(IReadOnlyList<StockCountLineInput> lines, string? scope,
        Guid? parentCountId, CancellationToken cancellationToken)
    {
        if (countFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            return await apiClient.CreateStockCountAsync(lines, scope, parentCountId, cancellationToken);
        }

        try
        {
            var repository = countFactory();
            if (!await AvailableAsync(repository, cancellationToken))
            {
                return await apiClient.CreateStockCountAsync(lines, scope, parentCountId, cancellationToken);
            }

            var request = new StockCountWriteRequest(branchId, userId,
                lines.Select(line => new StockCountWriteLine(line.BatchId, line.CountedQuantity, line.Reason)).ToList(),
                scope, parentCountId);
            var result = await repository.CreateAsync(request, cancellationToken);
            return Map(result);
        }
        catch (Exception exception)
        {
            return ApiResult<StockCountDetailDto>.Fail(
                new ApiErrorBody("DATABASE_ERROR", exception.GetBaseException().Message, null), 503);
        }
    }

    public async Task<ApiResult<StockCountDetailDto>> PostAsync(Guid countId, Guid? approverId,
        CancellationToken cancellationToken)
    {
        if (countFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            return await apiClient.PostStockCountAsync(countId, approverId, cancellationToken);
        }

        try
        {
            var repository = countFactory();
            if (!await AvailableAsync(repository, cancellationToken))
            {
                return await apiClient.PostStockCountAsync(countId, approverId, cancellationToken);
            }

            var result = await repository.PostAsync(countId, approverId, userId, branchId, cancellationToken);
            return Map(result);
        }
        catch (Exception exception)
        {
            return ApiResult<StockCountDetailDto>.Fail(
                new ApiErrorBody("DATABASE_ERROR", exception.GetBaseException().Message, null), 503);
        }
    }

    public async Task<ApiResult<StockCountDetailDto>> ApproveAsync(Guid countId, CancellationToken cancellationToken)
    {
        if (countFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            return await apiClient.ApproveStockCountAsync(countId, cancellationToken);
        }

        try
        {
            var repository = countFactory();
            if (!await AvailableAsync(repository, cancellationToken))
            {
                return await apiClient.ApproveStockCountAsync(countId, cancellationToken);
            }

            var result = await repository.ApproveAsync(countId, userId, branchId, cancellationToken);
            return Map(result);
        }
        catch (Exception exception)
        {
            return ApiResult<StockCountDetailDto>.Fail(
                new ApiErrorBody("DATABASE_ERROR", exception.GetBaseException().Message, null), 503);
        }
    }

    public async Task<ApiResult<StockCountDetailDto>> GetAsync(Guid countId, CancellationToken cancellationToken)
    {
        if (countFactory is null)
        {
            return await apiClient.GetStockCountAsync(countId, cancellationToken);
        }

        try
        {
            var repository = countFactory();
            if (!await AvailableAsync(repository, cancellationToken))
            {
                return await apiClient.GetStockCountAsync(countId, cancellationToken);
            }

            var detail = await repository.GetAsync(countId, cancellationToken);
            return detail is null
                ? ApiResult<StockCountDetailDto>.Fail(new ApiErrorBody("NOT_FOUND", "No stock count exists with that identifier.", null), 404)
                : ApiResult<StockCountDetailDto>.Ok(Map(detail), 200);
        }
        catch (Exception exception)
        {
            return ApiResult<StockCountDetailDto>.Fail(
                new ApiErrorBody("DATABASE_ERROR", exception.GetBaseException().Message, null), 503);
        }
    }

    private static ApiResult<StockCountDetailDto> Map(StockCountWriteResult result) =>
        result.Success && result.Count is { } count
            ? ApiResult<StockCountDetailDto>.Ok(Map(count), 200)
            : ApiResult<StockCountDetailDto>.Fail(
                new ApiErrorBody(result.ErrorCode ?? "INVALID_REQUEST", result.ErrorMessage ?? "The count was refused.", null),
                result.StatusCode);

    private static StockCountDetailDto Map(StockCountDetail count) =>
        new(count.Id, count.CountNumber, count.Status, count.Scope, count.CreatedAt, count.ParentCountId,
            count.ParentCountNumber, count.CountedByUserId,
            count.Lines.Select(line => new StockCountLineDto(line.BatchId, line.SnapshotQuantity, line.CountedQuantity ?? 0m,
                line.Difference ?? 0m, line.Sku, line.NameAr, line.NameEn, line.BatchNumber, line.ExpiryDate, line.Reason)).ToList());

    public async Task<ApiResult<MedicinePage>> SearchItemsAsync(string? term, int page, int pageSize,
        CancellationToken cancellationToken)
    {
        if (countFactory is null)
        {
            return await apiClient.GetPageAsync(term, page, pageSize, cancellationToken);
        }

        try
        {
            var repository = countFactory();
            if (!await AvailableAsync(repository, cancellationToken))
            {
                return await apiClient.GetPageAsync(term, page, pageSize, cancellationToken);
            }

            var found = await repository.SearchItemsAsync(term, page, pageSize, cancellationToken);
            IReadOnlyList<MedicineDto> items = found.Items
                .Select(item => new MedicineDto(item.Id, item.Sku, item.NameAr, item.NameEn, item.GenericName,
                    item.PharmaceuticalForm, item.Route, item.UnitsPerPack, item.SellingPrice,
                    item.PrescriptionRequired, item.ControlledClass, item.IsActive))
                .ToList();
            return ApiResult<MedicinePage>.Ok(new MedicinePage(items, page, pageSize, found.TotalCount), 200);
        }
        catch (Exception exception)
        {
            return ApiResult<MedicinePage>.Fail(
                new ApiErrorBody("DATABASE_ERROR", exception.GetBaseException().Message, null), 503);
        }
    }

    public async Task<ApiResult<StockCountPage>> SearchHistoryAsync(DateOnly? from, DateOnly? to, string? status,
        string? scope, int page, int pageSize, CancellationToken cancellationToken)
    {
        if (countFactory is null || session.BranchId is not { } branchId)
        {
            return await apiClient.SearchStockCountsAsync(from, to, status, scope, page, pageSize, cancellationToken);
        }

        try
        {
            var repository = countFactory();
            if (!await AvailableAsync(repository, cancellationToken))
            {
                return await apiClient.SearchStockCountsAsync(from, to, status, scope, page, pageSize, cancellationToken);
            }

            var found = await repository.SearchAsync(branchId, from, to, status, scope, page, pageSize, cancellationToken);
            IReadOnlyList<StockCountRowDto> items = found.Items
                .Select(row => new StockCountRowDto(row.Id, row.CountNumber, row.Status, row.Scope, row.CreatedAt,
                    row.ApprovedAt, row.CountedBy, row.ApprovedBy, row.ParentCountNumber, row.LineCount,
                    row.VarianceCount, row.NetDifference))
                .ToList();
            return ApiResult<StockCountPage>.Ok(new StockCountPage(items, page, pageSize, found.TotalCount), 200);
        }
        catch (Exception exception)
        {
            return ApiResult<StockCountPage>.Fail(
                new ApiErrorBody("DATABASE_ERROR", exception.GetBaseException().Message, null), 503);
        }
    }
}
