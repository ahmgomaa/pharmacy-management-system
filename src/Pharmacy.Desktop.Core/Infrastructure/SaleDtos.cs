namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record BatchDto(Guid Id, Guid ProductId, string BatchNumber, DateOnly ExpiryDate, string Status, decimal OnHand, decimal UnitCost);

public sealed record ShiftDto(Guid Id, Guid RegisterId, decimal OpeningAmount, string Status, DateTimeOffset OpenedAt);

public sealed record SaleLineResultDto(Guid Id, Guid ProductId, string NameAr, string NameEn, decimal Units, decimal UnitPrice, decimal LineTotal);

public sealed record SaleResultDto(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal TotalAmount, string Status, IReadOnlyList<SaleLineResultDto> Lines);

public sealed record SalePaymentInput(string Method, decimal Amount);

public sealed record SaleLineInput(Guid BatchId, decimal Units, Guid? UnitId = null);

public sealed record MedicineUnitDto(Guid Id, string NameEn, string? NameAr, decimal Conversion, bool IsBaseUnit);

public sealed record SaleSummaryDto(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal TotalAmount,
    string PaymentStatus, string Status);

public sealed record SaleDetailLineDto(Guid Id, Guid ProductId, string NameAr, string NameEn, decimal Units,
    decimal UnitPrice, decimal TaxAmount, decimal LineTotal, Guid BatchId = default, string BatchNumber = "",
    DateOnly? ExpiryDate = null, int UnitsPerPack = 1, Guid? UnitId = null);

public sealed record SaleDetailDto(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal TotalAmount,
    string PaymentStatus, string Status, IReadOnlyList<SaleDetailLineDto> Lines,
    decimal DiscountPercent = 0m, string PaymentMethod = "CASH");

public sealed record ReturnLineInput(Guid SaleLineId, decimal Quantity, bool Restockable);

public sealed record ReturnResultDto(Guid Id, string Status, decimal TotalRefund, IReadOnlyList<ReturnLineResultDto> Lines);

public sealed record ReturnLineResultDto(Guid SaleLineId, decimal Quantity, decimal Refund, bool Restockable);

public sealed record ShiftDetailDto(Guid Id, Guid RegisterId, Guid BranchId, decimal OpeningAmount,
    decimal? ExpectedClosingAmount, decimal? ActualClosingAmount, decimal? Variance,
    DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt, string Status);

public sealed record CashMovementDto(Guid Id, Guid? ShiftId, string MovementType, decimal Amount,
    string? Description, DateTimeOffset CreatedAt);
