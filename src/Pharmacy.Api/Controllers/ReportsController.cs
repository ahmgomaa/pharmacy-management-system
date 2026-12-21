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
                var rows = await db.Database.SqlQuery<StockRow>($"""
                    SELECT m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                           coalesce(sum(sb.on_hand), 0)::numeric AS "OnHand", m.minimum_stock AS "MinimumStock"
                    FROM medicines m
                    LEFT JOIN batches b ON b.medicine_id = m.id
                    LEFT JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
                    WHERE m.is_active
                    GROUP BY m.id, m.sku, m.name_ar, m.name_en, m.minimum_stock
                    ORDER BY m.name_ar
                    """).ToListAsync(cancellationToken);

                return Ok(new { report = "stock-on-hand", rows });
            }

            default:
                return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", $"There is no report called '{name}'.");
        }
    }
}

public sealed record SalesDayRow(DateOnly Day, int Receipts, decimal Total);

public sealed record StockRow(string Sku, string NameAr, string NameEn, decimal OnHand, decimal MinimumStock);
