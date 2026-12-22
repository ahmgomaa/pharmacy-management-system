using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

[ApiController]
[Authorize]
public sealed class SalesReturnsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpPost("/sales/{id:guid}/returns")]
    [RequirePermission("sales.refund")]
    public async Task<IActionResult> Create(Guid id, [FromBody] SalesReturnRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        if (request.Lines.Count == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A return needs at least one line.");
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A return needs a reason.");
        }

        // The refund goes back the way the till pays out: cash, InstaPay, wallet, or back onto the
        // customer's account for a credit sale. A card or Visa refund is refused rather than stored.
        var refundMethod = (request.RefundMethod ?? "CASH").Trim().ToUpperInvariant();
        if (refundMethod is not ("CASH" or "INSTAPAY" or "WALLET" or "CREDIT"))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_TENDER",
                $"{request.RefundMethod} is not a refund method this till accepts. Use cash, InstaPay, wallet or credit.");
        }

        var branchId = requestContext.BranchId.Value;
        var sale = await db.Database.SqlQuery<SaleHeader>($"""
            SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber", s.cash_session_id AS "ShiftId", s.total_amount AS "Total"
            FROM sales s
            WHERE s.id = {id} AND s.branch_id = {branchId} AND s.status = 'COMPLETED'
            """).FirstOrDefaultAsync(cancellationToken);

        if (sale is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No completed sale exists with this identifier.");
        }

        var prepared = new List<PreparedReturn>();
        foreach (var line in request.Lines)
        {
            if (line.Quantity <= 0)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Every return line needs a positive quantity.");
            }

            var item = await db.Database.SqlQuery<SaleItemState>($"""
                SELECT si.id AS "Id", si.quantity AS "Quantity", si.line_total AS "LineTotal",
                       si.tax_amount AS "TaxAmount", si.returned_quantity AS "ReturnedQuantity",
                       sb.batch_id AS "BatchId"
                FROM sale_items si
                LEFT JOIN sale_item_batches sb ON sb.sale_item_id = si.id
                WHERE si.id = {line.SaleLineId} AND si.sale_id = {id}
                """).FirstOrDefaultAsync(cancellationToken);

            if (item is null)
            {
                return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "A return line points at an item that is not on this sale.");
            }

            var remaining = item.Quantity - item.ReturnedQuantity;
            if (line.Quantity > remaining)
            {
                return this.ProblemWithCode(StatusCodes.Status409Conflict, "RETURN_EXCEEDS_SOLD",
                    $"Only {remaining:0.###} units of this line can still be returned.");
            }

            var refund = Math.Round(item.LineTotal / item.Quantity * line.Quantity, 2, MidpointRounding.AwayFromZero);
            var tax = Math.Round(item.TaxAmount / item.Quantity * line.Quantity, 2, MidpointRounding.AwayFromZero);
            prepared.Add(new PreparedReturn(item.Id, item.BatchId, line.Quantity, refund, tax, line.Restockable));
        }

        var totalRefund = prepared.Sum(x => x.Refund);
        var returnId = Guid.NewGuid();
        var returnNumber = $"RET-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sales_returns (id, return_number, original_sale_id, branch_id, cash_session_id, reason,
                                       total_refund, status, created_by, posted_at)
            VALUES ({returnId}, {returnNumber}, {id}, {branchId}, {sale.ShiftId}, {request.Reason}, {totalRefund},
                    'POSTED', {requestContext.UserId.Value}, NOW())
            """, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sales_return_payments (sales_return_id, payment_method, amount)
            VALUES ({returnId}, {refundMethod}, {totalRefund})
            """, cancellationToken);

        foreach (var line in prepared)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sales_return_items (sales_return_id, sale_item_id, batch_id, quantity, refund_amount,
                                                tax_reversed, discount_reversed, restockable)
                VALUES ({returnId}, {line.SaleItemId}, {line.BatchId}, {line.Quantity}, {line.Refund}, {line.Tax}, 0, {line.Restockable})
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE sale_items SET returned_quantity = returned_quantity + {line.Quantity} WHERE id = {line.SaleItemId}
                """, cancellationToken);

            if (!line.Restockable)
            {
                continue;
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances SET on_hand = on_hand + {line.Quantity}, row_version = row_version + 1
                WHERE batch_id = {line.BatchId} AND branch_id = {branchId}
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {line.BatchId}, 'SALES_RETURN_RESTOCK', {line.Quantity}, 'SALES_RETURN',
                        {returnId}, {request.Reason}, {requestContext.UserId.Value})
                """, cancellationToken);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cash_movements (branch_id, cash_container_id, cash_session_id, movement_type, amount,
                                        reference_type, reference_id, description, created_by)
            SELECT s.branch_id, s.cash_container_id, s.id, 'CASH_REFUND', {-totalRefund}, 'SALES_RETURN',
                   {returnId}, {request.Reason}, {requestContext.UserId.Value}
            FROM cash_sessions s
            WHERE s.id = {sale.ShiftId}
            """, cancellationToken);

        // A credit sale gave the customer a receivable; the return has to take it back down.
        var creditPaid = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount), 0)::numeric AS "Value"
            FROM sale_payments WHERE sale_id = {id} AND payment_method = 'CREDIT'
            """).SingleAsync(cancellationToken);

        if (creditPaid > 0m)
        {
            var customerId = await db.Database.SqlQuery<Guid>($"""
                SELECT customer_id AS "Value" FROM sales WHERE id = {id} AND customer_id IS NOT NULL
                """).FirstOrDefaultAsync(cancellationToken);

            if (customerId != Guid.Empty)
            {
                await db.Database.SqlQuery<Guid>($"""
                    SELECT c.id AS "Value" FROM customers c WHERE c.id = {customerId} FOR UPDATE
                    """).SingleAsync(cancellationToken);

                var balanceNow = await db.Database.SqlQuery<decimal>($"""
                    SELECT coalesce(sum(debit - credit), 0)::numeric AS "Value"
                    FROM customer_ledger WHERE customer_id = {customerId}
                    """).SingleAsync(cancellationToken);

                var creditBack = Math.Min(totalRefund, creditPaid);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO customer_ledger (customer_id, branch_id, document_type, document_id, debit, credit, balance_after)
                    VALUES ({customerId}, {branchId}, 'SALE_RETURN', {returnId}, 0, {creditBack}, {balanceNow - creditBack})
                    """, cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);

        return Ok(new
        {
            id = returnId,
            returnNumber,
            saleId = id,
            invoiceNumber = sale.InvoiceNumber,
            totalRefund,
            refundMethod,
            status = "POSTED",
            lines = prepared.Select(x => new { saleLineId = x.SaleItemId, quantity = x.Quantity, refund = x.Refund, restockable = x.Restockable })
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
        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var windowFrom = from ?? DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30));
        var windowTo = to ?? DateOnly.FromDateTime(DateTime.UtcNow);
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
              AND coalesce(r.posted_at, r.created_at)::date BETWEEN {windowFrom} AND {windowTo}
              AND ({invoice} = '' OR s.invoice_number = {invoice})
            ORDER BY coalesce(r.posted_at, r.created_at) DESC
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = items.Count, from = windowFrom, to = windowTo });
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

    private sealed record PreparedReturn(Guid SaleItemId, Guid BatchId, decimal Quantity, decimal Refund, decimal Tax, bool Restockable);
}

public sealed record SalesReturnRow(Guid Id, string ReturnNumber, string InvoiceNumber, DateTimeOffset ReturnedAt,
    string Reason, decimal TotalRefund, string Status, string RefundMethod, int ItemCount, string? CreatedByName);

public sealed record SalesReturnItemRow(Guid Id, string NameEn, string NameAr, string Sku, decimal Quantity,
    decimal RefundAmount, bool Restockable);

public sealed record SalesReturnRequest(string? Reason, IReadOnlyList<SalesReturnLine> Lines, string? RefundMethod = null);

public sealed record SalesReturnLine(Guid SaleLineId, decimal Quantity, bool Restockable = true);

internal sealed record SaleHeader(Guid Id, string InvoiceNumber, Guid ShiftId, decimal Total);

internal sealed record SaleItemState(Guid Id, decimal Quantity, decimal LineTotal, decimal TaxAmount, decimal ReturnedQuantity, Guid BatchId);
