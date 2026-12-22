using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The stock count, moved off StockCountsController. The statements are the controller's own, including the
/// four-eyes rule the schema enforces: a count with a difference is parked for a named approver who is not
/// the counter, and only that approver's call applies the differences to the balances and the ledger.
/// </summary>
public sealed class EfStockCountWriteRepository(PmsDbContext db) : IStockCountWriteRepository
{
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

    public async Task<IReadOnlyList<StockCountApprover>> GetApproversAsync(CancellationToken cancellationToken = default) =>
        await db.Database.SqlQuery<StockCountApprover>($"""
            SELECT id AS "Id", username AS "Username", coalesce(full_name, username) AS "FullName"
            FROM users
            WHERE is_active AND deleted_at IS NULL
            ORDER BY full_name, username
            """).ToListAsync(cancellationToken);

    public async Task<StockCountSummaryPage> SearchAsync(Guid branchId, DateOnly? from, DateOnly? to, string? status,
        string? scope, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var wanted = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        var text = string.IsNullOrWhiteSpace(scope) ? null : scope.Trim();
        var skip = Math.Max(page - 1, 0) * Math.Max(pageSize, 1);

        var total = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM stock_counts c
            WHERE c.branch_id = {branchId}
              AND ({from}::date IS NULL OR (c.created_at AT TIME ZONE 'Africa/Cairo')::date >= {from}::date)
              AND ({to}::date IS NULL OR (c.created_at AT TIME ZONE 'Africa/Cairo')::date <= {to}::date)
              AND ({wanted}::text IS NULL OR c.status = {wanted}::text)
              AND ({text}::text IS NULL
                   OR coalesce(c.scope_description, '') ILIKE '%' || {text}::text || '%'
                   OR c.count_number ILIKE '%' || {text}::text || '%')
            """).SingleAsync(cancellationToken);

        var items = await db.Database.SqlQuery<StockCountSummary>($"""
            SELECT c.id AS "Id", c.count_number AS "CountNumber", c.status AS "Status",
                   c.scope_description AS "Scope", c.created_at AS "CreatedAt", c.approved_at AS "ApprovedAt",
                   cu.full_name AS "CountedBy", au.full_name AS "ApprovedBy",
                   p.count_number AS "ParentCountNumber",
                   count(i.id)::int AS "LineCount",
                   count(i.id) FILTER (WHERE coalesce(i.difference, 0) <> 0)::int AS "VarianceCount",
                   coalesce(sum(i.difference), 0)::numeric AS "NetDifference"
            FROM stock_counts c
            LEFT JOIN stock_count_items i ON i.stock_count_id = c.id
            LEFT JOIN users cu ON cu.id = c.counted_by
            LEFT JOIN users au ON au.id = c.approved_by
            LEFT JOIN stock_counts p ON p.id = c.parent_count_id
            WHERE c.branch_id = {branchId}
              AND ({from}::date IS NULL OR (c.created_at AT TIME ZONE 'Africa/Cairo')::date >= {from}::date)
              AND ({to}::date IS NULL OR (c.created_at AT TIME ZONE 'Africa/Cairo')::date <= {to}::date)
              AND ({wanted}::text IS NULL OR c.status = {wanted}::text)
              AND ({text}::text IS NULL
                   OR coalesce(c.scope_description, '') ILIKE '%' || {text}::text || '%'
                   OR c.count_number ILIKE '%' || {text}::text || '%')
            GROUP BY c.id, c.count_number, c.status, c.scope_description, c.created_at, c.approved_at,
                     cu.full_name, au.full_name, p.count_number
            ORDER BY c.created_at DESC
            LIMIT {Math.Max(pageSize, 1)} OFFSET {skip}
            """).ToListAsync(cancellationToken);

        return new StockCountSummaryPage(items, total);
    }

    public async Task<StockCountItemPage> SearchItemsAsync(string? term, int page, int pageSize,
        CancellationToken cancellationToken = default)
    {
        var text = string.IsNullOrWhiteSpace(term) ? null : term.Trim();
        var skip = Math.Max(page - 1, 0) * Math.Max(pageSize, 1);

        var total = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM medicines m
            WHERE m.is_active
              AND ({text}::text IS NULL
                   OR m.name_ar ILIKE '%' || {text}::text || '%'
                   OR m.name_en ILIKE '%' || {text}::text || '%'
                   OR m.sku ILIKE '%' || {text}::text || '%')
            """).SingleAsync(cancellationToken);

        var items = await db.Database.SqlQuery<StockCountItem>($"""
            SELECT m.id AS "Id", m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   m.generic_name AS "GenericName", m.pharmaceutical_form AS "PharmaceuticalForm",
                   m.route AS "Route", m.units_per_pack AS "UnitsPerPack", m.selling_price AS "SellingPrice",
                   m.prescription_required AS "PrescriptionRequired", m.controlled_class AS "ControlledClass",
                   m.is_active AS "IsActive"
            FROM medicines m
            WHERE m.is_active
              AND ({text}::text IS NULL
                   OR m.name_ar ILIKE '%' || {text}::text || '%'
                   OR m.name_en ILIKE '%' || {text}::text || '%'
                   OR m.sku ILIKE '%' || {text}::text || '%')
            ORDER BY m.name_ar
            LIMIT {Math.Max(pageSize, 1)} OFFSET {skip}
            """).ToListAsync(cancellationToken);

        return new StockCountItemPage(items, total);
    }

    public async Task<StockCountWriteResult> CreateAsync(StockCountWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Lines.Count == 0)
        {
            return StockCountWriteResult.Fail("INVALID_REQUEST", "A count needs at least one line.", 400);
        }

        var branchId = request.BranchId;

        if (request.ParentCountId is { } parentId)
        {
            var parentStatus = await db.Database
                .SqlQuery<string?>($"SELECT status AS \"Value\" FROM stock_counts WHERE id = {parentId}")
                .FirstOrDefaultAsync(cancellationToken);

            if (parentStatus is null)
            {
                return StockCountWriteResult.Fail("NOT_FOUND",
                    "No stock count exists with that parent identifier.", 404);
            }

            if (parentStatus is not ("PENDING_APPROVAL" or "COUNTING"))
            {
                return StockCountWriteResult.Fail("PARENT_NOT_OPEN",
                    "Only a count that is still open or waiting for approval can be recounted.", 409);
            }

            var alreadyRecounted = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM stock_counts WHERE parent_count_id = {parentId}")
                .SingleAsync(cancellationToken);

            if (alreadyRecounted > 0)
            {
                return StockCountWriteResult.Fail("ALREADY_RECOUNTED",
                    "This count already has a recount. Post that one instead of counting it again.", 409);
            }
        }

        var countId = Guid.NewGuid();
        var countNumber = $"CNT-{CairoTime.Today:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_counts (id, branch_id, count_number, scope_description, status, blind, snapshot_at,
                                      counted_by, created_by, parent_count_id)
            VALUES ({countId}, {branchId}, {countNumber}, {request.Scope}, 'COUNTING', TRUE, NOW(),
                    {request.UserId}, {request.UserId}, {request.ParentCountId})
            """, cancellationToken);

        var seenBatches = new HashSet<Guid>();

        foreach (var line in request.Lines)
        {
            if (line.CountedQuantity < 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return StockCountWriteResult.Fail("INVALID_REQUEST", "A counted quantity cannot be negative.", 400);
            }

            // Two lines for one batch would be applied against the same shelf twice.
            if (!seenBatches.Add(line.BatchId))
            {
                await transaction.RollbackAsync(cancellationToken);
                return StockCountWriteResult.Fail("INVALID_REQUEST",
                    "Each batch may appear once; combine its lines into one counted quantity.", 400);
            }

            var reason = string.IsNullOrWhiteSpace(line.Reason) ? null : line.Reason.Trim();
            if (reason is { Length: > 300 })
            {
                await transaction.RollbackAsync(cancellationToken);
                return StockCountWriteResult.Fail("INVALID_REQUEST",
                    "A reason cannot be longer than 300 characters.", 400);
            }

            // The snapshot is what the system said the shelf held at the moment the line was counted, so the
            // difference stays readable even after the balance moves.
            var snapshot = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(on_hand), 0)::numeric AS "Value"
                FROM stock_balances WHERE batch_id = {line.BatchId} AND branch_id = {branchId}
                """).SingleAsync(cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_count_items (stock_count_id, batch_id, snapshot_quantity, counted_quantity, reason)
                VALUES ({countId}, {line.BatchId}, {snapshot}, {line.CountedQuantity}, {reason})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return new StockCountWriteResult(true, await GetAsync(countId, cancellationToken));
    }

    public async Task<StockCountWriteResult> PostAsync(Guid countId, Guid? approverId, Guid userId, Guid branchId,
        CancellationToken cancellationToken = default)
    {
        // Posting a count with a difference moves stock. The controller asked for inventory.adjust before it
        // ran a line of this; nothing else does, so the write asks now.
        if (!await InProcessPermissions.HasAsync(db, userId, InProcessPermissions.InventoryAdjust, cancellationToken))
        {
            return StockCountWriteResult.Fail("FORBIDDEN",
                "Posting a stock count needs the inventory.adjust permission.", 403);
        }

        var count = await GetAsync(countId, cancellationToken);
        if (count is null)
        {
            return StockCountWriteResult.Fail("NOT_FOUND", "No stock count exists with this identifier.", 404);
        }

        // A recount owns this count now: neither posting nor approving the original may apply its lines.
        if (await HasRecountAsync(countId, cancellationToken))
        {
            return StockCountWriteResult.Fail("SUPERSEDED",
                "A recount of this count exists; post or approve the recount instead so the differences are applied once.",
                409);
        }

        if (count.Status == "PENDING_APPROVAL")
        {
            return StockCountWriteResult.Fail("AWAITING_APPROVAL",
                "This count is waiting for its approver; approve it instead of posting it again.", 409);
        }

        if (count.Status is not ("COUNTING" or "OPEN"))
        {
            return StockCountWriteResult.Fail("COUNT_ALREADY_POSTED", "This count has already been posted.", 409);
        }

        if (approverId is { } named)
        {
            if (count.CountedByUserId is { } counter && named == counter)
            {
                return StockCountWriteResult.Fail("SELF_APPROVAL",
                    "A count has to be approved by someone other than the person who counted it.", 409);
            }

            var approverExists = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM users WHERE id = {named} AND is_active")
                .SingleAsync(cancellationToken);

            if (approverExists == 0)
            {
                return StockCountWriteResult.Fail("NOT_FOUND", "No active user exists with that identifier.", 404);
            }
        }

        var hasVariance = count.Lines.Any(line => line.Difference is not null and not 0);

        // The approver is always named, whoever posts: an unnamed variance is a dead end the counter cannot
        // approve and nobody else can, so the stock could never be corrected.
        if (hasVariance && approverId is null)
        {
            return StockCountWriteResult.Fail("APPROVER_REQUIRED",
                "Name the approver: a count that found a difference has to be approved by someone other than the person who counted it.",
                409);
        }

        if (hasVariance)
        {
            var parked = approverId!.Value;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_counts SET status = 'PENDING_APPROVAL', approved_by = {parked},
                                        approved_at = NULL, updated_at = NOW(), row_version = row_version + 1
                WHERE id = {countId}
                """, cancellationToken);

            return new StockCountWriteResult(true, await GetAsync(countId, cancellationToken));
        }

        // Nothing moved, so nobody approved anything: the column stays empty when the counter posts their own
        // zero-difference sheet, which is what the four-eyes check on the table asks for.
        Guid? appliedBy = approverId ?? (count.CountedByUserId == userId ? null : userId);
        if (await ApplyAsync(count, appliedBy, branchId, userId, cancellationToken) is { } failure)
        {
            return failure;
        }

        return new StockCountWriteResult(true, await GetAsync(countId, cancellationToken));
    }

    public async Task<StockCountWriteResult> ApproveAsync(Guid countId, Guid userId, Guid branchId,
        CancellationToken cancellationToken = default)
    {
        // Approving applies the differences to the balances. The screen's four-eyes rule is a second lock,
        // not the permission: the approver still has to hold inventory.approve_adjustment.
        if (!await InProcessPermissions.HasAsync(db, userId, InProcessPermissions.InventoryApproveAdjustment,
                cancellationToken))
        {
            return StockCountWriteResult.Fail("FORBIDDEN",
                "Approving a stock count needs the inventory.approve_adjustment permission.", 403);
        }

        var count = await GetAsync(countId, cancellationToken);
        if (count is null)
        {
            return StockCountWriteResult.Fail("NOT_FOUND", "No stock count exists with this identifier.", 404);
        }

        if (await HasRecountAsync(countId, cancellationToken))
        {
            return StockCountWriteResult.Fail("SUPERSEDED",
                "A recount of this count exists; approve the recount instead so the differences are applied once.",
                409);
        }

        if (count.Status != "PENDING_APPROVAL")
        {
            return StockCountWriteResult.Fail("NOT_PENDING_APPROVAL",
                "Only a count waiting for approval can be approved.", 409);
        }

        if (count.CountedByUserId is { } counter && counter == userId)
        {
            return StockCountWriteResult.Fail("SELF_APPROVAL",
                "A count has to be approved by someone other than the person who counted it.", 409);
        }

        var parkedApprover = await db.Database.SqlQuery<Guid?>($"""
            SELECT approved_by AS "Value" FROM stock_counts WHERE id = {countId}
            """).SingleAsync(cancellationToken);

        if (parkedApprover is { } named && named != userId)
        {
            return StockCountWriteResult.Fail("NOT_THE_APPROVER",
                "This count was posted to a named approver; only that person can approve it.", 409);
        }

        if (await ApplyAsync(count, userId, branchId, userId, cancellationToken) is { } approveFailure)
        {
            return approveFailure;
        }

        if (count.ParentCountId is { } parentId)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_counts SET status = 'CANCELLED', updated_at = NOW(), row_version = row_version + 1
                WHERE id = {parentId} AND status <> 'APPROVED'
                """, cancellationToken);
        }

        return new StockCountWriteResult(true, await GetAsync(countId, cancellationToken));
    }

    public async Task<StockCountDetail?> GetAsync(Guid countId, CancellationToken cancellationToken = default)
    {
        var header = await db.Database.SqlQuery<StockCountHeader>($"""
            SELECT c.id AS "Id", c.count_number AS "CountNumber", c.status AS "Status", c.scope_description AS "Scope",
                   c.created_at AS "CreatedAt", c.parent_count_id AS "ParentCountId",
                   p.count_number AS "ParentCountNumber", c.counted_by AS "CountedByUserId"
            FROM stock_counts c
            LEFT JOIN stock_counts p ON p.id = c.parent_count_id
            WHERE c.id = {countId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (header is null)
        {
            return null;
        }

        var lines = await db.Database.SqlQuery<StockCountLineRow>($"""
            SELECT i.batch_id AS "BatchId", i.snapshot_quantity AS "SnapshotQuantity",
                   i.counted_quantity AS "CountedQuantity", i.difference AS "Difference", i.reason AS "Reason",
                   m.sku AS "Sku", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   b.batch_number AS "BatchNumber", b.expiration_date AS "ExpiryDate"
            FROM stock_count_items i
            JOIN batches b ON b.id = i.batch_id
            JOIN medicines m ON m.id = b.medicine_id
            WHERE i.stock_count_id = {countId}
            """).ToListAsync(cancellationToken);

        return new StockCountDetail(header.Id, header.CountNumber, header.Status, header.Scope, header.CreatedAt,
            header.ParentCountId, header.ParentCountNumber, header.CountedByUserId, lines);
    }

    /// <summary>
    /// Applies the differences to the balances and the ledger and marks the count approved. Shared by the
    /// straight-through post and by the approver, so the two can never apply a count differently.
    /// Returns the refusal, or null when the count was applied.
    /// </summary>
    private async Task<StockCountWriteResult?> ApplyAsync(StockCountDetail count, Guid? approvedBy, Guid branchId,
        Guid userId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Claim the count before moving anything. Two posts of one count used to both read its lines and
        // apply the differences twice; the status in the WHERE clause makes the second one lose.
        var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE stock_counts
            SET status = 'APPROVED', approved_by = {approvedBy}, approved_at = NOW(),
                updated_at = NOW(), row_version = row_version + 1
            WHERE id = {count.Id} AND status IN ('COUNTING', 'OPEN', 'PENDING_APPROVAL')
            """, cancellationToken);

        if (claimed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return StockCountWriteResult.Fail("COUNT_ALREADY_POSTED", "This count has already been posted.", 409);
        }

        foreach (var line in count.Lines)
        {
            if (line.Difference is null or 0)
            {
                continue;
            }

            var difference = line.Difference.Value;

            // The shelf is read under its own lock: the difference was computed against a snapshot, and
            // another sale may have moved the balance since.
            var balances = await db.Database.SqlQuery<BalanceRow>($"""
                SELECT on_hand AS "OnHand", reserved AS "Reserved"
                FROM stock_balances
                WHERE batch_id = {line.BatchId} AND branch_id = {branchId}
                FOR UPDATE
                """).ToListAsync(cancellationToken);

            var onHand = balances.Sum(balance => balance.OnHand);
            var reserved = balances.Sum(balance => balance.Reserved);

            if (onHand + difference < reserved)
            {
                await transaction.RollbackAsync(cancellationToken);
                return StockCountWriteResult.Fail("RESERVED_STOCK",
                    $"The count would leave {onHand + difference:0.###} units against {reserved:0.###} reserved.", 409);
            }

            if (balances.Count == 0)
            {
                if (difference < 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return StockCountWriteResult.Fail("NO_BALANCE",
                        "That batch has no stock record on this branch, so there is nothing to count down.", 409);
                }

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved)
                    VALUES ({branchId}, {line.BatchId}, {difference}, 0)
                    """, cancellationToken);
            }
            else
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE stock_balances
                    SET on_hand = on_hand + {difference}, row_version = row_version + 1, updated_at = NOW(),
                        updated_by = {userId}
                    WHERE batch_id = {line.BatchId} AND branch_id = {branchId}
                    """, cancellationToken);
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {line.BatchId},
                        {(difference > 0 ? "ADJUSTMENT_GAIN" : "ADJUSTMENT_LOSS")},
                        {difference}, 'STOCK_COUNT', {count.Id}, {"Stock count " + count.CountNumber},
                        {userId})
                """, cancellationToken);
        }

        await AuditSql.WriteAsync(db, branchId, userId, "STOCK_COUNT_APPLIED", "stock_counts", count.Id,
            new { count.CountNumber, approvedBy }, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    private async Task<bool> HasRecountAsync(Guid countId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM stock_counts WHERE parent_count_id = {countId}")
            .SingleAsync(cancellationToken) > 0;

    private sealed record StockCountHeader(Guid Id, string CountNumber, string Status, string? Scope,
        DateTimeOffset CreatedAt, Guid? ParentCountId, string? ParentCountNumber, Guid? CountedByUserId);

    private sealed record BalanceRow(decimal OnHand, decimal Reserved);
}
