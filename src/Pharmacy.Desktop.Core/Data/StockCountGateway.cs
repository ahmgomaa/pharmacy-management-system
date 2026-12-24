using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The stock count screen's one path: this terminal's own database. The approver picker, the batches of an
/// item, the sheet, the count, its posting and its approval are all answered here. A count that cannot reach
/// the database says so instead of asking a server that no longer exists - a count applied against the wrong
/// stock is a shelf nobody can trust.
/// </summary>
public sealed class StockCountGateway(Func<IStockCountWriteRepository>? countFactory,
    Func<ISaleRepository>? saleFactory, SessionContext session)
{
    public string? UnavailableReason { get; private set; }

    /// <summary>
    /// What the screen says when this terminal cannot reach its own database. The counter has to be able to act
    /// on it: what was tried, and what to do about it.
    /// </summary>
    public string UnreachableSentence =>
        "This terminal cannot reach its own database"
        + (string.IsNullOrWhiteSpace(UnavailableReason) ? "." : " (" + UnavailableReason + ").")
        + " Check that the database is running on this machine, then try again. Nothing was sent to a server.";

    private ApiResult<T> Unreachable<T>() =>
        ApiResult<T>.Fail(new ApiErrorBody("NO_DATABASE", UnreachableSentence, null), 503);

    public async Task<ApiResult<IReadOnlyList<ApproverDto>>> GetApproversAsync(CancellationToken cancellationToken)
    {
        if (countFactory is null)
        {
            UnavailableReason ??= "no database connection is configured on this terminal";
            return Unreachable<IReadOnlyList<ApproverDto>>();
        }

        try
        {
            var approvers = await countFactory().GetApproversAsync(cancellationToken);
            UnavailableReason = null;
            IReadOnlyList<ApproverDto> mapped = approvers
                .Select(approver => new ApproverDto(approver.Id, approver.Username, approver.FullName))
                .ToList();
            return ApiResult<IReadOnlyList<ApproverDto>>.Ok(mapped, 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<IReadOnlyList<ApproverDto>>();
        }
    }

    public async Task<ApiResult<IReadOnlyList<BatchDto>>> GetBatchesAsync(Guid productId, CancellationToken cancellationToken)
    {
        if (saleFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason ??= saleFactory is null
                ? "no database connection is configured on this terminal"
                : "no branch is signed in on this terminal";
            return Unreachable<IReadOnlyList<BatchDto>>();
        }

        try
        {
            var batches = await saleFactory().GetBatchesAsync(productId, branchId, cancellationToken);
            UnavailableReason = null;
            IReadOnlyList<BatchDto> mapped = batches
                .Select(batch => new BatchDto(batch.Id, productId, batch.BatchNumber, batch.ExpiryDate, batch.Status,
                    batch.OnHand, batch.UnitCost))
                .ToList();
            return ApiResult<IReadOnlyList<BatchDto>>.Ok(mapped, 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<IReadOnlyList<BatchDto>>();
        }
    }

    public async Task<ApiResult<StockCountDetailDto>> CreateAsync(IReadOnlyList<StockCountLineInput> lines, string? scope,
        Guid? parentCountId, CancellationToken cancellationToken)
    {
        if (countFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            UnavailableReason ??= countFactory is null
                ? "no database connection is configured on this terminal"
                : "no branch or user is signed in on this terminal";
            return Unreachable<StockCountDetailDto>();
        }

        try
        {
            var request = new StockCountWriteRequest(branchId, userId,
                lines.Select(line => new StockCountWriteLine(line.BatchId, line.CountedQuantity, line.Reason)).ToList(),
                scope, parentCountId);
            var result = await countFactory().CreateAsync(request, cancellationToken);
            UnavailableReason = null;
            return Map(result);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<StockCountDetailDto>();
        }
    }

    public async Task<ApiResult<StockCountDetailDto>> PostAsync(Guid countId, Guid? approverId,
        CancellationToken cancellationToken)
    {
        if (countFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            UnavailableReason ??= countFactory is null
                ? "no database connection is configured on this terminal"
                : "no branch or user is signed in on this terminal";
            return Unreachable<StockCountDetailDto>();
        }

        try
        {
            var result = await countFactory().PostAsync(countId, approverId, userId, branchId, cancellationToken);
            UnavailableReason = null;
            return Map(result);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<StockCountDetailDto>();
        }
    }

    public async Task<ApiResult<StockCountDetailDto>> ApproveAsync(Guid countId, CancellationToken cancellationToken)
    {
        if (countFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            UnavailableReason ??= countFactory is null
                ? "no database connection is configured on this terminal"
                : "no branch or user is signed in on this terminal";
            return Unreachable<StockCountDetailDto>();
        }

        try
        {
            var result = await countFactory().ApproveAsync(countId, userId, branchId, cancellationToken);
            UnavailableReason = null;
            return Map(result);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<StockCountDetailDto>();
        }
    }

    public async Task<ApiResult<StockCountDetailDto>> GetAsync(Guid countId, CancellationToken cancellationToken)
    {
        if (countFactory is null)
        {
            UnavailableReason ??= "no database connection is configured on this terminal";
            return Unreachable<StockCountDetailDto>();
        }

        try
        {
            var detail = await countFactory().GetAsync(countId, cancellationToken);
            UnavailableReason = null;
            return detail is null
                ? ApiResult<StockCountDetailDto>.Fail(
                    new ApiErrorBody("NOT_FOUND", "No stock count exists with that identifier.", null), 404)
                : ApiResult<StockCountDetailDto>.Ok(Map(detail), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<StockCountDetailDto>();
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
            UnavailableReason ??= "no database connection is configured on this terminal";
            return Unreachable<MedicinePage>();
        }

        try
        {
            var found = await countFactory().SearchItemsAsync(term, page, pageSize, cancellationToken);
            UnavailableReason = null;
            IReadOnlyList<MedicineDto> items = found.Items
                .Select(item => new MedicineDto(item.Id, item.Sku, item.NameAr, item.NameEn, item.GenericName,
                    item.PharmaceuticalForm, item.Route, item.UnitsPerPack, item.SellingPrice,
                    item.PrescriptionRequired, item.ControlledClass, item.IsActive))
                .ToList();
            return ApiResult<MedicinePage>.Ok(new MedicinePage(items, page, pageSize, found.TotalCount), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<MedicinePage>();
        }
    }

    public async Task<ApiResult<StockCountPage>> SearchHistoryAsync(DateOnly? from, DateOnly? to, string? status,
        string? scope, int page, int pageSize, CancellationToken cancellationToken)
    {
        if (countFactory is null || session.BranchId is not { } branchId)
        {
            UnavailableReason ??= countFactory is null
                ? "no database connection is configured on this terminal"
                : "no branch is signed in on this terminal";
            return Unreachable<StockCountPage>();
        }

        try
        {
            var found = await countFactory().SearchAsync(branchId, from, to, status, scope, page, pageSize,
                cancellationToken);
            UnavailableReason = null;
            IReadOnlyList<StockCountRowDto> items = found.Items
                .Select(row => new StockCountRowDto(row.Id, row.CountNumber, row.Status, row.Scope, row.CreatedAt,
                    row.ApprovedAt, row.CountedBy, row.ApprovedBy, row.ParentCountNumber, row.LineCount,
                    row.VarianceCount, row.NetDifference))
                .ToList();
            return ApiResult<StockCountPage>.Ok(new StockCountPage(items, page, pageSize, found.TotalCount), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<StockCountPage>();
        }
    }
}
