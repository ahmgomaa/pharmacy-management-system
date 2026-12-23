namespace Pharmacy.Application.Abstractions;

/// <summary>
/// The orders screen's write, in process. Raising an order commits the pharmacy to buy: it writes the order
/// and its lines and nothing else - no stock moves and no money leaves until a delivery is booked - but the
/// rules the controller carried move with it, because a terminal with no server calls this one.
/// </summary>
public interface IPurchaseOrderWriteRepository
{
    Task<PurchaseOrderCreateResult> CreateAsync(PurchaseOrderWriteRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>One line as the screen typed it: the product, how much of it and what it costs.</summary>
public sealed record PurchaseOrderWriteLine(Guid ProductId, decimal Quantity, decimal UnitCost);

/// <summary>
/// One order on its way to the tables. A supplier is optional only because the controller fell back to the
/// first active one; with none at all the order is refused rather than written against nobody.
/// </summary>
public sealed record PurchaseOrderWriteRequest(Guid? SupplierId, DateOnly? ExpectedDate, string? Notes,
    IReadOnlyList<PurchaseOrderWriteLine> Lines, Guid BranchId, Guid UserId);

public sealed record PurchaseOrderCreatedLine(Guid ProductId, string ProductName, Guid UnitId, decimal Quantity,
    decimal UnitCost);

public sealed record PurchaseOrderCreated(Guid Id, string Number, Guid SupplierId, string SupplierName,
    DateOnly OrderDate, DateOnly? ExpectedDate, string Status, string? Notes, decimal Total,
    IReadOnlyList<PurchaseOrderCreatedLine> Lines);

public sealed record PurchaseOrderCreateResult(bool Success, PurchaseOrderCreated? Order, string? ErrorCode = null,
    string? ErrorMessage = null, int StatusCode = 200)
{
    public static PurchaseOrderCreateResult Fail(string code, string message, int statusCode) =>
        new(false, null, code, message, statusCode);

    public static PurchaseOrderCreateResult Ok(PurchaseOrderCreated order) => new(true, order);
}
