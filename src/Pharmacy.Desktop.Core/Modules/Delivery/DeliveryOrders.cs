namespace Pharmacy.Desktop.Core.Modules.Delivery;

public sealed record CourierDto(Guid Id, string FullName, string Phone, bool IsActive);

public sealed record DeliveryOrderRowDto(Guid Id, Guid SaleId, string InvoiceNumber, decimal SaleTotal,
    string DeliveryAddress, decimal DeliveryFee, decimal CodAmount, string Status, Guid? CourierId,
    string CourierName, DateTimeOffset? DispatchedAt, DateTimeOffset? DeliveredAt, DateTimeOffset SaleDate)
{
    public bool CanDispatch => Status is "PENDING" or "ASSIGNED";

    public bool CanDeliver => Status == "OUT_FOR_DELIVERY";
}

public sealed record DeliveryOrderCountsDto(int Pending, int OutForDelivery, int Delivered);

public sealed record DeliveryOrdersPageDto(DeliveryOrderCountsDto Counts, IReadOnlyList<DeliveryOrderRowDto> Items);

public sealed record DeliveryOrderDetailDto(Guid Id, Guid SaleId, string InvoiceNumber, string DeliveryAddress,
    decimal DeliveryFee, decimal CodAmount, string Status, Guid? CourierId, string CourierName,
    DateTimeOffset? DispatchedAt, DateTimeOffset? DeliveredAt);
