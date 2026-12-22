namespace Pharmacy.Application.Abstractions;

/// <summary>
/// One line of a supplier invoice: what the supplier billed for a delivery, not what the shelf holds.
/// The stock moved when the receipt was posted, so nothing here changes a balance.
/// </summary>
public sealed record SupplierInvoiceLineRecord(Guid Id, Guid? GoodsReceiptItemId, string Description, decimal Quantity,
    decimal UnitCost, decimal DiscountAmount, decimal TaxAmount, decimal LineTotal);

/// <summary>A supplier invoice as the screen reads it: the header, the supplier's name and the billed lines.</summary>
public sealed record SupplierInvoiceRecord(Guid Id, Guid SupplierId, string SupplierName, Guid? GoodsReceiptId,
    string InvoiceNumber, DateOnly InvoiceDate, DateOnly? DueDate, decimal Subtotal, decimal DiscountAmount,
    decimal TaxAmount, decimal TotalAmount, string Status, int RowVersion, IReadOnlyList<SupplierInvoiceLineRecord> Lines);

/// <summary>One line as the screen sends it back. The line total is worked out from the quantity and cost.</summary>
public sealed record SupplierInvoiceLineEdit(string Description, decimal Quantity, decimal UnitCost,
    decimal DiscountAmount = 0m, decimal TaxAmount = 0m);

/// <summary>
/// An edit to an invoice header and its lines. RowVersion is the version the screen was showing: an edit
/// against a version someone else has already replaced is refused rather than overwriting their work.
/// </summary>
public sealed record SupplierInvoiceEdit(string InvoiceNumber, DateOnly InvoiceDate, DateOnly? DueDate,
    decimal DiscountAmount, decimal TaxAmount, IReadOnlyList<SupplierInvoiceLineEdit> Lines, int RowVersion);

/// <summary>What happened to a save. A refused save carries a code and a sentence the screen can show as it is.</summary>
public sealed record SupplierInvoiceSaveResult(SupplierInvoiceRecord? Invoice, string? ErrorCode, string? ErrorMessage)
{
    public bool IsSaved => Invoice is not null && ErrorCode is null;

    public static SupplierInvoiceSaveResult Saved(SupplierInvoiceRecord invoice) => new(invoice, null, null);

    public static SupplierInvoiceSaveResult Refused(string code, string message) => new(null, code, message);
}

/// <summary>
/// Reading and correcting a supplier invoice. The invoice says what we owe: editing it never moves stock,
/// and a difference between what was billed and what was received belongs to a supplier return or a credit.
/// </summary>
public interface ISupplierInvoiceRepository
{
    /// <summary>The invoice with its lines, or null when no invoice has that id on this branch.</summary>
    Task<SupplierInvoiceRecord?> GetAsync(Guid invoiceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a corrected header and its lines and returns the invoice as it now stands. Refused with
    /// NOT_FOUND, NOT_EDITABLE when a payment is recorded against it, STALE when the screen was showing an
    /// older version, or INVALID_REQUEST when the edit itself does not hold up.
    /// </summary>
    Task<SupplierInvoiceSaveResult> SaveAsync(Guid invoiceId, SupplierInvoiceEdit edit, Guid userId,
        CancellationToken cancellationToken = default);
}
