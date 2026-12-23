using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The return screen's adapter: the database takes the return in process, the server still does while it
/// exists, and a refusal from the database is reported as itself rather than retried over HTTP - a refund
/// posted twice is money out of the drawer twice.
/// </summary>
public sealed class SalesReturnGateway(
    IApiClient apiClient,
    Func<ISalesReturnWriteRepository>? repositoryFactory,
    SessionContext session,
    Func<Pharmacy.Infrastructure.Persistence.PmsDbContext>? contextFactory = null)
{
    public string? UnavailableReason { get; private set; }

    /// <summary>
    /// The returns posted in a window, read from the terminal's own tables. The screen that lists them asked a
    /// server while the return it lists was written in process, so an installed machine could take a return and
    /// not show it.
    /// </summary>
    public async Task<ApiResult<IReadOnlyList<SalesReturnRowDto>>> ListAsync(DateOnly from, DateOnly to,
        string? invoiceNumber, CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            return await apiClient.GetSalesReturnsAsync(from, to, invoiceNumber, cancellationToken);
        }

        try
        {
            await using var db = contextFactory();
            var invoice = invoiceNumber?.Trim() ?? string.Empty;

            var rows = await db.Database.SqlQuery<SalesReturnRow>($"""
                SELECT r.id AS "Id", r.return_number AS "ReturnNumber", s.invoice_number AS "InvoiceNumber",
                       coalesce(r.posted_at, r.created_at) AS "ReturnedAt", r.reason AS "Reason",
                       r.total_refund AS "TotalRefund", r.status AS "Status",
                       coalesce((SELECT string_agg(DISTINCT p.payment_method, ', ')
                                 FROM sales_return_payments p WHERE p.sales_return_id = r.id), 'CASH') AS "RefundMethod",
                       (SELECT count(*)::int FROM sales_return_items i WHERE i.sales_return_id = r.id) AS "ItemCount",
                       u.full_name AS "CreatedByName"
                FROM sales_returns r
                JOIN sales s ON s.id = r.original_sale_id
                JOIN users u ON u.id = r.created_by
                WHERE r.branch_id = {branchId}
                  AND (coalesce(r.posted_at, r.created_at) AT TIME ZONE 'Africa/Cairo')::date BETWEEN {from} AND {to}
                  AND ({invoice} = '' OR s.invoice_number = {invoice})
                ORDER BY coalesce(r.posted_at, r.created_at) DESC
                LIMIT 200
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<IReadOnlyList<SalesReturnRowDto>>.Ok(rows
                .Select(row => new SalesReturnRowDto(row.Id, row.ReturnNumber, row.InvoiceNumber, row.ReturnedAt,
                    row.Reason, row.TotalRefund, row.RefundMethod, row.ItemCount, row.CreatedByName, row.Status))
                .ToList(), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return await apiClient.GetSalesReturnsAsync(from, to, invoiceNumber, cancellationToken);
        }
    }

    /// <summary>One posted return with its lines, from the terminal's own tables.</summary>
    public async Task<ApiResult<SalesReturnDetailDto>> GetAsync(Guid returnId, CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            return await apiClient.GetSalesReturnAsync(returnId, cancellationToken);
        }

        try
        {
            await using var db = contextFactory();

            var header = await db.Database.SqlQuery<SalesReturnRow>($"""
                SELECT r.id AS "Id", r.return_number AS "ReturnNumber", s.invoice_number AS "InvoiceNumber",
                       coalesce(r.posted_at, r.created_at) AS "ReturnedAt", r.reason AS "Reason",
                       r.total_refund AS "TotalRefund", r.status AS "Status",
                       coalesce((SELECT string_agg(DISTINCT p.payment_method, ', ')
                                 FROM sales_return_payments p WHERE p.sales_return_id = r.id), 'CASH') AS "RefundMethod",
                       (SELECT count(*)::int FROM sales_return_items i WHERE i.sales_return_id = r.id) AS "ItemCount",
                       u.full_name AS "CreatedByName"
                FROM sales_returns r
                JOIN sales s ON s.id = r.original_sale_id
                JOIN users u ON u.id = r.created_by
                WHERE r.id = {returnId} AND r.branch_id = {branchId}
                """).FirstOrDefaultAsync(cancellationToken);

            if (header is null)
            {
                return ApiResult<SalesReturnDetailDto>.Fail(
                    new ApiErrorBody("NOT_FOUND", "No return exists with this identifier for this branch.", null), 404);
            }

            var lines = await db.Database.SqlQuery<SalesReturnItemRow>($"""
                SELECT i.id AS "Id", m.name_en AS "NameEn", m.name_ar AS "NameAr", m.sku AS "Sku",
                       i.quantity AS "Quantity", i.refund_amount AS "RefundAmount", i.restockable AS "Restockable"
                FROM sales_return_items i
                JOIN sale_items si ON si.id = i.sale_item_id
                JOIN medicines m ON m.id = si.medicine_id
                WHERE i.sales_return_id = {returnId}
                ORDER BY m.name_en
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<SalesReturnDetailDto>.Ok(new SalesReturnDetailDto(header.Id, header.ReturnNumber,
                header.InvoiceNumber, header.ReturnedAt, header.Reason, header.TotalRefund, header.RefundMethod,
                header.Status, header.CreatedByName,
                lines.Select(line => new SalesReturnItemDto(line.Id, line.NameEn, line.NameAr, line.Sku,
                    line.Quantity, line.RefundAmount, line.Restockable)).ToList()), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = exception.GetBaseException().Message;
            return await apiClient.GetSalesReturnAsync(returnId, cancellationToken);
        }
    }

    /// <summary>
    /// The sale behind a receipt number, read from the terminal's own database. The screen used to ask the
    /// server for this, so on an installed machine the pharmacist typed a receipt number and got nothing back
    /// in front of the customer - the return screen could not even find the sale it was returning.
    /// </summary>
    public async Task<ApiResult<SaleDetailDto>> FindSaleAsync(string receipt, CancellationToken cancellationToken)
    {
        if (contextFactory is null || session.BranchId is not { } branchId)
        {
            return await FindSaleOverHttpAsync(receipt, cancellationToken);
        }

        try
        {
            await using var db = contextFactory();
            var sale = await db.Database.SqlQuery<SaleRow>($"""
                SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber", s.sale_date AS "SaleDate",
                       s.total_amount AS "TotalAmount", s.payment_status AS "PaymentStatus", s.status AS "Status"
                FROM sales s
                WHERE s.branch_id = {branchId} AND s.invoice_number = {receipt.Trim()}
                ORDER BY s.sale_date DESC
                LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken);

            if (sale is null)
            {
                return ApiResult<SaleDetailDto>.Fail(
                    new ApiErrorBody("NOT_FOUND", "No sale matches that receipt number at this branch.", null), 404);
            }

            var lines = await db.Database.SqlQuery<SaleDetailLineDto>($"""
                SELECT si.id AS "Id", si.medicine_id AS "ProductId", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                       si.quantity AS "Units", si.unit_price AS "UnitPrice", si.tax_amount AS "TaxAmount",
                       si.line_total AS "LineTotal"
                FROM sale_items si
                JOIN medicines m ON m.id = si.medicine_id
                WHERE si.sale_id = {sale.Id}
                ORDER BY m.name_en
                """).ToListAsync(cancellationToken);

            var tenders = await db.Database.SqlQuery<string>($"""
                SELECT payment_method AS "Value" FROM sale_payments
                WHERE sale_id = {sale.Id}
                ORDER BY amount DESC
                """).ToListAsync(cancellationToken);

            UnavailableReason = null;
            return ApiResult<SaleDetailDto>.Ok(new SaleDetailDto(sale.Id, sale.InvoiceNumber, sale.SaleDate,
                sale.TotalAmount, sale.PaymentStatus, sale.Status, lines, tenders), 200);
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.Message;
            return await FindSaleOverHttpAsync(receipt, cancellationToken);
        }
    }

    private async Task<ApiResult<SaleDetailDto>> FindSaleOverHttpAsync(string receipt, CancellationToken cancellationToken)
    {
        var found = await apiClient.FindSalesAsync(receipt, cancellationToken);
        if (!found.IsSuccess || found.Value is null || found.Value.Count == 0)
        {
            return ApiResult<SaleDetailDto>.Fail(
                found.Error ?? new ApiErrorBody("NOT_FOUND", "No sale matches that receipt number.", null), 404);
        }

        return await apiClient.GetSaleAsync(found.Value[0].Id, cancellationToken);
    }

    private sealed record SaleRow(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal TotalAmount,
        string PaymentStatus, string Status);

    /// <summary>Whether the database answered the first time this gateway asked.</summary>
    private bool? _databaseAnswered;

    public async Task<ApiResult<ReturnResultDto>> CreateAsync(Guid saleId, string reason, string refundMethod,
        IReadOnlyList<ReturnLineInput> lines, CancellationToken cancellationToken, DateOnly? returnDate = null)
    {
        if (repositoryFactory is null || session.BranchId is not { } branchId || session.UserId is not { } userId)
        {
            return await apiClient.CreateSalesReturnAsync(saleId, reason, refundMethod, lines, cancellationToken);
        }

        try
        {
            var repository = repositoryFactory();
            _databaseAnswered ??= await repository.CanReadAsync(cancellationToken);
            if (_databaseAnswered is false)
            {
                UnavailableReason = "the database did not answer";
                return await apiClient.CreateSalesReturnAsync(saleId, reason, refundMethod, lines, cancellationToken);
            }

            var result = await repository.CreateAsync(new SalesReturnWriteRequest(branchId, userId, saleId, reason,
                refundMethod,
                lines.Select(line => new SalesReturnWriteLine(line.SaleLineId, line.Quantity, line.Restockable))
                    .ToList(), returnDate, AllowElectronicTenders: true), cancellationToken);

            if (!result.Success)
            {
                return ApiResult<ReturnResultDto>.Fail(
                    new ApiErrorBody(result.ErrorCode, result.ErrorMessage, null), result.StatusCode);
            }

            UnavailableReason = null;
            return ApiResult<ReturnResultDto>.Ok(
                new ReturnResultDto(result.ReturnId, result.Status, result.TotalRefund,
                    result.Lines.Select(line => new ReturnLineResultDto(line.SaleLineId, line.Quantity, line.Refund,
                        line.Restockable)).ToList(), result.RefundMethod), 200);
        }
        catch (Exception exception)
        {
            _databaseAnswered = false;
            // The database was reachable and the write failed on it: that is a refusal, not a reason to try
            // the server and post the refund a second time.
            UnavailableReason = exception.Message;
            return ApiResult<ReturnResultDto>.Fail(
                new ApiErrorBody("RETURN_FAILED", exception.Message, null), 500);
        }
    }

    private sealed record SalesReturnRow(Guid Id, string ReturnNumber, string InvoiceNumber, DateTimeOffset ReturnedAt,
        string Reason, decimal TotalRefund, string Status, string RefundMethod, int ItemCount, string? CreatedByName);

    private sealed record SalesReturnItemRow(Guid Id, string NameEn, string NameAr, string Sku, decimal Quantity,
        decimal RefundAmount, bool Restockable);
}
