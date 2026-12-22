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
/// The owner's read-only summary: one branch, today's money, what customers owe and what is about to
/// expire. It is the only route an owner token may open, so it has to exist and it has to answer.
/// </summary>
[ApiController]
[Authorize]
public sealed class OverviewController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/api/v1/overview/summary")]
    [RequirePermission("owner.view_summary")]
    public async Task<IActionResult> Summary(CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;
        var today = CairoTime.Today;
        var start = CairoTime.StartOfDayUtc(today);
        var end = CairoTime.StartOfDayUtc(today.AddDays(1));

        var branchName = await db.Database.SqlQuery<string>($"""
            SELECT name_en AS "Value" FROM branches WHERE id = {branchId}
            """).SingleAsync(cancellationToken);

        var sales = await db.Database.SqlQuery<OverviewTotals>($"""
            SELECT count(*)::int AS "Receipts", coalesce(sum(total_amount), 0)::numeric AS "Total"
            FROM sales
            WHERE branch_id = {branchId} AND status = 'COMPLETED'
              AND sale_date >= {start} AND sale_date < {end}
            """).SingleAsync(cancellationToken);

        var returns = await db.Database.SqlQuery<OverviewTotals>($"""
            SELECT count(*)::int AS "Receipts", coalesce(sum(total_refund), 0)::numeric AS "Total"
            FROM sales_returns
            WHERE branch_id = {branchId} AND status = 'POSTED'
              AND posted_at >= {start} AND posted_at < {end}
            """).SingleAsync(cancellationToken);

        var receivables = await db.Database.SqlQuery<decimal>($"""
            SELECT (coalesce(sum(debit), 0) - coalesce(sum(credit), 0))::numeric AS "Value"
            FROM customer_ledger WHERE branch_id = {branchId}
            """).SingleAsync(cancellationToken);

        var expiring = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM batches b
            JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId} AND sb.on_hand > 0
            WHERE b.status = 'ACTIVE'
              AND pms_effective_expiry_date(b.expiration_date, b.expiry_precision) <= {today.AddDays(30)}
            """).SingleAsync(cancellationToken);

        var lowStock = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM medicines m
            WHERE m.is_active
              AND (SELECT coalesce(sum(sb.on_hand), 0)
                   FROM stock_balances sb JOIN batches b ON b.id = sb.batch_id
                   WHERE b.medicine_id = m.id AND sb.branch_id = {branchId}) < m.minimum_stock
            """).SingleAsync(cancellationToken);

        return Ok(new
        {
            branchId,
            branchName,
            date = today,
            sales,
            returns,
            receivables,
            expiringBatches = expiring,
            lowStockItems = lowStock
        });
    }

    private sealed record OverviewTotals(int Receipts, decimal Total);
}
