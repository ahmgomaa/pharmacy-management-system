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
public sealed class BatchesController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpGet("/batches")]
    [RequirePermission("inventory.view")]
    public async Task<IActionResult> List(
        [FromQuery] Guid? productId = null,
        [FromQuery] bool includeEmpty = false,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        if (page < 1)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Page must be 1 or greater.");
        }

        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        // The batch is global, its stock is not: the figures are this branch's shelf, joined in the ON
        // clause so a batch with no stock here still lists when empty rows are asked for.
        var branchId = requestContext.BranchId.Value;
        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (page - 1) * pageSize;

        var items = await db.Database.SqlQuery<BatchRow>($"""
            SELECT b.id AS "Id",
                   b.medicine_id AS "ProductId",
                   b.batch_number AS "BatchNumber",
                   b.expiration_date AS "ExpiryDate",
                   b.expiry_precision AS "ExpiryPrecision",
                   b.status AS "Status",
                   coalesce(sum(sb.on_hand), 0)::numeric AS "OnHand",
                   b.effective_unit_cost AS "UnitCost"
            FROM batches b
            LEFT JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
            WHERE (CAST({productId} AS uuid) IS NULL OR b.medicine_id = CAST({productId} AS uuid))
            GROUP BY b.id, b.medicine_id, b.batch_number, b.expiration_date, b.expiry_precision, b.status, b.effective_unit_cost
            HAVING {includeEmpty} OR coalesce(sum(sb.on_hand), 0) <> 0
            ORDER BY b.expiration_date, b.batch_number
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        var totalCount = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM (
                SELECT b.id
                FROM batches b
                LEFT JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
                WHERE (CAST({productId} AS uuid) IS NULL OR b.medicine_id = CAST({productId} AS uuid))
                GROUP BY b.id
                HAVING {includeEmpty} OR coalesce(sum(sb.on_hand), 0) <> 0
            ) filtered
            """).SingleAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount });
    }
}

public sealed record BatchRow(
    Guid Id,
    Guid ProductId,
    string BatchNumber,
    DateOnly ExpiryDate,
    string ExpiryPrecision,
    string Status,
    decimal OnHand,
    decimal UnitCost);
