using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The till's adapter. It calls the database in process when a repository is available and falls back to
/// the HTTP client for the screens that have not moved yet, so a screen keeps working while the API is
/// taken away underneath it.
/// </summary>
public sealed class SaleGateway(IApiClient apiClient, Func<ISaleRepository>? repositoryFactory, SessionContext session,
    Func<ISaleWriteRepository>? writeRepositoryFactory = null)
{
    /// <summary>
    /// Why the database was not used, when it was not. Silent fallback hides a misconfigured connection
    /// string behind a screen that half works, so the reason is kept for the status line to show.
    /// </summary>
    public string? UnavailableReason { get; private set; }

    /// <summary>
    /// A repository when the database is reachable and the session knows the branch. A terminal with no
    /// database falls back to the server rather than failing the screen, and a database that answers is
    /// the path the till takes. The fallback is temporary: it goes when sale and receiving are both
    /// converted, and then the program says plainly that it cannot reach the database.
    /// </summary>
    private async Task<ISaleRepository?> OpenAsync(CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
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
            var repository = repositoryFactory();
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

    /// <summary>
    /// Posts the sale. In process when the database answers, on the server when it does not, so a terminal
    /// without one keeps working while the conversion is finished.
    /// </summary>
    public async Task<ApiResult<SaleResultDto>> CreateSaleAsync(Guid shiftId, IReadOnlyList<SaleLineInput> lines,
        IReadOnlyList<SalePaymentInput> payments, Guid? prescriptionId, Guid? customerId,
        CancellationToken cancellationToken)
    {
        if (writeRepositoryFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            return await apiClient.CreateSaleAsync(shiftId, lines, payments, prescriptionId, customerId, cancellationToken);
        }

        try
        {
            var repository = writeRepositoryFactory();
            var result = await repository.CreateAsync(new SaleWriteRequest(shiftId, branchId, userId,
                lines.Select(line => new SaleWriteLine(line.BatchId, line.Units, line.UnitId)).ToList(),
                payments.Select(payment => new SaleWritePayment(payment.Method, payment.Amount)).ToList(),
                PrescriptionId: prescriptionId, CustomerId: customerId), cancellationToken);

            if (!result.Success)
            {
                return ApiResult<SaleResultDto>.Fail(
                    new ApiErrorBody(result.ErrorCode ?? "INVALID_REQUEST", result.ErrorMessage ?? "The sale was refused.", null),
                    409);
            }

            var sale = new SaleResultDto(result.SaleId, result.InvoiceNumber, DateTimeOffset.Now, result.TotalAmount,
                "COMPLETED",
                result.Lines.Select(line => new SaleLineResultDto(line.Id, line.ProductId, line.NameAr, line.NameEn,
                    line.Units, line.UnitPrice, line.LineTotal)).ToList());
            return ApiResult<SaleResultDto>.Ok(sale, 201);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.Message;
            return await apiClient.CreateSaleAsync(shiftId, lines, payments, prescriptionId, customerId, cancellationToken);
        }
    }

    /// <summary>Every item a scanned code belongs to. Two products can share a supplier's barcode.</summary>
    public async Task<IReadOnlyList<MedicineDto>> GetByBarcodeMatchesAsync(string code, CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId)
        {
            var single = await apiClient.GetByBarcodeAsync(code, cancellationToken);
            return single.IsSuccess && single.Value is not null ? [single.Value] : [];
        }

        var matches = await repository.GetByBarcodeMatchesAsync(code, branchId, cancellationToken);
        return matches.Select(Map).ToList();
    }

    /// <summary>The units an item sells in. Without them the till sends a unit the database has never heard of.</summary>
    public async Task<ApiResult<IReadOnlyList<MedicineUnitDto>>> GetUnitsAsync(Guid productId,
        CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository)
        {
            return await apiClient.GetUnitsAsync(productId, cancellationToken);
        }

        var units = await repository.GetUnitsAsync(productId, cancellationToken);
        IReadOnlyList<MedicineUnitDto> mapped = units
            .Select(unit => new MedicineUnitDto(unit.Id, unit.NameEn, unit.NameAr, unit.Conversion, unit.IsBaseUnit))
            .ToList();
        return ApiResult<IReadOnlyList<MedicineUnitDto>>.Ok(mapped, 200);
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
        new(item.ProductId, item.Sku, item.NameAr, item.NameEn, null, null, null, item.UnitsPerPack,
            item.SellingPrice, item.RequiresPrescription, string.Empty, true);
}
