namespace Pharmacy.Application.Abstractions;

/// <summary>
/// What the till needs from the database: the shift it is working under, the catalogue it searches,
/// and the batches a line can be taken from. The desktop calls this in process; the API keeps its own
/// controllers until it is deleted.
/// </summary>
public interface ISaleRepository
{
    /// <summary>The database this repository talks to, host and database name only, for the status line.</summary>
    string Target { get; }

    /// <summary>True when the database answers, so a terminal with none can fall back to the server.</summary>
    Task<bool> CanReadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// A branch's sales, narrowed by a receipt number or a customer when one is given. A caller with neither
    /// gets the most recent sales rather than an empty list - a customer's history is a question the till has
    /// to be able to answer.
    /// </summary>
    Task<IReadOnlyList<SaleSummary>> SearchSalesAsync(Guid branchId, string? receiptNo, Guid? customerId, int limit,
        CancellationToken cancellationToken = default);

    /// <summary>The open shift on this branch's register, or null when nobody has opened one.</summary>
    Task<SaleShift?> GetCurrentShiftAsync(Guid branchId, Guid? registerId, CancellationToken cancellationToken = default);

    /// <summary>Opens a shift on the branch's first active register and returns it.</summary>
    Task<SaleShift> OpenShiftAsync(Guid branchId, Guid userId, decimal openingAmount, Guid? registerId,
        CancellationToken cancellationToken = default);

    /// <summary>Catalogue search for the item grid: code, English or Arabic name, with the branch's stock.</summary>
    Task<IReadOnlyList<SaleCatalogueItem>> SearchAsync(string? term, Guid branchId, int limit = 20,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Every active item carrying this barcode. More than one is normal - a supplier's own code can sit on
    /// two products - and the till must list them rather than pick one.
    /// </summary>
    Task<IReadOnlyList<SaleCatalogueItem>> GetByBarcodeMatchesAsync(string code, Guid branchId,
        CancellationToken cancellationToken = default);

    /// <summary>The units an item can be sold in, base unit included.</summary>
    Task<IReadOnlyList<SaleUnit>> GetUnitsAsync(Guid productId, CancellationToken cancellationToken = default);

    /// <summary>The batches an item can be sold from at this branch, earliest expiry first.</summary>
    Task<IReadOnlyList<SaleBatch>> GetBatchesAsync(Guid productId, Guid branchId,
        CancellationToken cancellationToken = default);
}

public sealed record SaleShift(Guid Id, Guid RegisterId, Guid BranchId, decimal OpeningAmount, string Status,
    DateTimeOffset OpenedAt);

public sealed record SaleCatalogueItem(Guid ProductId, string Sku, string NameEn, string NameAr,
    decimal SellingPrice, decimal OnHand, bool RequiresPrescription, int UnitsPerPack = 1,
    string? DefaultLocationCode = null);

public sealed record SaleUnit(Guid Id, string NameEn, string? NameAr, decimal Conversion, bool IsBaseUnit);

public sealed record SaleBatch(Guid Id, Guid ProductId, string BatchNumber, DateOnly ExpiryDate, decimal OnHand,
    decimal UnitCost, string Status, string ExpiryPrecision = "MONTH");

public sealed record SaleSummary(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal TotalAmount,
    string Status);

/// <summary>
/// A terminal that can hand back a written sale as its receipt. It is separate from <see cref="ISaleRepository"/>
/// because it is what a reprint needs and a till's ordinary reads do not: a repository that cannot answer it is
/// a terminal that cannot reprint, and it says so rather than returning an empty receipt.
/// </summary>
public interface ISaleReceiptReader
{
    /// <summary>
    /// One sale as its receipt: the header, its lines and the tenders it was paid with. A reprint has to come
    /// from what was written, not from text kept on a screen, because the screen is long gone by then and a
    /// receipt that no longer matches the sale is worse than no receipt.
    /// </summary>
    Task<SaleReceipt?> GetReceiptAsync(Guid branchId, string invoiceNumber,
        CancellationToken cancellationToken = default);
}

/// <summary>A sale as it is printed: the header, the lines and the tenders that paid for it.</summary>
public sealed record SaleReceipt(string InvoiceNumber, DateTimeOffset SaleDate, string? CustomerName,
    decimal Subtotal, decimal DiscountAmount, decimal TaxAmount, decimal RoundingAmount, decimal TotalAmount,
    IReadOnlyList<SaleReceiptLine> Lines, IReadOnlyList<SaleReceiptPayment> Payments);

public sealed record SaleReceiptLine(string NameAr, string NameEn, decimal Quantity, decimal UnitPrice,
    decimal LineTotal);

public sealed record SaleReceiptPayment(string Method, decimal Amount, decimal? TenderedAmount,
    decimal? ChangeAmount);
