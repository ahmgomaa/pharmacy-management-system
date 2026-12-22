namespace Pharmacy.Application.Abstractions;

/// <summary>
/// Booking a delivery in, in process. It applies the same rules the API applied while it existed: a supplier,
/// a positive quantity, the batch number printed on the pack, a base unit for the product, and never more
/// than the linked order still has outstanding. The receipt, the batches, the stock balances and their
/// movements are one transaction, so a delivery is either wholly on the shelf or not at all.
/// </summary>
public interface IReceivingWriteRepository
{
    Task<GoodsReceiptWriteResult> PostAsync(GoodsReceiptWriteRequest request, CancellationToken cancellationToken = default);
}

public sealed record GoodsReceiptWriteRequest(Guid BranchId, Guid UserId, Guid? SupplierId,
    IReadOnlyList<GoodsReceiptWriteLine> Lines, string? PurchaseOrderNumber = null,
    string? SupplierInvoiceNumber = null, DateOnly? SupplierInvoiceDate = null, DateOnly? DueDate = null,
    decimal CashPaid = 0m, decimal CompanyDiscount = 0m, decimal? RealPurchasePrice = null, string? Notes = null);

public sealed record GoodsReceiptWriteLine(Guid ProductId, string BatchNumber, DateOnly ExpiryDate, decimal Quantity,
    decimal UnitCost, string? ExpiryPrecision = null, decimal BonusQuantity = 0m, string? LocationCode = null,
    decimal DiscountAmount = 0m, decimal TaxPercent = 0m);

public sealed record GoodsReceiptWriteResult(bool Success, Guid ReceiptId, string ReceiptNumber, string Status,
    int LineCount, Guid? PurchaseOrderId = null, string? PurchaseOrderStatus = null, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static GoodsReceiptWriteResult Fail(string code, string message, int statusCode) =>
        new(false, Guid.Empty, string.Empty, string.Empty, 0, null, null, code, message, statusCode);
}
