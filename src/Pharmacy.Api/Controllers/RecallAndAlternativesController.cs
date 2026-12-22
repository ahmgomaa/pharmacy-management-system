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
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? "Batch recall" : request.Reason.Trim();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // The batch row is the lock: two recalls of one batch used to read the same on-hand, zero the
        // shelf twice and write two movements against a balance that only moved once.
        var batch = await db.Database.SqlQuery<BatchRecallState>($"""
            SELECT id AS "Id", batch_number AS "BatchNumber", status AS "Status",
                   effective_unit_cost AS "UnitCost"
            FROM batches WHERE id = {id}
            FOR UPDATE
            """).FirstOrDefaultAsync(cancellationToken);

        if (batch is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No batch exists with this identifier.");
        }

        if (batch.Status == "RECALLED")
        {
            await transaction.RollbackAsync(cancellationToken);
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "ALREADY_RECALLED", "This batch is already recalled.");
        }

        // Every branch's shelf, read under the same lock: a recall is about the batch, not the till it
        // was typed at. Zeroing only the caller's branch left the recalled drug in stock elsewhere.
        var balances = await db.Database.SqlQuery<BalanceRow>($"""
            SELECT branch_id AS "BranchId", on_hand AS "OnHand"
            FROM stock_balances
            WHERE batch_id = {id} AND on_hand > 0
            FOR UPDATE
            """).ToListAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE batches SET status = 'RECALLED', updated_at = NOW(), row_version = row_version + 1 WHERE id = {id}
            """, cancellationToken);

        var quarantined = 0m;
        foreach (var balance in balances)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances
                SET on_hand = 0, reserved = 0, updated_at = NOW(), row_version = row_version + 1
                WHERE batch_id = {id} AND branch_id = {balance.BranchId}
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                             reference_type, reference_id, reason, created_by)
                VALUES ({balance.BranchId}, {id}, 'QUARANTINE_IN', {-balance.OnHand}, {batch.UnitCost}, 'RECALL',
                        {id}, {reason}, {requestContext.UserId.Value})
                """, cancellationToken);

            quarantined += balance.OnHand;
        }

        await AuditSql.WriteAsync(db, branchId, requestContext.UserId.Value, "BATCH_RECALLED", "batches", id,
            new { batch.BatchNumber, quarantined, branches = balances.Select(x => x.BranchId).Distinct().Count(), reason },
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Ok(new { id, batchNumber = batch.BatchNumber, status = "RECALLED", quarantined, reason });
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
        var today = CairoTime.Today;

        var exists = await db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM medicines WHERE id = {id}")
            .SingleAsync(cancellationToken);
        if (exists == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No product exists with this identifier.");
        }

        // An alternative is only safe if it is the same medicine in the same strength and form: a syrup
        // for a tablet, or a 5 mg for a 50 mg, is not a substitute. Expired and reserved units are not
        // stock a pharmacist can hand over, so they are not counted as on-hand.
        var items = await db.Database.SqlQuery<AlternativeRow>($"""
            WITH source AS (
                SELECT id, generic_name, dosage, pharmaceutical_form, route FROM medicines WHERE id = {id}
            )
            SELECT DISTINCT m.id AS "Id", m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   m.selling_price AS "SellingPrice",
                   coalesce(m.units_per_pack, 1)::int AS "UnitsPerPack",
                   coalesce((SELECT sum(sb.on_hand - sb.reserved)
                             FROM batches b
                             JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
                             WHERE b.medicine_id = m.id AND b.status = 'ACTIVE'
                               AND pms_effective_expiry_date(b.expiration_date, b.expiry_precision) >= {today}), 0)::numeric AS "OnHand",
                   CASE WHEN me.medicine_id IS NOT NULL OR me2.medicine_id IS NOT NULL THEN 'linked' ELSE 'same generic' END AS "Source"
            FROM medicines m
            LEFT JOIN medicine_equivalents me ON me.medicine_id = {id} AND me.equivalent_id = m.id
            LEFT JOIN medicine_equivalents me2 ON me2.equivalent_id = {id} AND me2.medicine_id = m.id
            WHERE m.id <> {id}
              AND m.is_active
              AND (me.medicine_id IS NOT NULL OR me2.medicine_id IS NOT NULL
                   OR (m.generic_name IS NOT NULL
                       AND m.generic_name = (SELECT generic_name FROM source)
                       AND m.pharmaceutical_form IS NOT DISTINCT FROM (SELECT pharmaceutical_form FROM source)
                       AND m.route IS NOT DISTINCT FROM (SELECT route FROM source)
                       AND (m.dosage IS NULL OR (SELECT dosage FROM source) IS NULL
                            OR m.dosage = (SELECT dosage FROM source))))
            ORDER BY "OnHand" DESC, m.name_ar
            LIMIT 50
            """).ToListAsync(cancellationToken);

        return Ok(new { items });
    }

    private sealed record BatchRecallState(Guid Id, string BatchNumber, string Status, decimal UnitCost);

    private sealed record BalanceRow(Guid BranchId, decimal OnHand);
}

public sealed record RecallRequest(string? Reason);

public sealed record AlternativeRow(Guid Id, string Sku, string NameAr, string NameEn, decimal SellingPrice, decimal OnHand, string Source, int UnitsPerPack = 1);
