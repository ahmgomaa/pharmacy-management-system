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
public sealed class RecallAndAlternativesController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpPost("/batches/{id:guid}/recall")]
    [RequirePermission("inventory.adjust")]
    public async Task<IActionResult> Recall(Guid id, [FromBody] RecallRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        var branchId = requestContext.BranchId.Value;
        var batch = await db.Database.SqlQuery<BatchRecallState>($"""
            SELECT b.id AS "Id", b.batch_number AS "BatchNumber", b.status AS "Status",
                   coalesce((SELECT sum(sb.on_hand) FROM stock_balances sb WHERE sb.batch_id = b.id AND sb.branch_id = {branchId}), 0)::numeric AS "OnHand"
            FROM batches b WHERE b.id = {id}
            """).FirstOrDefaultAsync(cancellationToken);

        if (batch is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No batch exists with this identifier.");
        }

        if (batch.Status == "RECALLED")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "ALREADY_RECALLED", "This batch is already recalled.");
        }

        var reason = string.IsNullOrWhiteSpace(request.Reason) ? "Batch recall" : request.Reason.Trim();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE batches SET status = 'RECALLED', updated_at = NOW(), row_version = row_version + 1 WHERE id = {id}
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
                VALUES ({branchId}, {id}, 'QUARANTINE_IN', {-batch.OnHand}, 'RECALL', {id}, {reason},
                        {requestContext.UserId.Value})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return Ok(new { id, batchNumber = batch.BatchNumber, status = "RECALLED", quarantined = batch.OnHand, reason });
    }

    [HttpGet("/products/{id:guid}/alternatives")]
    [RequirePermission("medicines.view")]
    public async Task<IActionResult> Alternatives(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var branchId = requestContext.BranchId.Value;

        var exists = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM medicines WHERE id = {id}")
            .SingleAsync(cancellationToken);
        if (exists == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No product exists with this identifier.");
        }

        var items = await db.Database.SqlQuery<AlternativeRow>($"""
            WITH source AS (SELECT id, generic_name FROM medicines WHERE id = {id})
            SELECT DISTINCT m.id AS "Id", m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   m.selling_price AS "SellingPrice",
                   coalesce((SELECT sum(sb.on_hand)
                             FROM batches b
                             JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
                             WHERE b.medicine_id = m.id AND b.status = 'ACTIVE'), 0)::numeric AS "OnHand",
                   CASE WHEN me.medicine_id IS NOT NULL OR me2.medicine_id IS NOT NULL THEN 'linked' ELSE 'same generic' END AS "Source"
            FROM medicines m
            LEFT JOIN medicine_equivalents me ON me.medicine_id = {id} AND me.equivalent_id = m.id
            LEFT JOIN medicine_equivalents me2 ON me2.equivalent_id = {id} AND me2.medicine_id = m.id
            WHERE m.id <> {id}
              AND m.is_active
              AND (me.medicine_id IS NOT NULL OR me2.medicine_id IS NOT NULL
                   OR (m.generic_name IS NOT NULL AND m.generic_name = (SELECT generic_name FROM source)))
            ORDER BY "OnHand" DESC, m.name_ar
            LIMIT 50
            """).ToListAsync(cancellationToken);

        return Ok(new { items });
    }

    private sealed record BatchRecallState(Guid Id, string BatchNumber, string Status, decimal OnHand);
}

public sealed record RecallRequest(string? Reason);

public sealed record AlternativeRow(Guid Id, string Sku, string NameAr, string NameEn, decimal SellingPrice, decimal OnHand, string Source);
