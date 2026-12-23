namespace Pharmacy.Application.Abstractions;

/// <summary>
/// What each supplier is owed, read from the terminal's own tables: the opening balance, what the branch
/// has received from them, and what it has paid them. It lives here rather than in the desktop so the same
/// read can serve the API and the screen that runs on the pharmacy's machine.
/// </summary>
public sealed record SupplierBalanceSummary(
    Guid Id,
    string SupplierCode,
    string Name,
    string? Phone,
    decimal OpeningBalance,
    decimal Purchased,
    decimal Paid,
    decimal Owed);

/// <summary>One payment to a supplier, as the screen lists it: what it was, where it came from, who booked it.</summary>
public sealed record SupplierPaymentSummary(
    Guid Id,
    string Number,
    Guid SupplierId,
    string SupplierName,
    DateTimeOffset PaidAt,
    decimal Amount,
    string PaymentMethod,
    string? Reference,
    string? ContainerName,
    string? CreatedByName);

/// <summary>A drawer or a safe the money can come out of, named in both languages so the screen picks one.</summary>
public sealed record CashContainerSummary(Guid Id, string NameEn, string NameAr, string ContainerType);

/// <summary>
/// The supplier payments screen's reads, served from the pharmacy's own database: the balances, the payments
/// already made in a window, and the drawers and safes a cash payment comes out of. A machine with no
/// database of its own gets null from the gateway and asks the server, as it always did.
/// </summary>
public interface ISupplierPaymentsRepository
{
    Task<IReadOnlyList<SupplierBalanceSummary>> GetBalancesAsync(Guid branchId, string? query, int pageSize,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<SupplierPaymentSummary>> GetPaymentsAsync(Guid branchId, Guid? supplierId, DateOnly from,
        DateOnly to, int pageSize, CancellationToken cancellationToken);

    Task<IReadOnlyList<CashContainerSummary>> GetContainersAsync(Guid branchId, CancellationToken cancellationToken);

    /// <summary>
    /// Books a payment to a supplier: the payment row, the drawer movement when it is cash, the credit on the
    /// supplier's ledger and the entry in the books, in one transaction. It carries the rules the controller
    /// carried, because a terminal with no server calls this one.
    /// </summary>
    Task<SupplierPaymentWriteResult> CreateAsync(SupplierPaymentWriteRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// One payment on its way to the tables. The method decides where the money comes from: cash leaves a drawer
/// that belongs to an open shift, InstaPay and wallet are labels with no container.
/// </summary>
public sealed record SupplierPaymentWriteRequest(Guid SupplierId, decimal Amount, string? PaymentMethod,
    string? Reference, Guid? CashContainerId, string? Notes, Guid BranchId, Guid UserId);

/// <summary>The payment as it was written, and what the supplier is owed once it landed.</summary>
public sealed record SupplierPaymentWritten(SupplierPaymentSummary Payment, decimal Balance);

public sealed record SupplierPaymentWriteResult(bool Success, SupplierPaymentWritten? Written,
    string? ErrorCode = null, string? ErrorMessage = null, int StatusCode = 200)
{
    public static SupplierPaymentWriteResult Fail(string code, string message, int statusCode) =>
        new(false, null, code, message, statusCode);

    public static SupplierPaymentWriteResult Ok(SupplierPaymentWritten written) => new(true, written);
}
