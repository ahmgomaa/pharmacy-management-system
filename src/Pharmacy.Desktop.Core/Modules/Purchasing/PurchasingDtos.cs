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
    decimal Credit);

public sealed record SupplierReturnDto(Guid Id, string Number, string ReturnType, Guid SupplierId, string SupplierName,
    DateOnly ReturnDate, string Status, decimal TotalCredit, IReadOnlyList<SupplierReturnLineDto> Lines)
{
    public int LineCount => Lines.Count;

    public string TypeLabel => string.Equals(ReturnType, "EXPIRY", StringComparison.OrdinalIgnoreCase) ? "Expiry" : "Standard";
}

/// <summary>The receipt the server writes when an order line is received into a batch and stock.</summary>
public sealed record ReceiveReceiptDto(Guid Id, string ReceiptNumber, Guid PurchaseOrderId, string Status,
    string PurchaseOrderStatus, decimal OutstandingQuantity, IReadOnlyList<ReceivedLineDto> Lines);

public sealed record ReceivedLineDto(Guid LineId, Guid ProductId, decimal Quantity, decimal UnitCost);

public sealed record PurchaseOrderLineInput(Guid ProductId, decimal Quantity, decimal UnitCost);

public sealed record PurchaseOrderInput(Guid? SupplierId, DateOnly? ExpectedDate, string? Notes,
    IReadOnlyList<PurchaseOrderLineInput> Lines);

public sealed record ReceiveLineInput(Guid LineId, string BatchNumber, DateOnly Expiry, decimal Quantity, decimal UnitCost,
    string ExpiryPrecision = "MONTH");

public sealed record SupplierReturnLineInput(Guid BatchId, decimal Quantity);

public sealed record SupplierReturnInput(Guid? SupplierId, string Reason, string ReturnType,
    IReadOnlyList<SupplierReturnLineInput> Lines);

/// <summary>What a list asks the server for: status, supplier, a date window and one page.</summary>
public sealed record OrderFilter(string? Status, Guid? SupplierId, DateOnly? From, DateOnly? To, int Page, int PageSize);
