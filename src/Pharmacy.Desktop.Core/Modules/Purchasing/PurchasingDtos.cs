namespace Pharmacy.Desktop.Core.Modules.Purchasing;

/// <summary>One supplier as the server reports it, with the balance the pharmacy owes on its ledger.</summary>
public sealed record SupplierDto(Guid Id, string SupplierCode, string Name, string? Phone, string? TaxRegNo,
    decimal OpeningBalance, decimal Balance);

/// <summary>One line of a purchase order with what has already arrived and what is still outstanding.</summary>
public sealed record PurchaseOrderLineDto(Guid LineId, Guid ProductId, string ProductName, Guid UnitId, decimal Quantity,
    decimal UnitCost, decimal ReceivedQuantity, decimal RemainingQuantity)
{
    public decimal LineTotal => Math.Round(Quantity * UnitCost, 2, MidpointRounding.AwayFromZero);

    public decimal Remaining => RemainingQuantity > 0 ? RemainingQuantity : Math.Max(0m, Quantity - ReceivedQuantity);
}

/// <summary>
/// A purchase order. The list route returns the header only (no lines, no expected date); the detail route
/// fills both in, which is why <see cref="Lines"/> can be empty on a row that came straight from the list.
/// </summary>
public sealed record PurchaseOrderDto(Guid Id, string Number, Guid SupplierId, string SupplierName, DateOnly OrderDate,
    DateOnly? ExpectedDate, string Status, string? Notes, decimal Total, decimal ReceivedTotal,
    IReadOnlyList<PurchaseOrderLineDto> Lines)
{
    public int LineCount => Lines.Count;

    public bool HasLines => Lines.Count > 0;

    public bool CanReceive => Status is "APPROVED" or "PARTIALLY_RECEIVED";

    public string SupplierLabel => string.IsNullOrWhiteSpace(SupplierName) ? "—" : SupplierName;

    public string StatusLabel => Status switch
    {
        "DRAFT" => "Draft",
        "PENDING_APPROVAL" => "Pending approval",
        "APPROVED" => "Approved",
        "PARTIALLY_RECEIVED" => "Partly received",
        "RECEIVED" => "Received",
        "CANCELLED" => "Cancelled",
        _ => Status
    };
}

public sealed record SupplierReturnLineDto(Guid Id, Guid BatchId, string BatchNumber, string ProductName, decimal Quantity,
    decimal Credit)
{
    public Guid ProductId { get; init; }

    public string Sku { get; init; } = string.Empty;
}

public sealed record SupplierReturnDto(Guid Id, string Number, string ReturnType, Guid SupplierId, string SupplierName,
    DateOnly ReturnDate, string Status, decimal TotalCredit, IReadOnlyList<SupplierReturnLineDto> Lines)
{
    public int LineCount => Lines.Count;

    public string TypeLabel => string.Equals(ReturnType, "EXPIRY", StringComparison.OrdinalIgnoreCase) ? "Expiry" : "Standard";

    public bool IsDraft => string.Equals(Status, "DRAFT", StringComparison.OrdinalIgnoreCase);

    public string StatusLabel => IsDraft ? "Draft" : "Posted";

    public decimal Quantity => Lines.Sum(line => line.Quantity);

    public string Reason { get; init; } = string.Empty;
}

public sealed record PurchaseOrderLineInput(Guid ProductId, decimal Quantity, decimal UnitCost);

public sealed record PurchaseOrderInput(Guid? SupplierId, DateOnly? ExpectedDate, string? Notes,
    IReadOnlyList<PurchaseOrderLineInput> Lines);

/// <summary>One line of a goods receipt: the batch it lands in, what was paid for, the free units and the shelf.</summary>
public sealed record PurchaseReceiptLineInput(Guid ProductId, string BatchNumber, DateOnly Expiry, decimal Quantity,
    decimal UnitCost, decimal BonusQuantity = 0m, string? LocationCode = null, string ExpiryPrecision = "MONTH");

/// <summary>The distributor's delivery as the server takes it: lines, the order it settles and the invoice behind it.</summary>
public sealed record PurchaseReceiptInput(Guid? SupplierId, string? PurchaseOrderNumber, string? SupplierInvoiceNumber,
    DateOnly? SupplierInvoiceDate, IReadOnlyList<PurchaseReceiptLineInput> Lines);

public sealed record PurchaseReceiptResultDto(Guid Id, string ReceiptNumber, string Status, int LineCount);

public sealed record SupplierReturnLineInput(Guid BatchId, decimal Quantity);

public sealed record SupplierReturnInput(Guid? SupplierId, string Reason, string ReturnType,
    IReadOnlyList<SupplierReturnLineInput> Lines, bool Draft = false);

/// <summary>What a list asks the server for: status, supplier, a date window and one page.</summary>
public sealed record OrderFilter(string? Status, Guid? SupplierId, DateOnly? From, DateOnly? To, int Page, int PageSize);
