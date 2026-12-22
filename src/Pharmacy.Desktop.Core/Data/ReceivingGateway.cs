using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The receiving screen's adapter, the same shape as the till's: read from the database when it answers,
/// keep the server path while it does not, and never fall back without saying why.
/// </summary>
public sealed class ReceivingGateway(
    IApiClient apiClient,
    Func<ISaleRepository>? saleRepositoryFactory,
    Func<IReceivingRepository>? receivingRepositoryFactory,
    SessionContext session)
{
    public string? UnavailableReason { get; private set; }

    public async Task<ApiResult<IReadOnlyList<SupplierDto>>> GetSuppliersAsync(string? term,
        CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is null)
        {
            return await apiClient.GetSuppliersAsync(term, cancellationToken);
        }

        var suppliers = await repository.ListSuppliersAsync(term, cancellationToken);
        IReadOnlyList<SupplierDto> mapped = suppliers
            .Select(supplier => new SupplierDto(supplier.Id, supplier.SupplierCode, supplier.Name, supplier.Phone,
                supplier.TaxRegNo, supplier.Balance))
            .ToList();
        return ApiResult<IReadOnlyList<SupplierDto>>.Ok(mapped, 200);
    }

    public async Task<ApiResult<MedicinePage>> GetPageAsync(string? term, int page, int pageSize,
        CancellationToken cancellationToken)
    {
        if (saleRepositoryFactory is null || session.BranchId is not { } branchId)
        {
            return await apiClient.GetPageAsync(term, page, pageSize, cancellationToken);
        }

        try
        {
            var saleRepository = saleRepositoryFactory();
            if (!await saleRepository.CanReadAsync(cancellationToken))
            {
                UnavailableReason = saleRepository.Target;
                return await apiClient.GetPageAsync(term, page, pageSize, cancellationToken);
            }

            var items = await saleRepository.SearchAsync(term, branchId, Math.Max(pageSize, 1), cancellationToken);
            var mapped = items.Select(item => new MedicineDto(item.ProductId, item.Sku, item.NameAr, item.NameEn,
                null, null, null, null, item.SellingPrice, item.RequiresPrescription, string.Empty, true)).ToList();
            return ApiResult<MedicinePage>.Ok(new MedicinePage(mapped, page, pageSize, mapped.Count), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.Message;
            return await apiClient.GetPageAsync(term, page, pageSize, cancellationToken);
        }
    }

    private async Task<IReceivingRepository?> OpenAsync(CancellationToken cancellationToken)
    {
        if (receivingRepositoryFactory is null)
        {
            return null;
        }

        if (session.BranchId is null)
        {
            UnavailableReason = "the session has no branch yet";
            return null;
        }

        try
        {
            var repository = receivingRepositoryFactory();
            if (await repository.CanReadAsync(cancellationToken))
            {
                UnavailableReason = null;
                return repository;
            }

            UnavailableReason = repository.Target;
            return null;
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.Message;
            return null;
        }
    }
}
