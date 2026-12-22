using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
public sealed class SalesReturnsController(
    PmsDbContext db,
    ICurrentRequestContext requestContext,
    ISalesReturnWriteRepository returnWriter) : ControllerBase
{
    [HttpPost("/sales/{id:guid}/returns")]
    [RequirePermission("sales.refund")]
    public async Task<IActionResult> Create(Guid id, [FromBody] SalesReturnRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        var result = await returnWriter.CreateAsync(new SalesReturnWriteRequest(
            requestContext.BranchId.Value,
            requestContext.UserId.Value,
            id,
            request.Reason ?? string.Empty,
            request.RefundMethod ?? "CASH",
            request.Lines.Select(line => new SalesReturnWriteLine(line.SaleLineId, line.Quantity, line.Restockable))
                .ToList(),
            AllowElectronicTenders: true), cancellationToken);

        if (!result.Success)
        {
            return this.ProblemWithCode(result.StatusCode, result.ErrorCode ?? "INVALID_REQUEST",
                result.ErrorMessage ?? "The return was refused.");
        }

        return Ok(new
        {
            id = result.ReturnId,
            returnNumber = result.ReturnNumber,
            saleId = result.SaleId,
            invoiceNumber = result.InvoiceNumber,
            totalRefund = result.TotalRefund,
            refundMethod = result.RefundMethod,
            status = result.Status,
            lines = result.Lines.Select(x => new
            {
                saleLineId = x.SaleLineId,
                quantity = x.Quantity,
                refund = x.Refund,
                restockable = x.Restockable
            })
        });
    }

    [HttpGet("/sales-returns")]
    [RequirePermission("sales.view")]
    public async Task<IActionResult> List(
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] string? invoiceNumber = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (page - 1) * pageSize;
        var windowFrom = from ?? CairoTime.Today.AddDays(-30);
        var windowTo = to ?? CairoTime.Today;
        var invoice = invoiceNumber?.Trim() ?? string.Empty;

        var items = await db.Database.SqlQuery<SalesReturnRow>($"""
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
              AND (coalesce(r.posted_at, r.created_at) AT TIME ZONE 'Africa/Cairo')::date BETWEEN {windowFrom} AND {windowTo}
              AND ({invoice} = '' OR s.invoice_number = {invoice})
            ORDER BY coalesce(r.posted_at, r.created_at) DESC
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        var total = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM sales_returns r
            JOIN sales s ON s.id = r.original_sale_id
            WHERE r.branch_id = {branchId}
              AND (coalesce(r.posted_at, r.created_at) AT TIME ZONE 'Africa/Cairo')::date BETWEEN {windowFrom} AND {windowTo}
              AND ({invoice} = '' OR s.invoice_number = {invoice})
            """).SingleAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = total, from = windowFrom, to = windowTo });
    }

    [HttpGet("/sales-returns/{id:guid}")]
    [RequirePermission("sales.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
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
            WHERE r.id = {id} AND r.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (header is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No return exists with this identifier.");
        }

        var lines = await db.Database.SqlQuery<SalesReturnItemRow>($"""
            SELECT i.id AS "Id", m.name_en AS "NameEn", m.name_ar AS "NameAr", m.sku AS "Sku",
                   i.quantity AS "Quantity", i.refund_amount AS "RefundAmount", i.restockable AS "Restockable"
            FROM sales_return_items i
            JOIN sale_items si ON si.id = i.sale_item_id
            JOIN medicines m ON m.id = si.medicine_id
            WHERE i.sales_return_id = {id}
            ORDER BY m.name_en
            """).ToListAsync(cancellationToken);

        return Ok(new { header.Id, header.ReturnNumber, header.InvoiceNumber, header.ReturnedAt, header.Reason,
            header.TotalRefund, header.Status, header.RefundMethod, header.ItemCount, header.CreatedByName, lines });
    }
}

public sealed record SalesReturnRow(Guid Id, string ReturnNumber, string InvoiceNumber, DateTimeOffset ReturnedAt,
    string Reason, decimal TotalRefund, string Status, string RefundMethod, int ItemCount, string? CreatedByName);

public sealed record SalesReturnItemRow(Guid Id, string NameEn, string NameAr, string Sku, decimal Quantity,
    decimal RefundAmount, bool Restockable);

public sealed record SalesReturnRequest(string? Reason, IReadOnlyList<SalesReturnLine> Lines, string? RefundMethod = null);

public sealed record SalesReturnLine(Guid SaleLineId, decimal Quantity, bool Restockable = true);
