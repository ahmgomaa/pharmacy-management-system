namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed record ConsumptionDto(Guid ProductId, string Sku, string NameAr, string NameEn, decimal Units30,
    decimal Units90, decimal PerDay30, decimal PerDay90, DateTimeOffset? LastSaleDate, decimal OnHand,
    decimal Sold30 = 0m, decimal Returned30 = 0m);
