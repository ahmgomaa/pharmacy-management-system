using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.UnitTests;

/// <summary>
/// The demo client behind the stock count screen, served the way the real repository serves it: the screen's
/// gateway reads a repository, so the tests give it one over the same demo data. A call this fake cannot answer
/// throws rather than answering empty - an empty answer would look like "no counts" and hide a missing read.
/// </summary>
internal sealed class DemoStockCountRepository(DemoApiClient client) : IStockCountWriteRepository
{
    public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public async Task<IReadOnlyList<StockCountApprover>> GetApproversAsync(CancellationToken cancellationToken = default)
    {
        var result = await client.GetApproversAsync(cancellationToken);
        return result.Value is null
            ? throw new InvalidOperationException("The demo client refused the approver picker: " + result.Error?.Message)
            : result.Value.Select(approver => new StockCountApprover(approver.Id, approver.Username, approver.FullName))
                .ToList();
    }

    public async Task<StockCountWriteResult> CreateAsync(StockCountWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = await client.CreateStockCountAsync(
            request.Lines.Select(line => new StockCountLineInput(line.BatchId, line.CountedQuantity, line.Reason)).ToList(),
            request.Scope, request.ParentCountId, cancellationToken);
        return Map(result);
    }

    public async Task<StockCountWriteResult> PostAsync(Guid countId, Guid? approverId, Guid userId, Guid branchId,
        CancellationToken cancellationToken = default) =>
        Map(await client.PostStockCountAsync(countId, approverId, cancellationToken));

    public async Task<StockCountWriteResult> ApproveAsync(Guid countId, Guid userId, Guid branchId,
        CancellationToken cancellationToken = default) =>
        Map(await client.ApproveStockCountAsync(countId, cancellationToken));

    public async Task<StockCountDetail?> GetAsync(Guid countId, CancellationToken cancellationToken = default)
    {
        var result = await client.GetStockCountAsync(countId, cancellationToken);
        return result.Value is null ? null : Map(result.Value);
    }

    public async Task<StockCountSummaryPage> SearchAsync(Guid branchId, DateOnly? from, DateOnly? to, string? status,
        string? scope, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var result = await client.SearchStockCountsAsync(from, to, status, scope, page, pageSize, cancellationToken);
        var found = result.Value ?? throw new InvalidOperationException(
            "The demo client refused the count history: " + result.Error?.Message);
        return new StockCountSummaryPage(
            found.Items.Select(row => new StockCountSummary(row.Id, row.CountNumber, row.Status, row.Scope,
                row.CreatedAt, row.ApprovedAt, row.CountedBy, row.ApprovedBy, row.ParentCountNumber, row.LineCount,
                row.VarianceCount, row.NetDifference)).ToList(),
            found.TotalCount);
    }

    public async Task<StockCountItemPage> SearchItemsAsync(string? term, int page, int pageSize,
        CancellationToken cancellationToken = default)
    {
        var result = await client.GetPageAsync(term, page, pageSize, cancellationToken);
        var found = result.Value ?? throw new InvalidOperationException(
            "The demo client refused the item search: " + result.Error?.Message);
        return new StockCountItemPage(
            found.Items.Select(item => new StockCountItem(item.Id, item.Sku, item.NameAr, item.NameEn,
                item.GenericName, item.PharmaceuticalForm, item.Route, item.UnitsPerPack, item.SellingPrice,
                item.PrescriptionRequired, item.ControlledClass, item.IsActive)).ToList(),
            found.TotalCount);
    }

    private static StockCountWriteResult Map(ApiResult<StockCountDetailDto> result) =>
        result is { IsSuccess: true, Value: { } count }
            ? new StockCountWriteResult(true, Map(count))
            : StockCountWriteResult.Fail(result.Error?.Code ?? "INVALID_REQUEST",
                result.Error?.Message ?? "The count was refused.", 400);

    private static StockCountDetail Map(StockCountDetailDto count) =>
        new(count.Id, count.CountNumber, count.Status, count.Scope, count.CreatedAt, count.ParentCountId,
            count.ParentCountNumber, count.CountedByUserId,
            count.Lines.Select(line => new StockCountLineRow(line.BatchId, line.SystemQuantity, line.CountedQuantity,
                line.Difference, line.Reason, line.Sku, line.NameAr, line.NameEn, line.BatchNumber,
                line.ExpiryDate)).ToList());
}

/// <summary>
/// The batches the sheet is built from, and nothing else: the screen asks the till's repository for those, and a
/// call this fake is not built for throws so a new read cannot slip through unnoticed.
/// </summary>
internal sealed class DemoStockBatchRepository(DemoApiClient client) : ISaleRepository
{
    public string Target => "demo";

    public Task<bool> CanReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public async Task<IReadOnlyList<SaleBatch>> GetBatchesAsync(Guid productId, Guid branchId,
        CancellationToken cancellationToken = default)
    {
        var result = await client.GetBatchesAsync(productId, cancellationToken);
        var batches = result.Value ?? throw new InvalidOperationException(
            "The demo client refused the item's batches: " + result.Error?.Message);
        return batches.Select(batch => new SaleBatch(batch.Id, batch.ProductId, batch.BatchNumber, batch.ExpiryDate,
            batch.OnHand, batch.UnitCost, batch.Status)).ToList();
    }

    public Task<IReadOnlyList<SaleSummary>> SearchSalesAsync(Guid branchId, string? receiptNo, Guid? customerId,
        int limit, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<SaleShift?> GetCurrentShiftAsync(Guid branchId, Guid? registerId,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<SaleShift> OpenShiftAsync(Guid branchId, Guid userId, decimal openingAmount, Guid? registerId,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<SaleCatalogueItem>> SearchAsync(string? term, Guid branchId, int limit = 20,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<SaleCatalogueItem>> GetByBarcodeMatchesAsync(string code, Guid branchId,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<SaleUnit>> GetUnitsAsync(Guid productId,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
