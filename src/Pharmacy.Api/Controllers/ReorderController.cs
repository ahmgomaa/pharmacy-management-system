using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

/// <summary>
/// What to buy next: the items that have fallen under their minimum stock, with the sales rate that says how
/// fast they move, the pack they come in and the last price a distributor charged for them. The screen turns
/// this into a suggested quantity per item and a purchase order per supplier; the figures here are the inputs.
/// </summary>
[ApiController]
[Authorize]
public sealed class ReorderController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/reorder-suggestions")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> List([FromQuery] string? q = null, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100, CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        var branchId = requestContext.BranchId.Value;

        var items = await db.Database.SqlQuery<ReorderRow>($"""
            WITH sold AS (
                SELECT si.medicine_id,
                       sum(si.quantity) FILTER (WHERE s.sale_date >= NOW() - INTERVAL '30 days') AS qty30,
                       sum(si.quantity) FILTER (WHERE s.sale_date >= NOW() - INTERVAL '90 days') AS qty90
                FROM sale_items si
                JOIN sales s ON s.id = si.sale_id
                WHERE s.branch_id = {branchId} AND s.status = 'COMPLETED'
                GROUP BY si.medicine_id
            ),
            returned AS (
                SELECT si.medicine_id,
                       sum(sri.quantity) FILTER (WHERE sr.posted_at >= NOW() - INTERVAL '30 days') AS qty30,
                       sum(sri.quantity) FILTER (WHERE sr.posted_at >= NOW() - INTERVAL '90 days') AS qty90
                FROM sales_return_items sri
                JOIN sales_returns sr ON sr.id = sri.sales_return_id
                JOIN sale_items si ON si.id = sri.sale_item_id
                WHERE sr.branch_id = {branchId} AND sr.status = 'POSTED'
                GROUP BY si.medicine_id
            ),
            available AS (
                SELECT b.medicine_id,
                       coalesce(sum(CASE WHEN b.status = 'ACTIVE' AND b.expiration_date >= CURRENT_DATE
                                         THEN sb.on_hand - sb.reserved ELSE 0 END), 0)::numeric AS qty
                FROM batches b
                JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
                GROUP BY b.medicine_id
            ),
            last_delivery AS (
                SELECT DISTINCT ON (gri.medicine_id)
                       gri.medicine_id, gri.effective_unit_cost, gr.supplier_id, gr.posted_at
                FROM goods_receipt_items gri
                JOIN goods_receipts gr ON gr.id = gri.goods_receipt_id AND gr.status = 'POSTED'
                ORDER BY gri.medicine_id, gr.posted_at DESC
            )
            SELECT m.id AS "ProductId", m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   m.minimum_stock AS "MinimumStock",
                   coalesce(available.qty, 0)::numeric AS "Available",
                   (coalesce(sold.qty30, 0) - coalesce(returned.qty30, 0))::numeric AS "Units30",
                   (coalesce(sold.qty90, 0) - coalesce(returned.qty90, 0))::numeric AS "Units90",
                   round(((coalesce(sold.qty30, 0) - coalesce(returned.qty30, 0)) / 30.0)::numeric, 3) AS "PerDay30",
                   round(((coalesce(sold.qty90, 0) - coalesce(returned.qty90, 0)) / 90.0)::numeric, 3) AS "PerDay90",
                   coalesce(m.units_per_pack, 1)::int AS "PackSize",
                   coalesce(last_delivery.effective_unit_cost, latest.effective_unit_cost, 0)::numeric AS "LastCost",
                   coalesce(last_delivery.supplier_id, latest.supplier_id) AS "LastSupplierId",
                   s.name AS "LastSupplierName",
                   last_delivery.posted_at AS "LastDeliveredAt"
            FROM medicines m
            LEFT JOIN sold ON sold.medicine_id = m.id
            LEFT JOIN returned ON returned.medicine_id = m.id
            LEFT JOIN available ON available.medicine_id = m.id
            LEFT JOIN last_delivery ON last_delivery.medicine_id = m.id
            LEFT JOIN LATERAL (
                SELECT b.effective_unit_cost, b.supplier_id
                FROM batches b
                WHERE b.medicine_id = m.id
                ORDER BY b.expiration_date DESC, b.batch_number DESC
                LIMIT 1
            ) latest ON TRUE
            LEFT JOIN suppliers s ON s.id = coalesce(last_delivery.supplier_id, latest.supplier_id)
            WHERE m.is_active
              AND m.minimum_stock > 0
              AND coalesce(available.qty, 0) < m.minimum_stock
              AND (CAST({term} AS text) IS NULL
                   OR m.name_ar ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.name_en ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.sku ILIKE '%' || CAST({term} AS text) || '%')
            ORDER BY s.name NULLS LAST, m.name_en
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        var totalCount = await db.Database.SqlQuery<int>($"""
            WITH available AS (
                SELECT b.medicine_id,
                       coalesce(sum(CASE WHEN b.status = 'ACTIVE' AND b.expiration_date >= CURRENT_DATE
                                         THEN sb.on_hand - sb.reserved ELSE 0 END), 0)::numeric AS qty
                FROM batches b
                JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
                GROUP BY b.medicine_id
            )
            SELECT count(*)::int AS "Value"
            FROM medicines m
            LEFT JOIN available ON available.medicine_id = m.id
            WHERE m.is_active
              AND m.minimum_stock > 0
              AND coalesce(available.qty, 0) < m.minimum_stock
              AND (CAST({term} AS text) IS NULL
                   OR m.name_ar ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.name_en ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.sku ILIKE '%' || CAST({term} AS text) || '%')
            """).SingleAsync(cancellationToken);

        return Ok(new
        {
            items,
            page,
            pageSize,
            totalCount,
            definition = "An item is suggested when what can be sold is under its minimum stock. Available counts active, unexpired batches less what is reserved; the sales rate is units sold minus units returned over the window divided by its days; the last cost and supplier come from the most recent posted goods receipt, or from the newest batch when nothing was received yet."
        });
    }
}

public sealed record ReorderRow(
    Guid ProductId,
    string Sku,
    string NameAr,
    string NameEn,
    decimal MinimumStock,
    decimal Available,
    decimal Units30,
    decimal Units90,
    decimal PerDay30,
    decimal PerDay90,
    int PackSize,
    decimal LastCost,
    Guid? LastSupplierId,
    string? LastSupplierName,
    DateTimeOffset? LastDeliveredAt);
