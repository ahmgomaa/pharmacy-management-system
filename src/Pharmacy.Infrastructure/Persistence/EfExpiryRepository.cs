using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The expiry screen's statements, moved off ReportsController and TraceabilityController so the terminal can
/// run them without a server. The rules are the controllers' own: only an active batch appears, a quarantine
/// takes the branch's balance to zero and writes a QUARANTINE_IN movement, and a release puts back exactly
/// what the quarantines took, as a QUARANTINE_OUT movement.
/// </summary>
public sealed class EfExpiryRepository(PmsDbContext db) : IExpiryRepository
{
    public async Task<bool> BranchExistsAsync(Guid branchId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await db.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM branches WHERE id = {branchId}").SingleAsync(cancellationToken) > 0;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> CanReadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\"").SingleAsync(cancellationToken) == 1;
        }
        catch
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<ExpiryBatch>> GetAlertsAsync(Guid branchId, int days,
        CancellationToken cancellationToken = default)
    {
        var window = Math.Clamp(days, 1, 365);
        return await db.Database.SqlQuery<ExpiryBatch>($"""
            SELECT m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   m.id AS "ProductId", b.id AS "BatchId", b.batch_number AS "BatchNumber",
                   b.expiration_date AS "ExpiryDate", b.effective_unit_cost AS "UnitCost", b.status AS "Status",
                   (b.expiration_date - CURRENT_DATE) AS "DaysLeft",
                   sum(sb.on_hand)::numeric AS "OnHand", b.source_document AS "SourceDocument"
            FROM batches b
            JOIN medicines m ON m.id = b.medicine_id
            JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {branchId}
            WHERE b.status = 'ACTIVE'
              AND m.is_active
              AND sb.on_hand > 0
              AND b.expiration_date <= CURRENT_DATE + ({window}::int * INTERVAL '1 day')
            GROUP BY m.sku, m.name_ar, m.name_en, m.id, b.id, b.batch_number, b.expiration_date,
                     b.effective_unit_cost, b.status, b.source_document
            ORDER BY b.expiration_date, m.name_ar
            LIMIT 200
            """).ToListAsync(cancellationToken);
    }

    public async Task<ExpiryActionResult> QuarantineAsync(Guid batchId, Guid userId, Guid branchId, string? reason,
        CancellationToken cancellationToken = default)
    {
        // Taking a batch off the shelf is inventory.adjust, the permission the server's endpoint carried. The
        // roles table is asked here because in process nothing else carries it, and the check comes before the
        // batch is read so a refused account learns nothing about the shelf.
        if (!await InProcessPermissions.HasAsync(db, userId, InProcessPermissions.InventoryAdjust, cancellationToken))
        {
            return ExpiryActionResult.Fail("FORBIDDEN", "Quarantining a batch needs the inventory.adjust permission.",
                403);
        }

        var batch = await BlockStateAsync(batchId, branchId, cancellationToken);
        if (batch is null)
        {
            return ExpiryActionResult.Fail("NOT_FOUND", "No batch exists with this identifier.", 404);
        }

        if (batch.Status is "QUARANTINED" or "RECALLED")
        {
            return ExpiryActionResult.Fail("BATCH_BLOCKED", "This batch is already quarantined or recalled.", 409);
        }

        var why = string.IsNullOrWhiteSpace(reason) ? "Batch quarantined" : reason.Trim();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE batches SET status = 'QUARANTINED', updated_at = NOW(), row_version = row_version + 1 WHERE id = {batchId}
            """, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE package_serials SET status = 'QUARANTINED' WHERE batch_id = {batchId} AND status = 'IN_STOCK'
            """, cancellationToken);

        if (batch.OnHand > 0)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances SET on_hand = 0, row_version = row_version + 1
                WHERE batch_id = {batchId} AND branch_id = {branchId}
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {batchId}, 'QUARANTINE_IN', {-batch.OnHand}, 'QUARANTINE', {batchId}, {why},
                        {userId})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new ExpiryActionResult(true, batch.BatchNumber, batch.OnHand);
    }

    public async Task<ExpiryActionResult> ReleaseAsync(Guid batchId, Guid userId, Guid branchId, string? reason,
        CancellationToken cancellationToken = default)
    {
        // Putting a batch back on the shelf is the same permission as taking it off: both move stock.
        if (!await InProcessPermissions.HasAsync(db, userId, InProcessPermissions.InventoryAdjust, cancellationToken))
        {
            return ExpiryActionResult.Fail("FORBIDDEN", "Releasing a batch needs the inventory.adjust permission.", 403);
        }

        var batch = await BlockStateAsync(batchId, branchId, cancellationToken);
        if (batch is null)
        {
            return ExpiryActionResult.Fail("NOT_FOUND", "No batch exists with this identifier.", 404);
        }

        if (batch.Status != "QUARANTINED")
        {
            return ExpiryActionResult.Fail("NOT_QUARANTINED", "Only a quarantined batch can be released.", 409);
        }

        var removed = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(-quantity_change), 0)::numeric AS "Value"
            FROM stock_movements
            WHERE batch_id = {batchId} AND branch_id = {branchId} AND movement_type = 'QUARANTINE_IN'
            """).SingleAsync(cancellationToken);

        var why = string.IsNullOrWhiteSpace(reason) ? "Quarantine released" : reason.Trim();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE batches SET status = 'ACTIVE', updated_at = NOW(), row_version = row_version + 1 WHERE id = {batchId}
            """, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE package_serials SET status = 'IN_STOCK' WHERE batch_id = {batchId} AND status = 'QUARANTINED'
            """, cancellationToken);

        if (removed > 0)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved, updated_by)
                VALUES ({branchId}, {batchId}, {removed}, 0, {userId})
                ON CONFLICT (branch_id, batch_id) DO UPDATE
                SET on_hand = stock_balances.on_hand + EXCLUDED.on_hand,
                    row_version = stock_balances.row_version + 1,
                    updated_at = NOW(),
                    updated_by = EXCLUDED.updated_by
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {batchId}, 'QUARANTINE_OUT', {removed}, 'QUARANTINE', {batchId}, {why}, {userId})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new ExpiryActionResult(true, batch.BatchNumber, removed);
    }

    private Task<BatchBlock?> BlockStateAsync(Guid batchId, Guid branchId, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<BatchBlock>($"""
            SELECT b.id AS "Id", b.batch_number AS "BatchNumber", b.status AS "Status",
                   coalesce((SELECT sum(sb.on_hand) FROM stock_balances sb
                             WHERE sb.batch_id = b.id AND sb.branch_id = {branchId}), 0)::numeric AS "OnHand"
            FROM batches b WHERE b.id = {batchId}
            """).FirstOrDefaultAsync(cancellationToken);

    private sealed class BatchBlock
    {
        public Guid Id { get; init; }
        public string BatchNumber { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;
        public decimal OnHand { get; init; }
    }
}
