namespace Pharmacy.Application.Abstractions;

/// <summary>
/// Posting a sale, in process. It is the same set of rules the API applies while it still exists: the
/// shift must be open, a batch must be sellable and hold the stock, a controlled item needs a prescription,
/// the tender must be one of the four, and credit must fit inside what the customer has left.
/// </summary>
public interface ISaleWriteRepository
{
    Task<SaleWriteResult> CreateAsync(SaleWriteRequest request, CancellationToken cancellationToken = default);
}

public sealed record SaleWriteRequest(Guid ShiftId, Guid BranchId, Guid UserId, IReadOnlyList<SaleWriteLine> Lines,
    IReadOnlyList<SaleWritePayment> Payments, Guid? SaleId = null, Guid? PrescriptionId = null,
    decimal? DiscountPercent = null, Guid? CustomerId = null);

public sealed record SaleWriteLine(Guid BatchId, decimal Units, Guid? UnitId = null);

public sealed record SaleWritePayment(string Method, decimal Amount, decimal? TenderedAmount = null,
    decimal? ChangeAmount = null);

public sealed record SaleWriteLineResult(Guid Id, Guid ProductId, string NameAr, string NameEn, decimal Units,
    decimal UnitPrice, decimal LineTotal);

public sealed record SaleWriteResult(bool Success, Guid SaleId, string InvoiceNumber, decimal Subtotal,
    decimal DiscountAmount, decimal TaxAmount, decimal TotalAmount, IReadOnlyList<SaleWriteLineResult> Lines,
    string? ErrorCode = null, string? ErrorMessage = null)
{
    /// <summary>The HTTP status the refusal maps to, shared by the API and the desktop gateway.</summary>
    public int FailureStatusCode => ErrorCode switch
    {
        "NOT_FOUND" => 404,
        "FORBIDDEN" => 403,
        "INVALID_REQUEST" or "INVALID_TENDER" or "CUSTOMER_REQUIRED" => 400,
        _ => 409
    };

    public static SaleWriteResult Fail(string code, string message) =>
        new(false, Guid.Empty, string.Empty, 0m, 0m, 0m, 0m, [], code, message);
}
