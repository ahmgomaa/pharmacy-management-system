namespace Pharmacy.Application.Abstractions;

/// <summary>
/// A sales return, in process. Same rules the API applied while it existed: a completed sale of this
/// branch, a positive quantity that does not exceed what is still returnable, a refund that goes back the
/// way the till pays out, stock back on the shelf only for the lines that are restockable, and a credit
/// sale's receivable taken back down. The return, its lines, the movements and the ledger entry are one
/// transaction.
/// </summary>
public interface ISalesReturnWriteRepository
{
    /// <summary>Whether the database answers at all, so a terminal without one falls back deliberately.</summary>
    Task<bool> CanReadAsync(CancellationToken cancellationToken = default);

    Task<SalesReturnWriteResult> CreateAsync(SalesReturnWriteRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// The sale a receipt number names at this branch, with its lines and how it was paid - what the return
    /// screen shows before anything is returned. Null when no sale carries that number.
    /// </summary>
    Task<SalesReturnSale?> FindSaleAsync(Guid branchId, string receipt, CancellationToken cancellationToken = default);
}

/// <summary>One sale as the return screen needs it: the header, its lines and the tenders behind it.</summary>
public sealed record SalesReturnSale(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal TotalAmount,
    string PaymentStatus, string Status, IReadOnlyList<SalesReturnSaleLine> Lines, IReadOnlyList<string> Tenders);

public sealed record SalesReturnSaleLine(Guid Id, Guid ProductId, string NameAr, string NameEn, decimal Units,
    decimal UnitPrice, decimal TaxAmount, decimal LineTotal);

public sealed record SalesReturnWriteRequest(Guid BranchId, Guid UserId, Guid SaleId, string Reason,
    string RefundMethod, IReadOnlyList<SalesReturnWriteLine> Lines, DateOnly? ReturnDate = null,
    bool AllowElectronicTenders = false);

public sealed record SalesReturnWriteLine(Guid SaleLineId, decimal Quantity, bool Restockable);

public sealed record SalesReturnLineResult(Guid SaleLineId, decimal Quantity, decimal Refund, bool Restockable);

public sealed record SalesReturnWriteResult(bool Success, Guid ReturnId, string ReturnNumber, Guid SaleId,
    string InvoiceNumber, decimal TotalRefund, string RefundMethod, string Status,
    IReadOnlyList<SalesReturnLineResult> Lines, string? ErrorCode = null, string? ErrorMessage = null,
    int StatusCode = 200)
{
    public static SalesReturnWriteResult Fail(string code, string message, int statusCode) =>
        new(false, Guid.Empty, string.Empty, Guid.Empty, string.Empty, 0m, string.Empty, string.Empty, [], code,
            message, statusCode);
}
