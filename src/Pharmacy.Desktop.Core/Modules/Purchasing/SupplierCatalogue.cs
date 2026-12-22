using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Purchasing;

public sealed record SupplierItemDto(Guid Id, Guid SupplierId, Guid ProductId, string Sku, string NameEn, string NameAr,
    string SupplierCode, decimal LastPrice, DateOnly? LastOrderDate)
{
    public string LastOrderLabel => LastOrderDate?.ToString("yyyy-MM-dd") ?? "—";
}

public sealed record ProductSupplierDto(Guid Id, Guid SupplierId, string SupplierName, string SupplierCode,
    decimal LastPrice, DateOnly? LastOrderDate)
{
    public string LastOrderLabel => LastOrderDate?.ToString("yyyy-MM-dd") ?? "—";
}

public sealed record SupplierItemInput(Guid ProductId, string? SupplierCode, decimal LastPrice, DateOnly? LastOrderDate);

public interface ISupplierCatalogueGateway
{
    Task<ApiResult<IReadOnlyList<SupplierItemDto>>> ListItemsAsync(Guid supplierId, string? query,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ProductSupplierDto>>> ListProductSuppliersAsync(Guid productId,
        CancellationToken cancellationToken);

    Task<ApiResult<Guid>> AddItemAsync(Guid supplierId, SupplierItemInput input, CancellationToken cancellationToken);

    Task<ApiResult<Guid>> UpdateItemAsync(Guid id, SupplierItemInput input, CancellationToken cancellationToken);

    Task<ApiResult<Guid>> RemoveItemAsync(Guid id, CancellationToken cancellationToken);
}
