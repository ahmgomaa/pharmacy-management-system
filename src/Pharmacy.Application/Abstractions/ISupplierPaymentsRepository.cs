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
}
