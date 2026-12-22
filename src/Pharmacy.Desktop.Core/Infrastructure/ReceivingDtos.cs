namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record GoodsReceiptLineInput(Guid ProductId, string BatchNumber, DateOnly ExpiryDate, decimal Quantity,
    decimal UnitCost, decimal BonusQuantity = 0m, string? LocationCode = null, decimal DiscountAmount = 0m,
    decimal TaxPercent = 0m);

/// <summary>
/// The rest of the purchase invoice: what was handed over in cash, the distributor's own discount, the real
/// price that was negotiated, when the balance falls due and the receiver's notes.
/// </summary>
public sealed record ReceivingInvoiceDetails(DateOnly? DueDate = null, decimal CashPaid = 0m,
    decimal CompanyDiscount = 0m, decimal? RealPurchasePrice = null, string? Notes = null);

/// <summary>One supplier the receipt can be booked to, with the balance the ledger shows.</summary>
public sealed record SupplierDto(Guid Id, string SupplierCode, string Name, string? Phone, string? TaxRegNo,
    decimal Balance)
{
    public string Label => string.IsNullOrWhiteSpace(SupplierCode) ? Name : SupplierCode + " · " + Name;
}

public sealed record GoodsReceiptResultDto(Guid Id, string ReceiptNumber, string Status, int BatchCount);

public sealed record ReceivedBatchDto(Guid Id, Guid ProductId, string BatchNumber, DateOnly ExpiryDate, decimal OnHand, decimal UnitCost);
