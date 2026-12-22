using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Purchasing;

/// <summary>
/// Everything the orders screen needs from the server: suppliers with their balances, purchase orders,
/// receiving an order into batches, and supplier returns. A demo gateway stands in when no server is set.
/// </summary>
public interface IPurchasingGateway
{
    Task<ApiResult<IReadOnlyList<SupplierDto>>> GetSuppliersAsync(string? query, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<PurchaseOrderDto>>> GetOrdersAsync(OrderFilter filter, CancellationToken cancellationToken);

    Task<ApiResult<PurchaseOrderDto>> GetOrderAsync(Guid id, CancellationToken cancellationToken);

    Task<ApiResult<PurchaseOrderDto>> CreateOrderAsync(PurchaseOrderInput input, CancellationToken cancellationToken);

    Task<ApiResult<PurchaseReceiptResultDto>> PostGoodsReceiptAsync(PurchaseReceiptInput input,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<SupplierReturnDto>>> GetReturnsAsync(OrderFilter filter, CancellationToken cancellationToken);

    Task<ApiResult<SupplierReturnDto>> CreateReturnAsync(SupplierReturnInput input, CancellationToken cancellationToken);

    Task<ApiResult<SupplierReturnDto>> GetReturnAsync(Guid id, CancellationToken cancellationToken);

    Task<ApiResult<SupplierReturnDto>> UpdateReturnAsync(Guid id, string reason,
        IReadOnlyList<SupplierReturnLineInput> lines, CancellationToken cancellationToken);

    Task<ApiResult<SupplierReturnDto>> PostReturnDraftAsync(Guid id, CancellationToken cancellationToken);

    Task<ApiResult<bool>> DeleteReturnAsync(Guid id, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ReorderItemDto>>> GetReorderSuggestionsAsync(string? query, CancellationToken cancellationToken);
}
