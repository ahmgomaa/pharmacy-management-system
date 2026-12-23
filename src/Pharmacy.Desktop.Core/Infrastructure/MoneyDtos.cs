namespace Pharmacy.Desktop.Core.Infrastructure;

/// <summary>
/// The money screens: sales returns, expenses and the cash a shift moves. The rows mirror the API
/// so a screen can show what the server stores without inventing a field.
/// </summary>
public sealed record SalesReturnRowDto(Guid Id, string ReturnNumber, string InvoiceNumber, DateTimeOffset ReturnedAt,
    string Reason, decimal TotalRefund, string RefundMethod, int ItemCount, string? CreatedByName, string Status);

public sealed record SalesReturnItemDto(Guid Id, string NameEn, string NameAr, string Sku, decimal Quantity,
    decimal RefundAmount, bool Restockable);

public sealed record SalesReturnDetailDto(Guid Id, string ReturnNumber, string InvoiceNumber, DateTimeOffset ReturnedAt,
    string Reason, decimal TotalRefund, string RefundMethod, string Status, string? CreatedByName,
    IReadOnlyList<SalesReturnItemDto> Lines);

public sealed record ExpenseRowDto(Guid Id, string Number, DateOnly ExpenseDate, Guid CategoryId, string CategoryNameEn,
    string CategoryNameAr, string Description, decimal Amount, string PaymentMethod, string? ContainerName,
    string? CreatedByName, string Status, int RowVersion, Guid? CashContainerId = null);

public sealed record ExpenseCategoryDto(Guid Id, string NameEn, string NameAr);

/// <summary>
/// One expense on its way to the write. The date may be left out of a correction, which keeps the date the
/// expense already has; the request id is one per dialog, so a press whose answer was lost is not booked twice.
/// </summary>
public sealed record ExpenseWriteInput(Guid CategoryId, string Description, decimal Amount, DateOnly? ExpenseDate,
    string PaymentMethod, Guid? CashContainerId = null, int? RowVersion = null, Guid? RequestId = null);

public sealed record CashContainerDto(Guid Id, string NameEn, string NameAr, string ContainerType);
