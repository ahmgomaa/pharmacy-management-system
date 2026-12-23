namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record BatchDto(Guid Id, Guid ProductId, string BatchNumber, DateOnly ExpiryDate, string Status, decimal OnHand, decimal UnitCost, string ExpiryPrecision = "MONTH");

public sealed record ShiftDto(Guid Id, Guid RegisterId, decimal OpeningAmount, string Status, DateTimeOffset OpenedAt);

public sealed record SaleLineResultDto(Guid Id, Guid ProductId, string NameAr, string NameEn, decimal Units, decimal UnitPrice, decimal LineTotal);

public sealed record SaleResultDto(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal TotalAmount, string Status, IReadOnlyList<SaleLineResultDto> Lines);

public sealed record SalePaymentInput(string Method, decimal Amount, decimal? TenderedAmount = null);

public sealed record SaleLineInput(Guid BatchId, decimal Units, Guid? UnitId = null);

public sealed record MedicineUnitDto(Guid Id, string NameEn, string? NameAr, decimal Conversion, bool IsBaseUnit);

public sealed record SaleSummaryDto(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal TotalAmount,
    string PaymentStatus, string Status);

public sealed record SaleDetailLineDto(Guid Id, Guid ProductId, string NameAr, string NameEn, decimal Units,
    decimal UnitPrice, decimal TaxAmount, decimal LineTotal);

public sealed record SaleDetailDto(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal TotalAmount,
    string PaymentStatus, string Status, IReadOnlyList<SaleDetailLineDto> Lines,
    // The tenders the customer actually paid with, largest first: the return screen refunds the way the money
    // came in rather than assuming cash out of a drawer that never took it.
    IReadOnlyList<string>? Tenders = null);

public sealed record ReturnLineInput(Guid SaleLineId, decimal Quantity, bool Restockable);

public sealed record ReturnResultDto(Guid Id, string Status, decimal TotalRefund, IReadOnlyList<ReturnLineResultDto> Lines,
    string? RefundMethod = null);

public sealed record ReturnLineResultDto(Guid SaleLineId, decimal Quantity, decimal Refund, bool Restockable);

public sealed record ShiftDetailDto(Guid Id, Guid RegisterId, Guid BranchId, decimal OpeningAmount,
    decimal? ExpectedClosingAmount, decimal? ActualClosingAmount, decimal? Variance,
    DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt, string Status,
    decimal CashTotal = 0m, decimal InstapayTotal = 0m, decimal WalletTotal = 0m, decimal CreditTotal = 0m,
    decimal ExpensesTotal = 0m, decimal CashInTotal = 0m, decimal CashOutTotal = 0m, decimal RefundTotal = 0m,
    decimal ExpectedCash = 0m, string? OpenedByName = null, string? ClosedByName = null);

public sealed record CashMovementDto(Guid Id, Guid? ShiftId, string MovementType, decimal Amount,
    string? Description, DateTimeOffset CreatedAt, string? CreatedByName = null, string? Kind = null,
    string? ContainerName = null);
