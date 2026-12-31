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
public sealed class ReportsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/reports/{name}")]
    [RequirePermission("sales.view")]
    public async Task<IActionResult> Run(
        string name,
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] int? days = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 200,
        CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        var today = CairoTime.Today;
        var startDay = from ?? today.AddDays(-30);
        var endDay = to ?? today;
        if (endDay < startDay)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                "The report's end date cannot be before its start date.");
        }

        // A Cairo business day starts at 00:00 Cairo time, which is not midnight UTC. Comparing timestamptz
        // rows against the UTC midnight of the date parameter shifted every report by two or three hours.
        var startUtc = CairoTime.StartOfDayUtc(startDay);
        var endExclusiveUtc = CairoTime.StartOfDayUtc(endDay.AddDays(1));

        switch (name.Trim().ToLowerInvariant())
        {
            case "sales-summary":
            {
                var rows = await db.Database.SqlQuery<SalesDayRow>($"""
                    SELECT (s.sale_date AT TIME ZONE 'Africa/Cairo')::date AS "Day",
                           count(*)::int AS "Receipts",
                           sum(s.total_amount) AS "Total"
                    FROM sales s
                    WHERE s.branch_id = {branchId}
                      AND s.status = 'COMPLETED'
                      AND s.sale_date >= {startUtc} AND s.sale_date < {endExclusiveUtc}
                    GROUP BY 1
                    ORDER BY 1
                    """).ToListAsync(cancellationToken);

                return Ok(new { report = "sales-summary", from = startDay, to = endDay, rows });
            }

            case "stock-on-hand":
            {
                if (!await AllowedAsync("inventory.view", cancellationToken))
                {
                    return Forbidden("inventory.view");
                }

                // The stock keeper's finding: one figure that counted quarantined, recalled and expired batches
                // as if they were sellable. The report now separates what is on the shelf from what can be sold,
                // using the batch's effective expiry so a MONTH batch lasts through the end of its month.
                var rows = await db.Database.SqlQuery<StockRow>($"""
                    SELECT m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                           coalesce(sum(sb.on_hand), 0)::numeric AS "OnHand",
                           coalesce(sum(CASE WHEN b.status = 'ACTIVE'
                                              AND pms_effective_expiry_date(b.expiration_date, b.expiry_precision) >= {today}
                                             THEN sb.on_hand - sb.reserved ELSE 0 END), 0)::numeric AS "Available",
                           coalesce(sum(CASE WHEN b.status IN ('QUARANTINED', 'RECALLED')
                                             THEN sb.on_hand ELSE 0 END), 0)::numeric AS "Quarantined",
                           coalesce(sum(CASE WHEN pms_effective_expiry_date(b.expiration_date, b.expiry_precision) < {today}
                                             THEN sb.on_hand ELSE 0 END), 0)::numeric AS "Expired",
                           m.minimum_stock AS "MinimumStock"
                    FROM medicines m
                    LEFT JOIN batches b ON b.medicine_id = m.id
                    LEFT JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
                    WHERE m.is_active
                    GROUP BY m.id, m.sku, m.name_ar, m.name_en, m.minimum_stock
                    ORDER BY m.name_ar
                    """).ToListAsync(cancellationToken);

                return Ok(new
                {
                    report = "stock-on-hand",
                    definition = "OnHand is every unit on the shelf, whatever state its batch is in. Available is what can be sold: active batches that are not past their effective expiry date (MONTH batches last through the end of their month), less what is reserved. Quarantined is quarantined and recalled batches. Expired is batches past their effective expiry date. Quarantined and expired are also part of OnHand, so the columns are not meant to add up.",
                    rows
                });
            }

            case "expiry":
            {
                if (!await AllowedAsync("inventory.view", cancellationToken))
                {
                    return Forbidden("inventory.view");
                }

                // The purchase cost on each batch is inventory.view_cost's, not the shelf list's: with a selling
                // price beside it, it is the margin. Asked here, and the query answers null when it is not held,
                // so the figure is never in a payload for an account that may not read it.
                var seesCost = await AllowedAsync("inventory.view_cost", cancellationToken);

                var window = Math.Clamp(days ?? 90, 1, 365);
                page = Math.Max(page, 1);
                pageSize = Math.Clamp(pageSize, 1, 500);
                var offset = (page - 1) * pageSize;

                var rows = await db.Database.SqlQuery<ExpiryRow>($"""
                    SELECT m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                           m.id AS "ProductId", b.id AS "BatchId", b.batch_number AS "BatchNumber",
                           b.expiration_date AS "ExpiryDate",
                           pms_effective_expiry_date(b.expiration_date, b.expiry_precision) AS "EffectiveExpiryDate",
                           CASE WHEN {seesCost} THEN b.effective_unit_cost END AS "UnitCost",
                           b.status AS "Status", b.source_document AS "SourceDocument",
                           (b.expiration_date - {today}) AS "DaysLeft",
                           sum(sb.on_hand)::numeric AS "OnHand"
                    FROM batches b
                    JOIN medicines m ON m.id = b.medicine_id
                    JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
                    WHERE b.status = 'ACTIVE'
                      AND m.is_active
                      AND sb.on_hand > 0
                      AND pms_effective_expiry_date(b.expiration_date, b.expiry_precision)
                          <= {today} + ({window}::int * INTERVAL '1 day')
                    GROUP BY m.sku, m.name_ar, m.name_en, m.id, b.id, b.batch_number, b.expiration_date,
                             b.expiry_precision, b.effective_unit_cost, b.status, b.source_document
                    ORDER BY b.expiration_date, m.name_ar
                    LIMIT {pageSize} OFFSET {offset}
                    """).ToListAsync(cancellationToken);

                var total = await db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value"
                    FROM (
                        SELECT b.id
                        FROM batches b
                        JOIN medicines m ON m.id = b.medicine_id
                        JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
                        WHERE b.status = 'ACTIVE'
                          AND m.is_active
                          AND sb.on_hand > 0
                          AND pms_effective_expiry_date(b.expiration_date, b.expiry_precision)
                              <= {today} + ({window}::int * INTERVAL '1 day')
                        GROUP BY b.id
                    ) x
                    """).SingleAsync(cancellationToken);

                return Ok(new { report = "expiry", days = window, page, pageSize, totalCount = total, rows });
            }

            case "profit":
            {
                if (!await AllowedAsync("finance.view_profit", cancellationToken))
                {
                    return Forbidden("finance.view_profit");
                }

                var rows = await db.Database.SqlQuery<ProfitRow>($"""
                    WITH sale_days AS (
                        SELECT day, count(*)::int AS receipts, sum(revenue) AS revenue, sum(cost) AS cost
                        FROM (
                            SELECT s.id,
                                   (s.sale_date AT TIME ZONE 'Africa/Cairo')::date AS day,
                                   (s.subtotal - s.discount_amount) AS revenue,
                                   coalesce((
                                       SELECT sum(sib.quantity * sib.unit_cost)
                                       FROM sale_items si
                                       JOIN sale_item_batches sib ON sib.sale_item_id = si.id
                                       WHERE si.sale_id = s.id
                                   ), 0) AS cost
                            FROM sales s
                            WHERE s.branch_id = {branchId}
                              AND s.status = 'COMPLETED'
                              AND s.sale_date >= {startUtc} AND s.sale_date < {endExclusiveUtc}
                        ) x
                        GROUP BY day
                    ),
                    refund_days AS (
                        SELECT (r.posted_at AT TIME ZONE 'Africa/Cairo')::date AS day,
                               sum(ri.refund_amount - ri.tax_reversed) AS refunded,
                               sum(CASE WHEN ri.restockable THEN
                                       round(ri.quantity * coalesce((
                                           SELECT sum(sib.quantity * sib.unit_cost) / NULLIF(sum(sib.quantity), 0)
                                           FROM sale_item_batches sib
                                           WHERE sib.sale_item_id = ri.sale_item_id
                                       ), 0), 2)
                                   ELSE 0 END) AS cost_reversed
                        FROM sales_returns r
                        JOIN sales_return_items ri ON ri.sales_return_id = r.id
                        WHERE r.branch_id = {branchId}
                          AND r.status = 'POSTED'
                          AND r.posted_at >= {startUtc} AND r.posted_at < {endExclusiveUtc}
                        GROUP BY 1
                    ),
                    expense_days AS (
                        SELECT e.expense_date AS day, sum(e.amount) AS expenses
                        FROM expenses e
                        WHERE e.branch_id = {branchId}
                          AND e.status = 'POSTED'
                          AND e.expense_date BETWEEN {startDay} AND {endDay}
                        GROUP BY e.expense_date
                    ),
                    combined AS (
                        SELECT coalesce(d.day, r.day, e.day) AS day,
                               coalesce(d.receipts, 0) AS receipts,
                               coalesce(d.revenue, 0) AS revenue,
                               coalesce(d.cost, 0) - coalesce(r.cost_reversed, 0) AS cost,
                               coalesce(r.refunded, 0) AS refunded,
                               coalesce(e.expenses, 0) AS expenses
                        FROM sale_days d
                        FULL JOIN refund_days r ON r.day = d.day
                        FULL JOIN expense_days e ON e.day = coalesce(d.day, r.day)
                    )
                    SELECT day AS "Day",
                           receipts AS "Receipts",
                           revenue AS "Revenue",
                           cost AS "Cost",
                           refunded AS "Refunds",
                           (revenue - cost - refunded) AS "Profit",
                           expenses AS "Expenses",
                           (revenue - cost - refunded - expenses) AS "NetProfit"
                    FROM combined
                    ORDER BY 1
                    """).ToListAsync(cancellationToken);

                return Ok(new
                {
                    report = "profit",
                    from = startDay,
                    to = endDay,
                    definition = "Revenue is the net goods value of completed sales (subtotal less invoice discount, excluding VAT). Cost is the snapshot unit cost of the batches each line took, less the cost of returned units that went back on the shelf. Refunds are posted returns net of reversed VAT. Profit is revenue minus cost minus refunds; NetProfit also deducts posted expenses for the period.",
                    rows
                });
            }

            default:
                return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", $"There is no report called '{name}'.");
        }
    }

    private async Task<bool> AllowedAsync(string permission, CancellationToken cancellationToken) =>
        requestContext.UserId is { } userId
        && await InProcessPermissions.HasAsync(db, userId, permission, cancellationToken);

    private IActionResult Forbidden(string permission) =>
        this.ProblemWithCode(StatusCodes.Status403Forbidden, "FORBIDDEN",
            $"Missing required permission '{permission}'.");
}

public sealed record SalesDayRow(DateOnly Day, int Receipts, decimal Total);

public sealed record StockRow(string Sku, string NameAr, string NameEn, decimal OnHand, decimal Available,
    decimal Quarantined, decimal Expired, decimal MinimumStock);

public sealed record ExpiryRow(string Sku, string NameAr, string NameEn, Guid ProductId, Guid BatchId, string BatchNumber,
    DateOnly ExpiryDate, decimal? UnitCost, string Status, int DaysLeft, decimal OnHand,
    string? SourceDocument = null, DateOnly? EffectiveExpiryDate = null);

public sealed record ProfitRow(DateOnly Day, int Receipts, decimal Revenue, decimal Cost, decimal Refunds,
    decimal Profit, decimal Expenses = 0m, decimal NetProfit = 0m);
