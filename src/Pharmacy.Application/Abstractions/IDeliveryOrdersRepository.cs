namespace Pharmacy.Application.Abstractions;

/// <summary>One delivery order as the board lists it: the sale it belongs to, where it goes, and how far it got.</summary>
public sealed record DeliveryOrderSummary(
    Guid Id,
    Guid SaleId,
    string InvoiceNumber,
    decimal SaleTotal,
    string DeliveryAddress,
    decimal DeliveryFee,
    decimal CodAmount,
    string Status,
    Guid? CourierId,
    string CourierName,
    DateTimeOffset? DispatchedAt,
    DateTimeOffset? DeliveredAt,
    DateTimeOffset SaleDate);

/// <summary>The branch's delivery orders by state, counted over all of them and not over one page of them.</summary>
public sealed record DeliveryOrderCounts(int Pending, int OutForDelivery, int Delivered);

/// <summary>
/// The delivery board's reads from the pharmacy's own database: the orders in the window the screen asks for,
/// and the branch's counts by state. It lives here rather than in the desktop so the API and the screen that
/// runs on the pharmacy's machine answer from the same queries.
/// </summary>
public interface IDeliveryOrdersRepository
{
    Task<IReadOnlyList<DeliveryOrderSummary>> GetOrdersAsync(Guid branchId, string? status, int pageSize,
        CancellationToken cancellationToken);

    Task<DeliveryOrderCounts> GetCountsAsync(Guid branchId, CancellationToken cancellationToken);

    /// <summary>The branch's couriers, for the dispatch dialog to hand an order to.</summary>
    Task<IReadOnlyList<DeliveryCourier>> GetCouriersAsync(Guid branchId, CancellationToken cancellationToken);
}

/// <summary>A courier as the dispatch dialog lists them.</summary>
public sealed record DeliveryCourier(Guid Id, string FullName, string Phone, bool IsActive);
