using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The till's adapter, and the till has one path: this terminal's own database. It used to fall back to the
/// HTTP client when the database did not answer, which meant a misconfigured connection string produced a
/// till that half worked against a server that is not there. It now says what it could not reach and stops.
/// </summary>
public sealed class SaleGateway(Func<ISaleRepository>? repositoryFactory, SessionContext session,
    Func<ISaleWriteRepository>? writeRepositoryFactory = null, Func<ISaleEditor>? editorFactory = null)
{
    /// <summary>
    /// Why the database was not used, when it was not. Silent fallback hides a misconfigured connection
    /// string behind a screen that half works, so the reason is kept for the status line to show.
    /// </summary>
    public string? UnavailableReason { get; private set; }

    /// <summary>The branch this terminal is signed in to, when it is.</summary>
    public Guid? BranchId => session.BranchId;

    /// <summary>
    /// Whether the database answered the first time this gateway asked. A terminal whose database is down
    /// has to say so on the screen rather than throw on the next keystroke, and asking once keeps that
    /// answer honest without probing the server on every call.
    /// </summary>
    private bool? _databaseAnswered;

    /// <summary>
    /// A repository when the database is reachable and the session knows the branch. There is no second path:
    /// a terminal that cannot reach its database says so on the screen, with the database it tried.
    /// </summary>
    private async Task<ISaleRepository?> OpenAsync(CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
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
            var repository = repositoryFactory();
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

    /// <summary>
    /// What the screen says when this terminal cannot read its own database. It names the database that was
    /// tried and tells the person what to do about it, because "the sale could not be posted" leaves a
    /// pharmacist at a counter with nothing to act on.
    /// </summary>
    public string UnreachableSentence =>
        "This terminal cannot reach its own database"
        + (string.IsNullOrWhiteSpace(UnavailableReason) ? "." : " (" + UnavailableReason + ").")
        + " Check that the database is running on this machine, then try again. Nothing was sent to a server.";

    private ApiResult<T> Unreachable<T>() =>
        ApiResult<T>.Fail(new ApiErrorBody("NO_DATABASE", UnreachableSentence, null), 503);

    public async Task<ApiResult<ShiftDto>> GetCurrentShiftAsync(CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId)
        {
            return Unreachable<ShiftDto>();
        }

        try
        {
            var shift = await repository.GetCurrentShiftAsync(branchId, session.RegisterId, cancellationToken);
            return shift is null
                ? ApiResult<ShiftDto>.Fail(new ApiErrorBody("NO_SHIFT", "No shift is open on this register.", null), 404)
                : ApiResult<ShiftDto>.Ok(Map(shift), 200);
        }
        catch (Exception exception)
        {
            // A read that threw is not the same answer as "no shift is open", and the till must be able to
            // tell them apart: it retries the read rather than opening a second drawer on a guess.
            return ApiResult<ShiftDto>.Fail(new ApiErrorBody("DATABASE_ERROR", exception.GetBaseException().Message, null), 503);
        }
    }

    public async Task<ApiResult<ShiftDto>> OpenShiftAsync(decimal openingAmount, CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            return Unreachable<ShiftDto>();
        }

        try
        {
            var shift = await repository.OpenShiftAsync(branchId, userId, openingAmount, session.RegisterId, cancellationToken);
            return ApiResult<ShiftDto>.Ok(Map(shift), 200);
        }
        catch (Exception exception)
        {
            return ApiResult<ShiftDto>.Fail(new ApiErrorBody("DATABASE_ERROR", exception.GetBaseException().Message, null), 503);
        }
    }

    public async Task<ApiResult<MedicinePage>> GetPageAsync(string? term, int page, int pageSize,
        CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId)
        {
            return Unreachable<MedicinePage>();
        }

        var items = await repository.SearchAsync(term, branchId, Math.Max(pageSize, 1), cancellationToken);
        var mapped = items.Select(Map).ToList();
        return ApiResult<MedicinePage>.Ok(new MedicinePage(mapped, page, pageSize, mapped.Count), 200);
    }

    /// <summary>
    /// Posts the sale, in the terminal's own database. A terminal with no database does not post to a server
    /// instead: the sale would be written somewhere this shop cannot read, the stock here would never move, and
    /// the cashier would have a receipt for a sale the shelf knows nothing about.
    /// </summary>
    public async Task<ApiResult<SaleResultDto>> CreateSaleAsync(Guid shiftId, IReadOnlyList<SaleLineInput> lines,
        IReadOnlyList<SalePaymentInput> payments, Guid? prescriptionId, Guid? customerId,
        CancellationToken cancellationToken, Guid? attemptId = null, decimal? discountPercent = null)
    {
        if (writeRepositoryFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            return ApiResult<SaleResultDto>.Fail(
                new ApiErrorBody("NO_DATABASE",
                    "This terminal has no database of its own, so the sale was not posted. Nothing was written.",
                    null), 503);
        }

        try
        {
            var repository = writeRepositoryFactory();
            var result = await repository.CreateAsync(new SaleWriteRequest(shiftId, branchId, userId,
                lines.Select(line => new SaleWriteLine(line.BatchId, line.Units, line.UnitId)).ToList(),
                payments.Select(payment => new SaleWritePayment(payment.Method, payment.Amount, payment.TenderedAmount))
                    .ToList(),
                SaleId: attemptId, PrescriptionId: prescriptionId, DiscountPercent: discountPercent,
                CustomerId: customerId), cancellationToken);

            if (!result.Success)
            {
                return ApiResult<SaleResultDto>.Fail(
                    new ApiErrorBody(result.ErrorCode ?? "INVALID_REQUEST",
                        result.ErrorMessage ?? "The sale was refused.", null),
                    result.FailureStatusCode);
            }

            var sale = new SaleResultDto(result.SaleId, result.InvoiceNumber, DateTimeOffset.Now, result.TotalAmount,
                "COMPLETED",
                result.Lines.Select(line => new SaleLineResultDto(line.Id, line.ProductId, line.NameAr, line.NameEn,
                    line.Units, line.UnitPrice, line.LineTotal)).ToList());
            return ApiResult<SaleResultDto>.Ok(sale, 201);
        }
        catch (Exception exception)
        {
            // No second attempt over HTTP. On a terminal with a database and no server that turns a write
            // which may already have committed into "connection refused", and on a machine with a server it
            // posts a second sale for a write that landed. The database's failure is the answer.
            UnavailableReason = exception.Message;
            return ApiResult<SaleResultDto>.Fail(
                new ApiErrorBody("SALE_WRITE_FAILED",
                    "The sale could not be written to this terminal's database: " + exception.GetBaseException().Message,
                    null), 500);
        }
    }

    /// <summary>
    /// A posted sale as the till can correct it, read by the number on the customer's copy. Null when the
    /// terminal has no database or no sale on this branch carries that number.
    /// </summary>
    public async Task<ApiResult<SaleEditDetail>> FindForEditAsync(string invoiceNumber,
        CancellationToken cancellationToken)
    {
        if (editorFactory is null || session.BranchId is not { } branchId)
        {
            return ApiResult<SaleEditDetail>.Fail(new ApiErrorBody("NO_DATABASE",
                "This terminal has no database of its own, so the invoice cannot be read back.", null), 503);
        }

        try
        {
            var detail = await editorFactory().FindForEditAsync(branchId, invoiceNumber, cancellationToken);
            return detail is null
                ? ApiResult<SaleEditDetail>.Fail(new ApiErrorBody("NOT_FOUND",
                    "No completed sale on this branch carries the invoice number " + invoiceNumber + ".", null), 404)
                : ApiResult<SaleEditDetail>.Ok(detail, 200);
        }
        catch (Exception exception)
        {
            return ApiResult<SaleEditDetail>.Fail(new ApiErrorBody("DATABASE_ERROR",
                "The invoice could not be read from this terminal's database: "
                + exception.GetBaseException().Message, null), 503);
        }
    }

    /// <summary>
    /// Corrects a posted sale in the terminal's own database: the reversal and the repost happen there, in one
    /// transaction, and a terminal without a database says so rather than posting the correction to a server.
    /// </summary>
    public async Task<ApiResult<SaleResultDto>> UpdateSaleAsync(Guid saleId, int rowVersion,
        IReadOnlyList<SaleLineInput> lines, IReadOnlyList<SalePaymentInput> payments, Guid? customerId,
        CancellationToken cancellationToken, decimal? discountPercent = null)
    {
        if (editorFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            return ApiResult<SaleResultDto>.Fail(new ApiErrorBody("NO_DATABASE",
                "This terminal has no database of its own, so the correction was not written. Nothing changed.",
                null), 503);
        }

        try
        {
            var result = await editorFactory().UpdateAsync(new SaleEditRequest(saleId, branchId, userId,
                lines.Select(line => new SaleWriteLine(line.BatchId, line.Units, line.UnitId)).ToList(),
                payments.Select(payment => new SaleWritePayment(payment.Method, payment.Amount, payment.TenderedAmount))
                    .ToList(),
                rowVersion, discountPercent, customerId), cancellationToken);

            if (!result.Success)
            {
                return ApiResult<SaleResultDto>.Fail(
                    new ApiErrorBody(result.ErrorCode ?? "INVALID_REQUEST",
                        result.ErrorMessage ?? "The correction was refused.", null), result.FailureStatusCode);
            }

            var sale = new SaleResultDto(result.SaleId, result.InvoiceNumber, DateTimeOffset.Now, result.TotalAmount,
                "COMPLETED",
                result.Lines.Select(line => new SaleLineResultDto(line.Id, line.ProductId, line.NameAr, line.NameEn,
                    line.Units, line.UnitPrice, line.LineTotal)).ToList());
            return ApiResult<SaleResultDto>.Ok(sale, 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.Message;
            return ApiResult<SaleResultDto>.Fail(new ApiErrorBody("SALE_EDIT_FAILED",
                "The correction could not be written to this terminal's database: "
                + exception.GetBaseException().Message, null), 500);
        }
    }

    /// <summary>
    /// A branch's sales, read from the terminal's own database. Null when there is no database, which is the one
    /// case the caller takes to the server.
    /// </summary>
    public async Task<IReadOnlyList<SaleSummary>?> SearchSalesAsync(Guid branchId, string? receiptNo, Guid? customerId,
        int limit, CancellationToken cancellationToken)
    {
        if (repositoryFactory is null)
        {
            return null;
        }

        try
        {
            return await repositoryFactory().SearchSalesAsync(branchId, receiptNo, customerId, limit, cancellationToken);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return null;
        }
    }

    /// <summary>Every item a scanned code belongs to. Two products can share a supplier's barcode.</summary>
    public async Task<IReadOnlyList<MedicineDto>> GetByBarcodeMatchesAsync(string code, CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId)
        {
            // No server to ask, and an empty list alone would read as "no such item": the reason is kept for
            // the screen to show, which the till does when it finds nothing.
            return [];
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
            return Unreachable<IReadOnlyList<MedicineUnitDto>>();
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
            return Unreachable<IReadOnlyList<BatchDto>>();
        }

        var batches = await repository.GetBatchesAsync(productId, branchId, cancellationToken);
        IReadOnlyList<BatchDto> mapped = batches
            .Select(batch => new BatchDto(batch.Id, batch.ProductId, batch.BatchNumber, batch.ExpiryDate,
                batch.Status, batch.OnHand, batch.UnitCost, batch.ExpiryPrecision))
            .ToList();
        return ApiResult<IReadOnlyList<BatchDto>>.Ok(mapped, 200);
    }

    /// <summary>
    /// One sale as its receipt, read back from the terminal's own tables. A reprint prints what was written,
    /// including the tenders a split sale was paid with, rather than whatever is on a screen now.
    /// </summary>
    public async Task<ApiResult<SaleReceipt>> GetReceiptAsync(string invoiceNumber,
        CancellationToken cancellationToken)
    {
        if (await OpenAsync(cancellationToken) is not { } repository || session.BranchId is not { } branchId)
        {
            return Unreachable<SaleReceipt>();
        }

        if (repository is not ISaleReceiptReader reader)
        {
            // A terminal whose repository cannot hand back a written sale cannot reprint, and saying that is
            // better than printing an empty sheet.
            return ApiResult<SaleReceipt>.Fail(new ApiErrorBody("NO_RECEIPT_READ",
                "This terminal cannot read a written sale back for a reprint.", null), 501);
        }

        var receipt = await reader.GetReceiptAsync(branchId, invoiceNumber, cancellationToken);
        return receipt is null
            ? ApiResult<SaleReceipt>.Fail(new ApiErrorBody("NOT_FOUND",
                "No sale on this branch carries the invoice number " + invoiceNumber + ".", null), 404)
            : ApiResult<SaleReceipt>.Ok(receipt, 200);
    }

    private static ShiftDto Map(SaleShift shift) =>
        new(shift.Id, shift.RegisterId, shift.OpeningAmount, shift.Status, shift.OpenedAt);

    private static MedicineDto Map(SaleCatalogueItem item) =>
        new(item.ProductId, item.Sku, item.NameAr, item.NameEn, null, null, null, item.UnitsPerPack,
            item.SellingPrice, item.RequiresPrescription, string.Empty, true);
}
