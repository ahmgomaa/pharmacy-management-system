using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

/// <summary>
/// Blocking a batch that must not be sold. This is a local decision taken at the counter, not a report to
/// anyone: the batch and its serials are quarantined and the branch stock leaves the shelf in one transaction.
/// </summary>
[ApiController]
[Authorize]
public sealed class TraceabilityController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpPost("/traceability/batches/{id:guid}/quarantine")]
    [RequirePermission("inventory.adjust")]
    public async Task<IActionResult> Quarantine(Guid id, [FromBody] QuarantineRequest request,
        CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        var branchId = requestContext.BranchId.Value;
        var batch = await db.Database.SqlQuery<BatchBlockState>($"""
            SELECT b.id AS "Id", b.batch_number AS "BatchNumber", b.status AS "Status",
                   coalesce((SELECT sum(sb.on_hand) FROM stock_balances sb
                             WHERE sb.batch_id = b.id AND sb.branch_id = {branchId}), 0)::numeric AS "OnHand"
            FROM batches b WHERE b.id = {id}
            """).FirstOrDefaultAsync(cancellationToken);

        if (batch is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No batch exists with this identifier.");
        }

        if (batch.Status is "QUARANTINED" or "RECALLED")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "BATCH_BLOCKED",
                "This batch is already quarantined or recalled.");
        }

        var reason = string.IsNullOrWhiteSpace(request.Reason) ? "Batch quarantined" : request.Reason.Trim();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE batches SET status = 'QUARANTINED', updated_at = NOW(), row_version = row_version + 1 WHERE id = {id}
            """, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE package_serials SET status = 'QUARANTINED' WHERE batch_id = {id} AND status = 'IN_STOCK'
            """, cancellationToken);

        if (batch.OnHand > 0)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances SET on_hand = 0, row_version = row_version + 1
                WHERE batch_id = {id} AND branch_id = {branchId}
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {id}, 'QUARANTINE_IN', {-batch.OnHand}, 'QUARANTINE', {id}, {reason},
                        {requestContext.UserId.Value})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return Ok(new { id, batchNumber = batch.BatchNumber, status = "QUARANTINED", quarantined = batch.OnHand, reason });
    }
}

public sealed record QuarantineRequest(string? Reason);

internal sealed record BatchBlockState(Guid Id, string BatchNumber, string Status, decimal OnHand);
