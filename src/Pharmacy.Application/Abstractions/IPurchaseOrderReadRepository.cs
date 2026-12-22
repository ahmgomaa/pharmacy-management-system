namespace Pharmacy.Application.Abstractions;

/// <summary>The orders screen's reads, in process, with no server between it and the database.</summary>
public interface IPurchaseOrderReadRepository
{
    Task<bool> CanReadAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SupplierBalance>> ListSuppliersAsync(string? query, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PurchaseOrderHeader>> ListOrdersAsync(Guid branchId, string? status, Guid? supplierId,
        DateOnly? from, DateOnly? to, int page, int pageSize, CancellationToken cancellationToken = default);

    Task<PurchaseOrderDetail?> GetOrderAsync(Guid branchId, Guid orderId, CancellationToken cancellationToken = default);

    /// <summary>Supplier returns booked at this branch, newest first, for the returns tab.</summary>
    Task<IReadOnlyList<SupplierReturnSummary>> ListReturnsAsync(Guid branchId, Guid? supplierId, DateOnly? from,
        DateOnly? to, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>Items below their minimum stock, with the rate of sale and the last cost and supplier.</summary>
    Task<IReadOnlyList<ReorderSuggestionRow>> ListReorderSuggestionsAsync(Guid branchId, string? term, int limit,
        CancellationToken cancellationToken = default);
}

public sealed record SupplierBalance(Guid Id, string SupplierCode, string Name, string? Phone, string? TaxRegNo,
    decimal Balance);

public sealed record PurchaseOrderHeader(Guid Id, string Number, Guid SupplierId, string SupplierName, DateOnly OrderDate,
    string Status, decimal Total, decimal ReceivedTotal);

public sealed record PurchaseOrderLine(Guid LineId, Guid ProductId, string ProductName, Guid UnitId, decimal Quantity,
    decimal UnitCost, decimal ReceivedQuantity, decimal RemainingQuantity);

public sealed record PurchaseOrderDetail(PurchaseOrderHeader Header, IReadOnlyList<PurchaseOrderLine> Lines);

public sealed record SupplierReturnSummary(Guid Id, string Number, string ReturnType, Guid SupplierId,
    string SupplierName, DateOnly ReturnDate, string Status, decimal TotalCredit);

public sealed record ReorderSuggestionRow(Guid ProductId, string Sku, string NameAr, string NameEn, decimal MinimumStock,
    decimal Available, decimal Units30, decimal Units90, decimal PerDay30, decimal PerDay90, int PackSize,
    decimal LastCost, Guid? LastSupplierId, string? LastSupplierName);
