namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record BatchDto(Guid Id, Guid ProductId, string BatchNumber, DateOnly ExpiryDate, string Status, decimal OnHand, decimal UnitCost);

public sealed record ShiftDto(Guid Id, Guid RegisterId, decimal OpeningAmount, string Status, DateTimeOffset OpenedAt);

public sealed record SaleLineResultDto(Guid Id, Guid ProductId, string NameAr, string NameEn, decimal Units, decimal UnitPrice, decimal LineTotal);

public sealed record SaleResultDto(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal TotalAmount, string Status, IReadOnlyList<SaleLineResultDto> Lines);

public sealed record SalePaymentInput(string Method, decimal Amount);

public sealed record SaleLineInput(Guid BatchId, decimal Units);
