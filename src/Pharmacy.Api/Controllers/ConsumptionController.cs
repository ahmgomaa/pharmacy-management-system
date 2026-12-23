using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

/// <summary>
/// Consumption is computed from the sale lines every time it is asked for: units sold in a window
/// minus the units returned against those sales in the same window, divided by the days in the window.
/// Nothing is cached, so the figure cannot drift away from the sales it comes from.
/// </summary>
[ApiController]
[Authorize]
public sealed class ConsumptionController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/products/consumption")]
    [RequirePermission("medicines.view")]
    public async Task<IActionResult> List([FromQuery] string? q = null, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        var branchId = requestContext.BranchId.Value;
        var today = CairoTime.Today;

        var items = await db.Database.SqlQuery<ConsumptionRow>($"""
            WITH sold AS (
                SELECT si.medicine_id,
                       sum(si.quantity) FILTER (WHERE s.sale_date >= NOW() - INTERVAL '30 days') AS qty30,
                       sum(si.quantity) FILTER (WHERE s.sale_date >= NOW() - INTERVAL '90 days') AS qty90,
                       max(s.sale_date) AS last_sale
                FROM sale_items si
                JOIN sales s ON s.id = si.sale_id
                WHERE s.branch_id = {branchId} AND s.status = 'COMPLETED'
                GROUP BY si.medicine_id
            ),
            returned AS (
                SELECT si.medicine_id,
                       sum(sri.quantity) FILTER (WHERE s.sale_date >= NOW() - INTERVAL '30 days') AS qty30,
                       sum(sri.quantity) FILTER (WHERE s.sale_date >= NOW() - INTERVAL '90 days') AS qty90
                FROM sales_return_items sri
                JOIN sales_returns sr ON sr.id = sri.sales_return_id
                JOIN sale_items si ON si.id = sri.sale_item_id
                JOIN sales s ON s.id = si.sale_id
                WHERE sr.branch_id = {branchId} AND sr.status = 'POSTED'
                GROUP BY si.medicine_id
            )
            SELECT m.id AS "ProductId", m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   coalesce(sold.qty30, 0) - coalesce(returned.qty30, 0) AS "Units30",
                   coalesce(sold.qty90, 0) - coalesce(returned.qty90, 0) AS "Units90",
                   round(((coalesce(sold.qty30, 0) - coalesce(returned.qty30, 0)) / 30.0)::numeric, 3) AS "PerDay30",
                   round(((coalesce(sold.qty90, 0) - coalesce(returned.qty90, 0)) / 90.0)::numeric, 3) AS "PerDay90",
                   sold.last_sale AS "LastSaleDate",
                   (coalesce(returned.qty30, 0))::numeric AS "Returned30",
                   (coalesce(sold.qty30, 0))::numeric AS "Sold30",
                   coalesce((SELECT sum(sb.on_hand) FROM stock_balances sb
                             JOIN batches b ON b.id = sb.batch_id
                             WHERE b.medicine_id = m.id AND sb.branch_id = {branchId}
                               AND b.status = 'ACTIVE'
                               AND pms_effective_expiry_date(b.expiration_date, b.expiry_precision) >= {today}), 0)::numeric AS "OnHand"
            FROM medicines m
            LEFT JOIN sold ON sold.medicine_id = m.id
            LEFT JOIN returned ON returned.medicine_id = m.id
            WHERE m.is_active
              AND (CAST({term} AS text) IS NULL
                   OR m.name_ar ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.name_en ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.sku ILIKE '%' || CAST({term} AS text) || '%')
            ORDER BY m.name_en
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        var total = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM medicines m
            WHERE m.is_active
              AND (CAST({term} AS text) IS NULL
                   OR m.name_ar ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.name_en ILIKE '%' || CAST({term} AS text) || '%'
                   OR m.sku ILIKE '%' || CAST({term} AS text) || '%')
            """).SingleAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = total, definition = ConsumptionDefinition });    }

    private const string ConsumptionDefinition =
        "Units sold in the window, minus units returned against those sales in the same window, divided by the days in the window.";
}

public sealed record ConsumptionRow(Guid ProductId, string Sku, string NameAr, string NameEn, decimal Units30,
    decimal Units90, decimal PerDay30, decimal PerDay90, DateTimeOffset? LastSaleDate, decimal OnHand,
    decimal Sold30, decimal Returned30);
