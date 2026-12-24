using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The receiving screen's adapter, the same shape as the till's: it reads and writes this terminal's own
/// database, and when it cannot, it says which database it tried and what to do about it. It used to keep a
/// server path for the case where the database did not answer, which made a misconfigured terminal book stock
/// against a server that is not there.
/// </summary>
public sealed class ReceivingGateway(
    Func<ISaleRepository>? saleRepositoryFactory,
    Func<IReceivingRepository>? receivingRepositoryFactory,
    SessionContext session,
    Func<IReceivingWriteRepository>? writeRepositoryFactory = null)
{
    public string? UnavailableReason { get; private set; }

    /// <summary>
    /// Whether the database answered the first time this gateway asked. A terminal whose database is down
    /// has to say so on the screen rather than throw on the next keystroke, and asking once keeps that
    /// answer honest without probing the server on every call.
    /// </summary>
    private bool? _databaseAnswered;

    /// <summary>
    /// What the screen says when this terminal cannot read its own database. It names the database that was
    /// tried and tells the person what to do, because a delivery that cannot be booked needs an answer the
    /// storekeeper can act on, not an exception.
    /// </summary>
    public string UnreachableSentence =>
        "This terminal cannot reach its own database"
        + (string.IsNullOrWhiteSpace(UnavailableReason) ? "." : " (" + UnavailableReason + ").")
        + " Check that the database is running on this machine, then try again. Nothing was sent to a server.";

    private ApiResult<T> Unreachable<T>() =>
        ApiResult<T>.Fail(new ApiErrorBody("NO_DATABASE", UnreachableSentence, null), 503);

    public async Task<ApiResult<IReadOnlyList<SupplierDto>>> GetSuppliersAsync(string? term,
        CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is null)
        {
            return Unreachable<IReadOnlyList<SupplierDto>>();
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
            return Unreachable<MedicinePage>();
        }

        try
        {
            var saleRepository = saleRepositoryFactory();
            if (!await saleRepository.CanReadAsync(cancellationToken))
            {
                UnavailableReason = saleRepository.Target;
                return Unreachable<MedicinePage>();
            }

            var items = await saleRepository.SearchAsync(term, branchId, Math.Max(pageSize, 1), cancellationToken);
            var mapped = items.Select(item => new MedicineDto(item.ProductId, item.Sku, item.NameAr, item.NameEn,
                null, null, null, null, item.SellingPrice, item.RequiresPrescription, string.Empty, true,
                item.DefaultLocationCode)).ToList();
            return ApiResult<MedicinePage>.Ok(new MedicinePage(mapped, page, pageSize, mapped.Count), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return Unreachable<MedicinePage>();
        }
    }

    /// <summary>
    /// The items carrying this barcode or short code, from the terminal's own catalogue. A code can sit on more
    /// than one product, so this returns every match and the screen decides; it never picks one silently.
    /// </summary>
    public async Task<ApiResult<IReadOnlyList<MedicineDto>>> GetByBarcodeAsync(string code,
        CancellationToken cancellationToken)
    {
        if (saleRepositoryFactory is null || session.BranchId is not { } branchId)
        {
            return Unreachable<IReadOnlyList<MedicineDto>>();
        }

        try
        {
            var saleRepository = saleRepositoryFactory();
            var items = await saleRepository.GetByBarcodeMatchesAsync(code, branchId, cancellationToken);
            IReadOnlyList<MedicineDto> mapped = items
                .Select(item => new MedicineDto(item.ProductId, item.Sku, item.NameAr, item.NameEn, null, null, null,
                    null, item.SellingPrice, item.RequiresPrescription, string.Empty, true, item.DefaultLocationCode))
                .ToList();
            return ApiResult<IReadOnlyList<MedicineDto>>.Ok(mapped, 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return ApiResult<IReadOnlyList<MedicineDto>>.Fail(
                new ApiErrorBody("DATABASE_ERROR", UnavailableReason, null), 503);
        }
    }

    /// <summary>
    /// Books a delivery in. The database takes it in process when it answers; while a screen has not moved
    /// yet the server still does, and a database that fails mid-write reports its own refusal rather than
    /// quietly retrying over HTTP, so a duplicate receipt cannot be created behind the operator's back.
    /// </summary>
    /// <summary>The units an item can be received in, from the same catalogue the till sells from.</summary>
    public async Task<ApiResult<IReadOnlyList<SaleUnit>>> GetUnitsAsync(Guid productId, CancellationToken cancellationToken)
    {
        if (saleRepositoryFactory is null)
        {
            return Unreachable<IReadOnlyList<SaleUnit>>();
        }

        try
        {
            var repository = saleRepositoryFactory();
            var units = await repository.GetUnitsAsync(productId, cancellationToken);
            return ApiResult<IReadOnlyList<SaleUnit>>.Ok(units, 200);
        }
        catch (Exception exception)
        {
            return ApiResult<IReadOnlyList<SaleUnit>>.Fail(
                new ApiErrorBody("DATABASE_ERROR", exception.GetBaseException().Message, null), 503);
        }
    }

    public async Task<ApiResult<GoodsReceiptResultDto>> PostAsync(Guid? supplierId,
        IReadOnlyList<GoodsReceiptLineInput> lines, string? invoiceNumber, CancellationToken cancellationToken,
        ReceivingInvoiceDetails? details = null)
    {
        if (writeRepositoryFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            // No second path for a write: a delivery that cannot reach its database is not booked anywhere.
            UnavailableReason ??= writeRepositoryFactory is null
                ? "no database connection is configured on this terminal"
                : "no branch or user is signed in on this terminal";
            return Unreachable<GoodsReceiptResultDto>();
        }

        try
        {
            var repository = writeRepositoryFactory();
            var request = new GoodsReceiptWriteRequest(branchId, userId, supplierId,
                lines.Select(line => new GoodsReceiptWriteLine(line.ProductId, line.BatchNumber, line.ExpiryDate,
                    line.Quantity, line.UnitCost, "MONTH", line.BonusQuantity, line.LocationCode,
                    line.DiscountAmount, line.TaxPercent)).ToList(),
                SupplierInvoiceNumber: invoiceNumber,
                DueDate: details?.DueDate,
                CashPaid: details?.CashPaid ?? 0m,
                CompanyDiscount: details?.CompanyDiscount ?? 0m,
                RealPurchasePrice: details?.RealPurchasePrice,
                Notes: details?.Notes);

            var result = await repository.PostAsync(request, cancellationToken);
            if (!result.Success)
            {
                return ApiResult<GoodsReceiptResultDto>.Fail(
                    new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
            }

            UnavailableReason = null;
            return ApiResult<GoodsReceiptResultDto>.Ok(
                new GoodsReceiptResultDto(result.ReceiptId, result.ReceiptNumber, result.Status, result.LineCount), 200);
        }
        catch (Exception exception)
        {
            // The in-process receipt runs inside the try, so anything thrown after it commits used to be
            // retried against the server: stock added twice, the supplier's invoice twice, money owed twice.
            // A write whose outcome is unknown is not a write to repeat - it is a question for the person
            // holding the delivery note.
            UnavailableReason = exception.GetBaseException().Message;
            return ApiResult<GoodsReceiptResultDto>.Fail(
                new ApiErrorBody("OUTCOME_UNKNOWN",
                    "The goods receipt may have been posted: the write reached the terminal's own database and "
                    + "the answer was lost. Check the receiving history before posting it again.", null), 500);
        }
    }

    private async Task<IReceivingRepository?> OpenAsync(CancellationToken cancellationToken)
    {
        if (receivingRepositoryFactory is null)
        {
            UnavailableReason = "no database connection is configured on this terminal";
            return null;
        }

        if (session.BranchId is null)
        {
            UnavailableReason = "the session has no branch yet";
            return null;
        }

        if (_databaseAnswered is false)
        {
            return null;
        }

        try
        {
            var repository = receivingRepositoryFactory();
            _databaseAnswered ??= await repository.CanReadAsync(cancellationToken);
            if (_databaseAnswered is true)
            {
                UnavailableReason = null;
                return repository;
            }

            UnavailableReason = repository.Target;
            return null;
        }
        catch (Exception exception)
        {
            _databaseAnswered = false;
            UnavailableReason = exception.Message;
            return null;
        }
    }
}
