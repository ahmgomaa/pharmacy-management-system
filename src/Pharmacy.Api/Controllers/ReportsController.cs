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
public sealed class ReportsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/reports/{name}")]
    [RequirePermission("sales.view")]
    public async Task<IActionResult> Run(
        string name,
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] int? days = null,
        [FromQuery] Guid? item = null,
        [FromQuery] string? q = null,
        CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        var start = (from ?? DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30))).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var end = (to ?? DateOnly.FromDateTime(DateTime.UtcNow)).ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc);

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
                      AND s.sale_date BETWEEN {start} AND {end}
                    GROUP BY 1
                    ORDER BY 1
                    """).ToListAsync(cancellationToken);

                return Ok(new { report = "sales-summary", from = DateOnly.FromDateTime(start), to = DateOnly.FromDateTime(end), rows });
            }

            case "stock-on-hand":
            {
                // The stock keeper's finding: one figure that counted quarantined, recalled and expired batches
                // as if they were sellable. The report now separates what is on the shelf from what can be sold.
                var rows = await db.Database.SqlQuery<StockRow>($"""
                    SELECT m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                           coalesce(sum(sb.on_hand), 0)::numeric AS "OnHand",
                           coalesce(sum(CASE WHEN b.status = 'ACTIVE' AND b.expiration_date >= CURRENT_DATE
                                             THEN sb.on_hand - sb.reserved ELSE 0 END), 0)::numeric AS "Available",
                           coalesce(sum(CASE WHEN b.status IN ('QUARANTINED', 'RECALLED')
                                             THEN sb.on_hand ELSE 0 END), 0)::numeric AS "Quarantined",
                           coalesce(sum(CASE WHEN b.expiration_date < CURRENT_DATE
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
                    definition = "OnHand is every unit on the shelf, whatever state its batch is in. Available is what can be sold: active batches that are not expired, less what is reserved. Quarantined is quarantined and recalled batches. Expired is batches past their expiry date. Quarantined and expired are also part of OnHand, so the columns are not meant to add up.",
                    rows
                });
            }

            case "expiry":
            {
                var window = Math.Clamp(days ?? 90, 1, 365);
                var rows = await db.Database.SqlQuery<ExpiryRow>($"""
                    SELECT m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                           m.id AS "ProductId", b.id AS "BatchId", b.batch_number AS "BatchNumber", b.expiration_date AS "ExpiryDate",
                           b.effective_unit_cost AS "UnitCost", b.status AS "Status",
                           (b.expiration_date - CURRENT_DATE) AS "DaysLeft",
                           sum(sb.on_hand)::numeric AS "OnHand"
                    FROM batches b
                    JOIN medicines m ON m.id = b.medicine_id
                    JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
                    WHERE b.status = 'ACTIVE'
                      AND m.is_active
                      AND sb.on_hand > 0
                      AND b.expiration_date <= CURRENT_DATE + ({window}::int * INTERVAL '1 day')
                    GROUP BY m.sku, m.name_ar, m.name_en, m.id, b.id, b.batch_number, b.expiration_date,
                             b.effective_unit_cost, b.status
                    ORDER BY b.expiration_date, m.name_ar
                    LIMIT 200
                    """).ToListAsync(cancellationToken);

                return Ok(new { report = "expiry", days = window, rows });
            }

            case "profit":
            {
                var rows = await db.Database.SqlQuery<ProfitRow>($"""
                    WITH sale_days AS (
                        SELECT (s.sale_date AT TIME ZONE 'Africa/Cairo')::date AS day,
                               count(DISTINCT s.id)::int AS receipts,
                               sum(si.line_total) AS revenue,
                               sum(coalesce(batch_cost.cost, 0)) AS cost
                        FROM sales s
                        JOIN sale_items si ON si.sale_id = s.id
                        LEFT JOIN (
                            SELECT sale_item_id, sum(quantity * unit_cost) AS cost
                            FROM sale_item_batches
                            GROUP BY sale_item_id
                        ) batch_cost ON batch_cost.sale_item_id = si.id
                        WHERE s.branch_id = {branchId}
                          AND s.status = 'COMPLETED'
                          AND s.sale_date BETWEEN {start} AND {end}
                        GROUP BY 1
                    ),
                    refund_days AS (
                        SELECT (r.posted_at AT TIME ZONE 'Africa/Cairo')::date AS day,
                               sum(r.total_refund) AS refunded
                        FROM sales_returns r
                        WHERE r.branch_id = {branchId}
                          AND r.status = 'POSTED'
                          AND r.posted_at BETWEEN {start} AND {end}
                        GROUP BY 1
                    )
                    SELECT coalesce(d.day, r.day) AS "Day",
                           coalesce(d.receipts, 0) AS "Receipts",
                           coalesce(d.revenue, 0) AS "Revenue",
                           coalesce(d.cost, 0) AS "Cost",
                           coalesce(r.refunded, 0) AS "Refunds",
                           coalesce(d.revenue, 0) - coalesce(d.cost, 0) - coalesce(r.refunded, 0) AS "Profit"
                    FROM sale_days d
                    FULL JOIN refund_days r ON r.day = d.day
                    ORDER BY 1
                    """).ToListAsync(cancellationToken);

                return Ok(new
                {
                    report = "profit",
                    from = DateOnly.FromDateTime(start),
                    to = DateOnly.FromDateTime(end),
                    definition = "Revenue is the sale line totals of completed sales; cost is the snapshot unit cost of the batches each line took; refunds are posted returns. Profit is revenue minus cost minus refunds, per day.",
                    rows
                });
            }

            case "day-receipts":
            {
                var day = from ?? DateOnly.FromDateTime(DateTime.UtcNow);
                var rows = await db.Database.SqlQuery<DayReceiptRow>($"""
                    SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber",
                           s.sale_date AS "SoldAt",
                           s.total_amount AS "Total",
                           s.payment_status AS "PaymentStatus"
                    FROM sales s
                    WHERE s.branch_id = {branchId}
                      AND s.status = 'COMPLETED'
                      AND (s.sale_date AT TIME ZONE 'Africa/Cairo')::date = {day}
                    ORDER BY s.sale_date
                    LIMIT 500
                    """).ToListAsync(cancellationToken);

                return Ok(new { report = "day-receipts", date = day, rows });
            }

            case "item-sales":
            {
                var rows = await db.Database.SqlQuery<ItemSalesRow>($"""
                    SELECT m.id AS "MedicineId", m.sku AS "Sku", m.name_en AS "NameEn", m.name_ar AS "NameAr",
                           sum(si.quantity)::numeric AS "Quantity",
                           sum(si.line_total)::numeric AS "Value",
                           coalesce(cat.name_en, 'Uncategorised') AS "Category",
                           coalesce((SELECT sup.name
                                     FROM batches b
                                     JOIN suppliers sup ON sup.id = b.supplier_id
                                     WHERE b.medicine_id = m.id
                                     ORDER BY b.expiration_date
                                     LIMIT 1), 'No supplier') AS "Supplier"
                    FROM sales s
                    JOIN sale_items si ON si.sale_id = s.id
                    JOIN medicines m ON m.id = si.medicine_id
                    LEFT JOIN categories cat ON cat.id = m.category_id
                    WHERE s.branch_id = {branchId}
                      AND s.status = 'COMPLETED'
                      AND s.sale_date BETWEEN {start} AND {end}
                    GROUP BY m.id, m.sku, m.name_en, m.name_ar, cat.name_en
                    ORDER BY 5 DESC
                    LIMIT 500
                    """).ToListAsync(cancellationToken);

                return Ok(new
                {
                    report = "item-sales",
                    from = DateOnly.FromDateTime(start),
                    to = DateOnly.FromDateTime(end),
                    rows
                });
            }

            case "item-sales-detail":
            {
                if (item is null)
                {
                    return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "An item is required.");
                }

                var rows = await db.Database.SqlQuery<ItemSaleLineRow>($"""
                    SELECT (s.sale_date AT TIME ZONE 'Africa/Cairo')::date AS "Day",
                           s.invoice_number AS "InvoiceNumber",
                           sum(si.quantity)::numeric AS "Quantity",
                           sum(si.line_total)::numeric AS "Value"
                    FROM sales s
                    JOIN sale_items si ON si.sale_id = s.id
                    WHERE s.branch_id = {branchId}
                      AND s.status = 'COMPLETED'
                      AND si.medicine_id = {item}
                      AND s.sale_date BETWEEN {start} AND {end}
                    GROUP BY 1, s.invoice_number, s.sale_date
                    ORDER BY s.sale_date
                    LIMIT 500
                    """).ToListAsync(cancellationToken);

                return Ok(new { report = "item-sales-detail", item, rows });
            }

            case "item-movement":
            {
                var code = (q ?? string.Empty).Trim();
                var rows = await db.Database.SqlQuery<StockMovementRow>($"""
                    WITH movements AS (
                        SELECT m.sku AS "Sku", m.name_en AS "NameEn",
                               sm.created_at AS "At",
                               (sm.created_at AT TIME ZONE 'Africa/Cairo')::date AS "Day",
                               sm.movement_type AS "DocumentType",
                               coalesce(s.invoice_number, '') AS "DocumentNumber",
                               CASE WHEN sm.quantity_change > 0 THEN sm.quantity_change ELSE 0 END AS "In",
                               CASE WHEN sm.quantity_change < 0 THEN -sm.quantity_change ELSE 0 END AS "Out",
                               sum(sm.quantity_change) OVER (PARTITION BY m.id ORDER BY sm.created_at, sm.id
                                                             ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS "Balance"
                        FROM stock_movements sm
                        JOIN batches b ON b.id = sm.batch_id
                        JOIN medicines m ON m.id = b.medicine_id
                        LEFT JOIN sales s ON sm.reference_type = 'SALE' AND s.id = sm.reference_id
                        WHERE sm.branch_id = {branchId}
                          AND sm.created_at BETWEEN {start} AND {end}
                          AND ({code} = '' OR m.sku ILIKE '%' || {code} || '%')
                    )
                    SELECT "Sku", "NameEn", "At", "Day", "DocumentType", "DocumentNumber", "In", "Out", "Balance"
                    FROM movements
                    ORDER BY "At", "Sku"
                    LIMIT 500
                    """).ToListAsync(cancellationToken);

                var opening = 0m;
                if (code.Length > 0)
                {
                    opening = await db.Database
                        .SqlQuery<decimal>($"""
                            SELECT coalesce(sum(sm.quantity_change), 0)::numeric AS "Value"
                            FROM stock_movements sm
                            JOIN batches b ON b.id = sm.batch_id
                            JOIN medicines m ON m.id = b.medicine_id
                            WHERE sm.branch_id = {branchId}
                              AND sm.created_at < {start}
                              AND m.sku ILIKE '%' || {code} || '%'
                            """)
                        .SingleAsync(cancellationToken);
                }

                return Ok(new { report = "item-movement", from = DateOnly.FromDateTime(start), to = DateOnly.FromDateTime(end), opening, rows });
            }

            case "sales-invoices":
            {
                var rows = await db.Database.SqlQuery<SalesInvoiceRow>($"""
                    SELECT s.invoice_number AS "InvoiceNumber",
                           s.sale_date AS "SoldAt",
                           coalesce(c.full_name, 'Walk-in customer') AS "Customer",
                           coalesce((SELECT string_agg(DISTINCT p.payment_method, ', ')
                                     FROM sale_payments p WHERE p.sale_id = s.id), 'CASH') AS "PaymentMethod",
                           s.total_amount AS "Total",
                           s.total_amount - s.amount_due AS "Paid",
                           s.amount_due AS "Remaining",
                           s.status AS "Status"
                    FROM sales s
                    LEFT JOIN customers c ON c.id = s.customer_id
                    WHERE s.branch_id = {branchId}
                      AND s.status <> 'DRAFT'
                      AND s.sale_date BETWEEN {start} AND {end}
                    ORDER BY s.sale_date DESC
                    LIMIT 500
                    """).ToListAsync(cancellationToken);

                return Ok(new { report = "sales-invoices", from = DateOnly.FromDateTime(start), to = DateOnly.FromDateTime(end), rows });
            }

            case "purchase-invoices":
            {
                var rows = await db.Database.SqlQuery<PurchaseInvoiceRow>($"""
                    SELECT sup.name AS "Supplier",
                           si.invoice_number AS "InvoiceNumber",
                           si.invoice_date AS "InvoiceDate",
                           si.total_amount AS "Total",
                           coalesce((SELECT sum(a.amount) FROM payment_allocations a WHERE a.supplier_invoice_id = si.id), 0) AS "Paid",
                           si.total_amount - coalesce((SELECT sum(a.amount) FROM payment_allocations a WHERE a.supplier_invoice_id = si.id), 0) AS "Remaining",
                           si.status AS "Status"
                    FROM supplier_invoices si
                    JOIN suppliers sup ON sup.id = si.supplier_id
                    WHERE si.branch_id = {branchId}
                      AND si.status <> 'CANCELLED'
                      AND si.invoice_date BETWEEN {start} AND {end}
                    ORDER BY si.invoice_date DESC
                    LIMIT 500
                    """).ToListAsync(cancellationToken);

                return Ok(new { report = "purchase-invoices", from = DateOnly.FromDateTime(start), to = DateOnly.FromDateTime(end), rows });
            }

            default:
                return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", $"There is no report called '{name}'.");
        }
    }
}

public sealed record SalesDayRow(DateOnly Day, int Receipts, decimal Total);

public sealed record StockRow(string Sku, string NameAr, string NameEn, decimal OnHand, decimal Available,
    decimal Quarantined, decimal Expired, decimal MinimumStock);

public sealed record ExpiryRow(string Sku, string NameAr, string NameEn, Guid ProductId, Guid BatchId, string BatchNumber, DateOnly ExpiryDate,
    decimal UnitCost, string Status, int DaysLeft, decimal OnHand);

public sealed record SalesInvoiceRow(Guid Id, string InvoiceNumber, DateTimeOffset SoldAt, string Customer, string PaymentMethod,
    decimal Total, decimal Paid, decimal Remaining, string Status);

public sealed record PurchaseInvoiceRow(string Supplier, string InvoiceNumber, DateOnly InvoiceDate, decimal Total,
    decimal Paid, decimal Remaining, string Status);

public sealed record StockMovementRow(string Sku, string NameEn, DateTimeOffset At, DateOnly Day, string DocumentType,
    string DocumentNumber, decimal In, decimal Out, decimal Balance);

public sealed record ItemSalesRow(Guid MedicineId, string Sku, string NameEn, string NameAr, decimal Quantity, decimal Value,
    string Category, string Supplier);

public sealed record ItemSaleLineRow(DateOnly Day, string InvoiceNumber, decimal Quantity, decimal Value);

public sealed record DayReceiptRow(string InvoiceNumber, DateTimeOffset SoldAt, decimal Total, string PaymentStatus);

public sealed record ProfitRow(DateOnly Day, int Receipts, decimal Revenue, decimal Cost, decimal Refunds, decimal Profit);
