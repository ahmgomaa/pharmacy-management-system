using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Modules.Purchasing;

/// <summary>
/// The orders screen's adapter. Its reads come from the database in process, and so are the writes that create
/// a document: raising an order, which commits the pharmacy to buy, and every step of a supplier return -
/// writing it, editing a draft, posting a draft, deleting one - which takes units off the shelf and lowers
/// what the supplier is owed. A terminal with no database refuses each of them rather than posting to a server
/// the shop cannot read. Booking a delivery is still the server's, because it has not been converted yet.
/// </summary>
public sealed class PurchasingDbGateway(Func<PmsDbContext> contextFactory, Guid? branchId,
    IPurchasingGateway fallback, Func<IPurchaseOrderWriteRepository>? writeRepositoryFactory = null,
    Pharmacy.Desktop.Core.Data.SessionContext? session = null,
    Func<ISupplierReturnWriteRepository>? returnWriteRepositoryFactory = null,
    Func<IReceivingWriteRepository>? receivingWriteRepositoryFactory = null)
    : IPurchasingGateway
{
    public string? UnavailableReason { get; private set; }

    public async Task<ApiResult<IReadOnlyList<SupplierDto>>> GetSuppliersAsync(string? query,
        CancellationToken cancellationToken)
    {
        if (await RepositoryAsync(cancellationToken) is not { } repository)
        {
            return await fallback.GetSuppliersAsync(query, cancellationToken);
        }

        var rows = await repository.ListSuppliersAsync(query, cancellationToken);
        IReadOnlyList<SupplierDto> suppliers = rows
            .Select(row => new SupplierDto(row.Id, row.SupplierCode, row.Name, row.Phone, row.TaxRegNo,
                row.Balance, row.Balance))
            .ToList();
        return ApiResult<IReadOnlyList<SupplierDto>>.Ok(suppliers, 200);
    }

    public async Task<ApiResult<IReadOnlyList<PurchaseOrderDto>>> GetOrdersAsync(OrderFilter filter,
        CancellationToken cancellationToken)
    {
        if (await RepositoryAsync(cancellationToken) is not { } repository)
        {
            return await fallback.GetOrdersAsync(filter, cancellationToken);
        }

        var rows = await repository.ListOrdersAsync(branchId!.Value, filter.Status, filter.SupplierId, filter.From,
            filter.To, filter.Page, filter.PageSize, cancellationToken);
        IReadOnlyList<PurchaseOrderDto> orders = rows
            .Select(row => new PurchaseOrderDto(row.Id, row.Number, row.SupplierId, row.SupplierName, row.OrderDate,
                null, row.Status, null, row.Total, row.ReceivedTotal, []))
            .ToList();
        return ApiResult<IReadOnlyList<PurchaseOrderDto>>.Ok(orders, 200);
    }

    public async Task<ApiResult<PurchaseOrderDto>> GetOrderAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await RepositoryAsync(cancellationToken) is not { } repository)
        {
            return await fallback.GetOrderAsync(id, cancellationToken);
        }

        var detail = await repository.GetOrderAsync(branchId!.Value, id, cancellationToken);
        if (detail is null)
        {
            return ApiResult<PurchaseOrderDto>.Fail(
                new ApiErrorBody("NOT_FOUND", "The purchase order does not exist.", null), 404);
        }

        var order = new PurchaseOrderDto(detail.Header.Id, detail.Header.Number, detail.Header.SupplierId,
            detail.Header.SupplierName, detail.Header.OrderDate, null, detail.Header.Status, null,
            detail.Header.Total, detail.Header.ReceivedTotal,
            detail.Lines.Select(line => new PurchaseOrderLineDto(line.LineId, line.ProductId, line.ProductName,
                line.UnitId, line.Quantity, line.UnitCost, line.ReceivedQuantity, line.RemainingQuantity)).ToList());

        return ApiResult<PurchaseOrderDto>.Ok(order, 200);
    }

    public async Task<ApiResult<PurchaseOrderDto>> CreateOrderAsync(PurchaseOrderInput input,
        CancellationToken cancellationToken)
    {
        if (writeRepositoryFactory is null || branchId is not { } branch
            || (session ?? Pharmacy.Desktop.Core.Data.SessionContext.Current).UserId is not { } userId)
        {
            return ApiResult<PurchaseOrderDto>.Fail(
                new ApiErrorBody("NO_DATABASE",
                    "This terminal has no database of its own, so the order was not raised. Nothing was written.",
                    null), 503);
        }

        var repository = writeRepositoryFactory();
        var result = await repository.CreateAsync(new PurchaseOrderWriteRequest(input.SupplierId, input.ExpectedDate,
            input.Notes, input.Lines.Select(line => new PurchaseOrderWriteLine(line.ProductId, line.Quantity,
                line.UnitCost)).ToList(), branch, userId), cancellationToken);

        if (!result.Success || result.Order is not { } created)
        {
            return ApiResult<PurchaseOrderDto>.Fail(
                new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
        }

        // The lines come back as written: nothing has been received against them yet, so what is remaining is
        // what was ordered.
        var order = new PurchaseOrderDto(created.Id, created.Number, created.SupplierId, created.SupplierName,
            created.OrderDate, created.ExpectedDate, created.Status, created.Notes, created.Total, 0m,
            created.Lines.Select(line => new PurchaseOrderLineDto(Guid.Empty, line.ProductId, line.ProductName,
                line.UnitId, line.Quantity, line.UnitCost, 0m, line.Quantity)).ToList());
        return ApiResult<PurchaseOrderDto>.Ok(order, 200);
    }

    /// <summary>
    /// The delivery booked into the terminal's own tables. The rules are the receiving write's, not this
    /// adapter's: it hands the lines to the same repository the receiving screen uses, so an order booked from
    /// here and one booked from there put the same rows on the shelf, in the supplier's ledger and in the books.
    /// </summary>
    public async Task<ApiResult<PurchaseReceiptResultDto>> PostGoodsReceiptAsync(PurchaseReceiptInput input,
        CancellationToken cancellationToken)
    {
        if (receivingWriteRepositoryFactory is null || branchId is not { } branch
            || (session ?? Pharmacy.Desktop.Core.Data.SessionContext.Current).UserId is not { } userId)
        {
            return ApiResult<PurchaseReceiptResultDto>.Fail(
                new ApiErrorBody("NO_DATABASE",
                    "This terminal has no database of its own, so the delivery was not booked. Nothing was written.",
                    null), 503);
        }

        var repository = receivingWriteRepositoryFactory();
        var request = new GoodsReceiptWriteRequest(branch, userId, input.SupplierId,
            input.Lines.Select(line => new GoodsReceiptWriteLine(line.ProductId, line.BatchNumber, line.Expiry,
                line.Quantity, line.UnitCost, line.ExpiryPrecision, line.BonusQuantity, line.LocationCode))
                .ToList(),
            PurchaseOrderNumber: input.PurchaseOrderNumber,
            SupplierInvoiceNumber: input.SupplierInvoiceNumber,
            SupplierInvoiceDate: input.SupplierInvoiceDate);

        try
        {
            var result = await repository.PostAsync(request, cancellationToken);
            if (!result.Success)
            {
                return ApiResult<PurchaseReceiptResultDto>.Fail(
                    new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
            }

            return ApiResult<PurchaseReceiptResultDto>.Ok(
                new PurchaseReceiptResultDto(result.ReceiptId, result.ReceiptNumber, result.Status, result.LineCount),
                200);
        }
        catch (Exception exception)
        {
            // The same rule the receiving screen follows: a receipt whose answer was lost is not a receipt to
            // post again, because the stock, the invoice and the money owed may already be written.
            return ApiResult<PurchaseReceiptResultDto>.Fail(
                new ApiErrorBody("OUTCOME_UNKNOWN",
                    "The goods receipt may have been posted: the write reached the terminal's own database and the "
                    + "answer was lost. Check the receiving history before posting it again. " +
                    exception.GetBaseException().Message, null), 500);
        }
    }

    public async Task<ApiResult<IReadOnlyList<SupplierReturnDto>>> GetReturnsAsync(OrderFilter filter,
        CancellationToken cancellationToken)
    {
        if (await RepositoryAsync(cancellationToken) is not { } repository)
        {
            return await fallback.GetReturnsAsync(filter, cancellationToken);
        }

        var rows = await repository.ListReturnsAsync(branchId!.Value, filter.SupplierId, filter.From, filter.To,
            filter.Page, filter.PageSize, cancellationToken);
        IReadOnlyList<SupplierReturnDto> returns = rows
            .Select(row => new SupplierReturnDto(row.Id, row.Number, row.ReturnType, row.SupplierId, row.SupplierName,
                row.ReturnDate, row.Status, row.TotalCredit, []))
            .ToList();
        return ApiResult<IReadOnlyList<SupplierReturnDto>>.Ok(returns, 200);
    }

    public async Task<ApiResult<SupplierReturnDto>> CreateReturnAsync(SupplierReturnInput input,
        CancellationToken cancellationToken)
    {
        if (returnWriteRepositoryFactory is null || branchId is not { } branch
            || (session ?? Pharmacy.Desktop.Core.Data.SessionContext.Current).UserId is not { } userId)
        {
            return ApiResult<SupplierReturnDto>.Fail(
                new ApiErrorBody("NO_DATABASE",
                    "This terminal has no database of its own, so the return was not written. Nothing was written.",
                    null), 503);
        }

        var repository = returnWriteRepositoryFactory();
        var result = await repository.CreateAsync(new SupplierReturnWriteRequest(input.SupplierId, input.Reason,
            input.ReturnType, input.Draft,
            input.Lines.Select(line => new SupplierReturnWriteLine(line.BatchId, line.Quantity)).ToList(), branch,
            userId), cancellationToken);

        if (!result.Success || result.Return is not { } created)
        {
            return ApiResult<SupplierReturnDto>.Fail(
                new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
        }

        return ApiResult<SupplierReturnDto>.Ok(ToDto(created), 200);
    }

    public Task<ApiResult<SupplierReturnDto>> GetReturnAsync(Guid id, CancellationToken cancellationToken) =>
        fallback.GetReturnAsync(id, cancellationToken);

    public async Task<ApiResult<SupplierReturnDto>> UpdateReturnAsync(Guid id, string reason,
        IReadOnlyList<SupplierReturnLineInput> lines, CancellationToken cancellationToken)
    {
        if (NoReturnWrite("edited") is { } refusal)
        {
            return refusal;
        }

        var result = await returnWriteRepositoryFactory!().UpdateAsync(id, reason,
            lines.Select(line => new SupplierReturnWriteLine(line.BatchId, line.Quantity)).ToList(), branchId!.Value,
            (session ?? Pharmacy.Desktop.Core.Data.SessionContext.Current).UserId!.Value, cancellationToken);

        return result.Success && result.Return is { } updated
            ? ApiResult<SupplierReturnDto>.Ok(ToDto(updated), 200)
            : ApiResult<SupplierReturnDto>.Fail(new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null),
                result.StatusCode);
    }

    public async Task<ApiResult<SupplierReturnDto>> PostReturnDraftAsync(Guid id, CancellationToken cancellationToken)
    {
        if (NoReturnWrite("posted") is { } refusal)
        {
            return refusal;
        }

        var result = await returnWriteRepositoryFactory!().PostAsync(id, branchId!.Value,
            (session ?? Pharmacy.Desktop.Core.Data.SessionContext.Current).UserId!.Value, cancellationToken);

        return result.Success && result.Return is { } posted
            ? ApiResult<SupplierReturnDto>.Ok(ToDto(posted), 200)
            : ApiResult<SupplierReturnDto>.Fail(new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null),
                result.StatusCode);
    }

    public async Task<ApiResult<bool>> DeleteReturnAsync(Guid id, CancellationToken cancellationToken)
    {
        if (returnWriteRepositoryFactory is null || branchId is not { } branch
            || (session ?? Pharmacy.Desktop.Core.Data.SessionContext.Current).UserId is not { } userId)
        {
            return ApiResult<bool>.Fail(
                new ApiErrorBody("NO_DATABASE",
                    "This terminal has no database of its own, so the draft was not deleted. Nothing was changed.",
                    null), 503);
        }

        var result = await returnWriteRepositoryFactory().DeleteAsync(id, branch, userId, cancellationToken);
        return result.Success
            ? ApiResult<bool>.Ok(true, 200)
            : ApiResult<bool>.Fail(new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
    }

    public async Task<ApiResult<IReadOnlyList<ReorderItemDto>>> GetReorderSuggestionsAsync(string? query,
        CancellationToken cancellationToken)
    {
        if (await RepositoryAsync(cancellationToken) is not { } repository)
        {
            return await fallback.GetReorderSuggestionsAsync(query, cancellationToken);
        }

        var rows = await repository.ListReorderSuggestionsAsync(branchId!.Value, query, 100, cancellationToken);
        IReadOnlyList<ReorderItemDto> items = rows
            .Select(row => new ReorderItemDto(row.ProductId, row.Sku, row.NameAr, row.NameEn, row.MinimumStock,
                row.Available, row.Units30, row.Units90, row.PerDay30, row.PerDay90, row.PackSize, row.LastCost,
                row.LastSupplierId, row.LastSupplierName))
            .ToList();
        return ApiResult<IReadOnlyList<ReorderItemDto>>.Ok(items, 200);
    }

    private async Task<IPurchaseOrderReadRepository?> RepositoryAsync(CancellationToken cancellationToken)
    {
        if (branchId is null)
        {
            UnavailableReason = "the session has no branch yet";
            return null;
        }

        try
        {
            var repository = new EfPurchaseOrderReadRepository(contextFactory());
            if (await repository.CanReadAsync(cancellationToken))
            {
                UnavailableReason = null;
                return repository;
            }

            UnavailableReason = "the database did not answer";
            return null;
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.Message;
            return null;
        }
    }

    /// <summary>
    /// The refusal a terminal with no database gives for a return write: it says which write did not happen and
    /// that nothing was written, rather than posting to a server the shop cannot read.
    /// </summary>
    private ApiResult<SupplierReturnDto>? NoReturnWrite(string what)
    {
        if (returnWriteRepositoryFactory is not null && branchId is not null
            && (session ?? Pharmacy.Desktop.Core.Data.SessionContext.Current).UserId is not null)
        {
            return null;
        }

        return ApiResult<SupplierReturnDto>.Fail(
            new ApiErrorBody("NO_DATABASE",
                $"This terminal has no database of its own, so the return was not {what}. Nothing was written.",
                null), 503);
    }

    private static SupplierReturnDto ToDto(SupplierReturnCreated created) =>
        new(created.Id, created.Number, created.ReturnType, created.SupplierId, created.SupplierName,
            created.ReturnDate, created.Status, created.TotalCredit,
            created.Lines.Select(line => new SupplierReturnLineDto(line.Id, line.BatchId, line.BatchNumber,
                line.ProductName, line.Quantity, line.Credit)).ToList());
}
