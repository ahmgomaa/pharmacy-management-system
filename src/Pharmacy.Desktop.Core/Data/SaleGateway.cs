using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The till's adapter. It calls the database in process when a repository is available and falls back to
/// the HTTP client for the screens that have not moved yet, so a screen keeps working while the API is
/// taken away underneath it.
/// </summary>
public sealed class SaleGateway(IApiClient apiClient, Func<ISaleRepository>? repositoryFactory, SessionContext session)
{
    /// <summary>
    /// A repository when the database is reachable and the session knows the branch. A terminal with no
    /// database falls back to the server rather than failing the screen, and a database that answers is
    /// the path the till takes.
    /// </summary>
    private async Task<ISaleRepository?> OpenAsync(CancellationToken cancellationToken)
    {
        if (repositoryFactory is null || session.BranchId is null)
        {
            return null;
        }

        try
        {
            var repository = repositoryFactory();
            return await repository.CanReadAsync(cancellationToken) ? repository : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<ApiResult<ShiftDto>> GetCurrentShiftAsync(CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId)
        {
            return await apiClient.GetCurrentShiftAsync(cancellationToken);
        }

        var shift = await repository.GetCurrentShiftAsync(branchId, session.RegisterId, cancellationToken);
        return shift is null
            ? ApiResult<ShiftDto>.Fail(new ApiErrorBody("NO_SHIFT", "No shift is open on this register.", null), 404)
            : ApiResult<ShiftDto>.Ok(Map(shift), 200);
    }

    public async Task<ApiResult<ShiftDto>> OpenShiftAsync(decimal openingAmount, CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            return await apiClient.OpenShiftAsync(openingAmount, cancellationToken);
        }

        var shift = await repository.OpenShiftAsync(branchId, userId, openingAmount, session.RegisterId, cancellationToken);
        return ApiResult<ShiftDto>.Ok(Map(shift), 200);
    }

    public async Task<ApiResult<MedicinePage>> GetPageAsync(string? term, int page, int pageSize,
        CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId)
        {
            return await apiClient.GetPageAsync(term, page, pageSize, cancellationToken);
        }

        var items = await repository.SearchAsync(term, branchId, Math.Max(pageSize, 1), cancellationToken);
        var mapped = items.Select(Map).ToList();
        return ApiResult<MedicinePage>.Ok(new MedicinePage(mapped, page, pageSize, mapped.Count), 200);
    }

    public async Task<ApiResult<MedicineDto>> GetByBarcodeAsync(string code, CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId)
        {
            return await apiClient.GetByBarcodeAsync(code, cancellationToken);
        }

        var item = await repository.GetByBarcodeAsync(code, branchId, cancellationToken);
        return item is null
            ? ApiResult<MedicineDto>.Fail(new ApiErrorBody("NOT_FOUND", "No item carries this barcode.", null), 404)
            : ApiResult<MedicineDto>.Ok(Map(item), 200);
    }

    public async Task<ApiResult<IReadOnlyList<BatchDto>>> GetBatchesAsync(Guid productId,
        CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId)
        {
            return await apiClient.GetBatchesAsync(productId, cancellationToken);
        }

        var batches = await repository.GetBatchesAsync(productId, branchId, cancellationToken);
        IReadOnlyList<BatchDto> mapped = batches
            .Select(batch => new BatchDto(batch.Id, batch.ProductId, batch.BatchNumber, batch.ExpiryDate,
                batch.Status, batch.OnHand, batch.UnitCost))
            .ToList();
        return ApiResult<IReadOnlyList<BatchDto>>.Ok(mapped, 200);
    }

    private static ShiftDto Map(SaleShift shift) =>
        new(shift.Id, shift.RegisterId, shift.OpeningAmount, shift.Status, shift.OpenedAt);

    private static MedicineDto Map(SaleCatalogueItem item) =>
        new(item.ProductId, item.Sku, item.NameAr, item.NameEn, null, null, null, null, item.SellingPrice,
            item.RequiresPrescription, string.Empty, true);
}
