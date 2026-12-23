namespace Pharmacy.Application.Abstractions;

/// <summary>
/// The purchase invoices the pharmacy has been given, read and edited in process. A posted invoice is a
/// document somebody signed: editing one is a privilege, not a screen, so the update asks the roles table for
/// purchases.edit at the moment of the write.
/// </summary>
public interface IPurchaseInvoiceRepository
{
    /// <summary>Every purchase invoice on the branch, newest first, filtered by number or supplier when asked.</summary>
    Task<IReadOnlyList<PurchaseInvoiceSummary>> ListAsync(Guid branchId, string? term, int limit,
        CancellationToken cancellationToken = default);

    /// <summary>One invoice with the figures the editor shows, or null when it does not exist.</summary>
    Task<PurchaseInvoiceDetail?> GetAsync(Guid invoiceId, Guid branchId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the invoice's own figures - what was paid in cash, the company discount, the real purchase price,
    /// the due date and the notes. The goods are not touched: what arrived on the shelf is the delivery's record.
    /// </summary>
    Task<PurchaseInvoiceEditResult> UpdateAsync(PurchaseInvoiceEdit edit, Guid userId,
        CancellationToken cancellationToken = default);
}

public sealed record PurchaseInvoiceSummary(Guid Id, string InvoiceNumber, string SupplierName, DateOnly InvoiceDate,
    DateOnly? DueDate, decimal Total, decimal CashPaid, decimal PaidTotal, string Status, int RowVersion)
{
    public decimal Remaining => Math.Round(Math.Max(0m, Total - PaidTotal), 2, MidpointRounding.AwayFromZero);
}

public sealed record PurchaseInvoiceDetail(Guid Id, string InvoiceNumber, string SupplierName, DateOnly InvoiceDate,
    DateOnly? DueDate, decimal Subtotal, decimal DiscountAmount, decimal Total, decimal CashPaid,
    decimal CompanyDiscount, decimal? RealPurchasePrice, string? Notes, string Status, int RowVersion,
    string? EnteredBy, string? LastEditedBy, DateTimeOffset? LastEditedAt);

public sealed record PurchaseInvoiceEdit(Guid Id, decimal CashPaid, decimal CompanyDiscount,
    decimal? RealPurchasePrice, DateOnly? DueDate, string? Notes, int? RowVersion);

public sealed record PurchaseInvoiceEditResult(bool Success, PurchaseInvoiceDetail? Invoice, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static PurchaseInvoiceEditResult Fail(string code, string message, int statusCode) =>
        new(false, null, code, message, statusCode);
}
