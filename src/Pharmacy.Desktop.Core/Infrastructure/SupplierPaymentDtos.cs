namespace Pharmacy.Desktop.Core.Infrastructure;

/// <summary>
/// Supplier balances and the payments that bring them down. A balance is what was bought on posted
/// goods receipts less what has been paid, on top of the supplier's opening balance.
/// </summary>
/// <summary>A drawer or safe the money can come out of.</summary>
public sealed record CashContainerDto(Guid Id, string NameEn, string NameAr, string ContainerType);

public sealed record SupplierBalanceDto(Guid Id, string SupplierCode, string Name, string? Phone,
    decimal OpeningBalance, decimal Purchased, decimal Paid, decimal Owed);

public sealed record SupplierPaymentDto(Guid Id, string Number, Guid SupplierId, string SupplierName,
    DateTimeOffset PaidAt, decimal Amount, string PaymentMethod, string? Reference, string? ContainerName,
    string? CreatedByName);

public sealed record SupplierPaymentInput(Guid SupplierId, decimal Amount, string PaymentMethod,
    string? Reference = null, Guid? CashContainerId = null, string? Notes = null);
