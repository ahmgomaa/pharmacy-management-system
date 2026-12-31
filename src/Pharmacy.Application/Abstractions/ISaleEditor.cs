namespace Pharmacy.Application.Abstractions;

/// <summary>
/// Correcting a sale that has already been posted. A posted sale is not rewritten: the stock it took goes back
/// on the shelf as a reversal movement, the entry it posted is reversed and marked, the customer's account gets
/// the charge taken back, and the corrected lines are posted as their own movements and their own entry - all in
/// one transaction. The invoice number, the shift and the customer's copy stay what they were.
/// </summary>
public interface ISaleEditor
{
    /// <summary>
    /// The sale as the till can correct it: its lines with the batch and unit each was sold in, its tenders, and
    /// the three facts that decide whether it may be corrected at all.
    /// </summary>
    Task<SaleEditDetail?> FindForEditAsync(Guid branchId, string invoiceNumber,
        CancellationToken cancellationToken = default);

    Task<SaleWriteResult> UpdateAsync(SaleEditRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// One sale and everything the correction needs to know before it starts: the shift that took the money and
/// whether it is still open, whether a return has already been taken against the invoice, and whether the
/// invoice dispensed a prescription. Each of those makes the sale uncorrectable, and the screen says which.
/// </summary>
public sealed record SaleEditDetail(Guid SaleId, string InvoiceNumber, Guid ShiftId, string ShiftStatus,
    Guid? CustomerId, decimal DiscountPercent, int RowVersion, bool HasReturn, bool HasPrescription,
    IReadOnlyList<SaleEditLine> Lines, IReadOnlyList<SaleEditPayment> Payments);

public sealed record SaleEditLine(Guid ProductId, string NameAr, string NameEn, int UnitsPerPack,
    Guid? BatchId, string? BatchNumber, DateOnly ExpiryDate, Guid? UnitId, decimal Units, decimal Quantity,
    decimal UnitPrice, decimal LineTotal);

public sealed record SaleEditPayment(string Method, decimal Amount, decimal? TenderedAmount);

/// <summary>The corrected basket, in the same shape a sale is posted in, for the same pricing rules.</summary>
/// <remarks>
/// <paramref name="ExpectedRowVersion"/> is the version of the invoice the caller read before it started. The
/// write takes the invoice row under a lock and refuses when the two disagree, so a correction that was opened
/// on yesterday's copy of the invoice cannot overwrite a correction somebody else has already posted.
/// </remarks>
public sealed record SaleEditRequest(Guid SaleId, Guid BranchId, Guid UserId, IReadOnlyList<SaleWriteLine> Lines,
    IReadOnlyList<SaleWritePayment> Payments, int ExpectedRowVersion, decimal? DiscountPercent = null,
    Guid? CustomerId = null);
