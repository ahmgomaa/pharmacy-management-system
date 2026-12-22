namespace Pharmacy.Application.Abstractions;

/// <summary>The orders screen's reads, in process, with no server between it and the database.</summary>
public interface IPurchaseOrderReadRepository
{
    Task<bool> CanReadAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SupplierBalance>> ListSuppliersAsync(string? query, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PurchaseOrderHeader>> ListOrdersAsync(Guid branchId, string? status, Guid? supplierId,
        DateOnly? from, DateOnly? to, int page, int pageSize, CancellationToken cancellationToken = default);

    Task<PurchaseOrderDetail?> GetOrderAsync(Guid branchId, Guid orderId, CancellationToken cancellationToken = default);
}

public sealed record SupplierBalance(Guid Id, string SupplierCode, string Name, string? Phone, string? TaxRegNo,
    decimal Balance);

public sealed record PurchaseOrderHeader(Guid Id, string Number, Guid SupplierId, string SupplierName, DateOnly OrderDate,
    string Status, decimal Total, decimal ReceivedTotal);

public sealed record PurchaseOrderLine(Guid LineId, Guid ProductId, string ProductName, Guid UnitId, decimal Quantity,
    decimal UnitCost, decimal ReceivedQuantity, decimal RemainingQuantity);

public sealed record PurchaseOrderDetail(PurchaseOrderHeader Header, IReadOnlyList<PurchaseOrderLine> Lines);
