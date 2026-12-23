namespace Pharmacy.Application.Abstractions;

/// <summary>
/// The customers screen's writes, in process: a save and a receipt. The API keeps its own controller until it
/// is deleted, and both paths run these rules, so a code is only issued once, a row version means what it says,
/// and a payment larger than the debt is refused wherever it is taken.
/// </summary>
public interface ICustomerWriteRepository
{
    /// <summary>Creates a customer, or updates one when the request names it. The code is issued when none is given.</summary>
    Task<CustomerSaveResult> SaveAsync(CustomerSaveRequest request, Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes a payment against what the customer owes: the receipt, the ledger credit and, for cash, the
    /// movement in the shift's drawer.
    /// </summary>
    Task<CustomerReceiptResult> TakePaymentAsync(CustomerReceiptRequest request,
        CancellationToken cancellationToken = default);
}

public sealed record CustomerSaveRequest(Guid? Id, string? CustomerCode, string FullName, string? Phone,
    string? Address, decimal CreditLimit, bool? IsActive, int? RowVersion);

public sealed record CustomerSaved(Guid Id, string CustomerCode, string FullName, string? Phone, string? Address,
    decimal CreditLimit, bool IsActive, int RowVersion, bool IsBlacklisted);

public sealed record CustomerSaveResult(bool Success, CustomerSaved? Customer, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static CustomerSaveResult Fail(string code, string message, int statusCode) =>
        new(false, null, code, message, statusCode);

    public static CustomerSaveResult Ok(CustomerSaved customer) => new(true, customer);
}

/// <summary>
/// One receipt. The request id is minted by the caller for one attempt and repeated when that attempt is
/// retried, so a lost response cannot take the money twice.
/// </summary>
public sealed record CustomerReceiptRequest(Guid CustomerId, decimal Amount, string Method, Guid BranchId,
    Guid UserId, string? Reference = null, string? Notes = null, Guid? RequestId = null);

public sealed record CustomerReceiptResult(bool Success, Guid PaymentId, string PaymentNumber, Guid CustomerId,
    string CustomerName, decimal Amount, string Method, decimal BalanceBefore, decimal BalanceAfter, Guid? ShiftId,
    string? ErrorCode = null, string? ErrorMessage = null, int StatusCode = 200)
{
    public static CustomerReceiptResult Fail(string code, string message, int statusCode) =>
        new(false, Guid.Empty, string.Empty, Guid.Empty, string.Empty, 0m, string.Empty, 0m, 0m, null,
            code, message, statusCode);
}
