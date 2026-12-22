using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;
using Pharmacy.Contracts.Common;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

/// <summary>
/// Stock counts, with the four-eyes rule the schema asks for and no threshold: a count that found a
/// difference is never applied by the person who counted it. Posting such a count parks it in
/// PENDING_APPROVAL with the named approver, and only that approver can apply it. A count that found
/// no difference changes no stock, so it posts straight through.
/// </summary>
[ApiController]
[Authorize]
public sealed class StockCountsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpPost("/stock-counts")]
    [RequirePermission("inventory.adjust")]
    public async Task<IActionResult> Create([FromBody] StockCountRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        if (request.Lines.Count == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A count needs at least one line.");
        }

        var branchId = requestContext.BranchId.Value;

        if (request.ParentCountId is { } parentId)
        {
            var parentStatus = await db.Database
                .SqlQuery<string?>($"SELECT status AS \"Value\" FROM stock_counts WHERE id = {parentId}")
                .FirstOrDefaultAsync(cancellationToken);

            if (parentStatus is null)
            {
                return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No stock count exists with that parent identifier.");
            }

            if (parentStatus is not ("PENDING_APPROVAL" or "COUNTING"))
            {
                return this.ProblemWithCode(StatusCodes.Status409Conflict, "PARENT_NOT_OPEN",
                    "Only a count that is still open or waiting for approval can be recounted.");
            }

            var alreadyRecounted = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM stock_counts WHERE parent_count_id = {parentId}")
                .SingleAsync(cancellationToken);

            if (alreadyRecounted > 0)
            {
                return this.ProblemWithCode(StatusCodes.Status409Conflict, "ALREADY_RECOUNTED",
                    "This count already has a recount. Post that one instead of counting it again.");
            }
        }

        var countId = Guid.NewGuid();
        var countNumber = $"CNT-{CairoTime.Today:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_counts (id, branch_id, count_number, scope_description, status, blind, snapshot_at,
                                      counted_by, created_by, parent_count_id)
            VALUES ({countId}, {branchId}, {countNumber}, {request.Scope}, 'COUNTING', TRUE, NOW(),
                    {requestContext.UserId.Value}, {requestContext.UserId.Value},
                    CAST({request.ParentCountId} AS uuid))
            """, cancellationToken);

        foreach (var line in request.Lines)
        {
            if (line.CountedQuantity < 0)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A counted quantity cannot be negative.");
            }

            var snapshot = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(on_hand), 0)::numeric AS "Value"
                FROM stock_balances WHERE batch_id = {line.BatchId} AND branch_id = {branchId}
                """).SingleAsync(cancellationToken);

            var reason = string.IsNullOrWhiteSpace(line.Reason) ? null : line.Reason.Trim();
            if (reason is { Length: > 300 })
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                    "A reason cannot be longer than 300 characters.");
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_count_items (stock_count_id, batch_id, snapshot_quantity, counted_quantity, reason)
                VALUES ({countId}, {line.BatchId}, {snapshot}, {line.CountedQuantity}, {reason})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return Ok(await LoadAsync(countId, cancellationToken));
    }

    [HttpPost("/stock-counts/{id:guid}/post")]
    [RequirePermission("inventory.adjust")]
    public async Task<IActionResult> Post(Guid id, [FromBody] StockCountPostRequest? request,
        CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        var count = await LoadAsync(id, cancellationToken);
        if (count is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No stock count exists with this identifier.");
        }

        // A recount owns this count now: neither posting nor approving the original may apply its lines.
        if (await HasRecountAsync(id, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "SUPERSEDED",
                "A recount of this count exists; post or approve the recount instead so the differences are applied once.");
        }

        if (count.Status == "PENDING_APPROVAL")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "AWAITING_APPROVAL",
                "This count is waiting for its approver; approve it instead of posting it again.");
        }

        if (count.Status is not ("COUNTING" or "OPEN"))
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "COUNT_ALREADY_POSTED", "This count has already been posted.");
        }

        // Four eyes: the schema has CHECK (approved_by <> counted_by) but nothing ever wrote counted_by, so a
        // pharmacist could count and approve in the same minute and the database had no opinion. The approver
        // is named by the caller now and has to be someone other than the counter.
        var countedBy = await db.Database.SqlQuery<Guid?>($"""
            SELECT counted_by AS "Value" FROM stock_counts WHERE id = {id}
            """).SingleAsync(cancellationToken);

        var approverId = request?.ApproverId;
        if (approverId is { } named)
        {
            if (countedBy is { } counter && named == counter)
            {
                return this.ProblemWithCode(StatusCodes.Status409Conflict, "SELF_APPROVAL",
                    "A count has to be approved by someone other than the person who counted it.");
            }

            var approverExists = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM users WHERE id = {named} AND is_active")
                .SingleAsync(cancellationToken);

            if (approverExists == 0)
            {
                return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No active user exists with that identifier.");
            }
        }

        var hasVariance = count.Lines.Any(line => line.Difference is not null and not 0);

        // The approver is always named, whoever posts. Parking an unnamed variance on the counter is a dead
        // end: the counter cannot approve it (SELF_APPROVAL) and nobody else can (NOT_THE_APPROVER), so the
        // count could never be applied and the stock could never be corrected.
        if (hasVariance && approverId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "APPROVER_REQUIRED",
                "Name the approver: a count that found a difference has to be approved by someone other than the person who counted it.");
        }

        // A count that found no difference moves no stock, so it applies at once; one that did is parked
        // for the named approver, and only approving it applies the differences.
        if (hasVariance)
        {
            var parkedApprover = approverId!.Value;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_counts SET status = 'PENDING_APPROVAL', approved_by = CAST({parkedApprover} AS uuid),
                                        approved_at = NULL, updated_at = NOW(), row_version = row_version + 1
                WHERE id = {id}
                """, cancellationToken);

            return Ok(await LoadAsync(id, cancellationToken));
        }

        // Nothing moved, so nobody approved anything: the column stays empty when the counter posts their
        // own zero-difference sheet, which is also what the four-eyes CHECK on the table asks for.
        Guid? appliedBy = approverId ?? (countedBy == requestContext.UserId.Value ? null : requestContext.UserId.Value);
        await ApplyAsync(count, appliedBy, cancellationToken);
        return Ok(await LoadAsync(id, cancellationToken));
    }

    [HttpPost("/stock-counts/{id:guid}/approve")]
    [RequirePermission("inventory.approve_adjustment")]
    public async Task<IActionResult> Approve(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        var count = await LoadAsync(id, cancellationToken);
        if (count is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No stock count exists with this identifier.");
        }

        if (await HasRecountAsync(id, cancellationToken))
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "SUPERSEDED",
                "A recount of this count exists; approve the recount instead so the differences are applied once.");
        }

        if (count.Status != "PENDING_APPROVAL")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "NOT_PENDING_APPROVAL",
                "Only a count waiting for approval can be approved.");
        }

        var countedBy = await db.Database.SqlQuery<Guid?>($"""
            SELECT counted_by AS "Value" FROM stock_counts WHERE id = {id}
            """).SingleAsync(cancellationToken);

        if (countedBy is { } counter && counter == requestContext.UserId.Value)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "SELF_APPROVAL",
                "A count has to be approved by someone other than the person who counted it.");
        }

        var parkedApprover = await db.Database.SqlQuery<Guid?>($"""
            SELECT approved_by AS "Value" FROM stock_counts WHERE id = {id}
            """).SingleAsync(cancellationToken);

        if (parkedApprover is { } named && named != requestContext.UserId.Value)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "NOT_THE_APPROVER",
                "This count was posted to a named approver; only that person can approve it.");
        }

        await ApplyAsync(count, requestContext.UserId.Value, cancellationToken);

        if (count.ParentCountId is { } parentId)
        {
            // The recount decides now: the original is closed as superseded and never applies its own lines.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_counts SET status = 'CANCELLED', updated_at = NOW(), row_version = row_version + 1
                WHERE id = {parentId} AND status <> 'APPROVED'
                """, cancellationToken);
        }

        return Ok(await LoadAsync(id, cancellationToken));
    }

    [HttpGet("/stock-counts")]
    [RequirePermission("inventory.view")]
    public async Task<IActionResult> List(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] string? status,
        [FromQuery] string? scope,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        var branchId = requestContext.BranchId;
        if (branchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var wanted = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        if (wanted is not null && wanted is not ("OPEN" or "COUNTING" or "PENDING_APPROVAL" or "APPROVED" or "CANCELLED"))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                "The status must be OPEN, COUNTING, PENDING_APPROVAL, APPROVED or CANCELLED.");
        }

        var text = string.IsNullOrWhiteSpace(scope) ? null : scope.Trim();
        (page, pageSize) = PageWindow.Normalise(page, pageSize);
        var skip = (page - 1) * pageSize;

        var totalCount = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM stock_counts c
            WHERE c.branch_id = {branchId.Value}
              AND ({from}::date IS NULL OR (c.created_at AT TIME ZONE 'Africa/Cairo')::date >= {from}::date)
              AND ({to}::date IS NULL OR (c.created_at AT TIME ZONE 'Africa/Cairo')::date <= {to}::date)
              AND ({wanted}::text IS NULL OR c.status = {wanted}::text)
              AND ({text}::text IS NULL
                   OR coalesce(c.scope_description, '') ILIKE '%' || {text}::text || '%'
                   OR c.count_number ILIKE '%' || {text}::text || '%')
            """).SingleAsync(cancellationToken);

        var rows = await db.Database.SqlQuery<StockCountRow>($"""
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
            WHERE c.branch_id = {branchId.Value}
              AND ({from}::date IS NULL OR (c.created_at AT TIME ZONE 'Africa/Cairo')::date >= {from}::date)
              AND ({to}::date IS NULL OR (c.created_at AT TIME ZONE 'Africa/Cairo')::date <= {to}::date)
              AND ({wanted}::text IS NULL OR c.status = {wanted}::text)
              AND ({text}::text IS NULL
                   OR coalesce(c.scope_description, '') ILIKE '%' || {text}::text || '%'
                   OR c.count_number ILIKE '%' || {text}::text || '%')
            GROUP BY c.id, c.count_number, c.status, c.scope_description, c.created_at, c.approved_at,
                     cu.full_name, au.full_name, p.count_number
            ORDER BY c.created_at DESC
            LIMIT {pageSize} OFFSET {skip}
            """).ToListAsync(cancellationToken);

        return Ok(new PagedResult<StockCountRow>(rows, page, pageSize, totalCount));
    }

    [HttpGet("/stock-counts/{id:guid}")]
    [RequirePermission("inventory.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var count = await LoadAsync(id, cancellationToken);
        return count is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No stock count exists with this identifier.")
            : Ok(count);
    }

    /// <summary>
    /// Applies the differences of a count to the balances and the movement ledger, and marks it approved.
    /// Shared by the straight-through post and by the approver, so the two can never apply a count differently.
    /// </summary>
    private async Task ApplyAsync(StockCountDetail count, Guid? approvedBy, CancellationToken cancellationToken)
    {
        var branchId = requestContext.BranchId!.Value;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        foreach (var line in count.Lines)
        {
            if (line.Difference is null or 0)
            {
                continue;
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances SET on_hand = on_hand + {line.Difference.Value}, row_version = row_version + 1
                WHERE batch_id = {line.BatchId} AND branch_id = {branchId}
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {line.BatchId}, {(line.Difference.Value > 0 ? "ADJUSTMENT_GAIN" : "ADJUSTMENT_LOSS")},
                        {line.Difference.Value}, 'STOCK_COUNT', {count.Id}, {"Stock count " + count.CountNumber},
                        {requestContext.UserId!.Value})
                """, cancellationToken);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE stock_counts SET status = 'APPROVED', approved_by = CAST({approvedBy} AS uuid),
                                    approved_at = NOW(), updated_at = NOW(), row_version = row_version + 1
            WHERE id = {count.Id}
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
    }

    private Task<int> RecountCountAsync(Guid id, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM stock_counts WHERE parent_count_id = {id}")
            .SingleAsync(cancellationToken);

    private async Task<bool> HasRecountAsync(Guid id, CancellationToken cancellationToken) =>
        await RecountCountAsync(id, cancellationToken) > 0;

    private async Task<StockCountDetail?> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        // Branch-scoped: a count id from another branch answers as if it did not exist, so posting or
        // approving it can never move this branch's stock by another branch's sheet.
        var branchId = requestContext.BranchId;
        if (branchId is null)
        {
            return null;
        }

        var header = await db.Database.SqlQuery<StockCountHeader>($"""
            SELECT c.id AS "Id", c.count_number AS "CountNumber", c.status AS "Status", c.scope_description AS "Scope",
                   c.created_at AS "CreatedAt", c.parent_count_id AS "ParentCountId",
                   p.count_number AS "ParentCountNumber", c.counted_by AS "CountedByUserId"
            FROM stock_counts c
            LEFT JOIN stock_counts p ON p.id = c.parent_count_id
            WHERE c.id = {id} AND c.branch_id = {branchId.Value}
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
            WHERE i.stock_count_id = {id}
            """).ToListAsync(cancellationToken);

        return new StockCountDetail(header.Id, header.CountNumber, header.Status, header.Scope, header.CreatedAt,
            header.ParentCountId, header.ParentCountNumber, header.CountedByUserId, lines);
    }
}

public sealed record StockCountRequest(IReadOnlyList<StockCountLine> Lines, string? Scope = null, Guid? ParentCountId = null);

public sealed record StockCountLine(Guid BatchId, decimal CountedQuantity, string? Reason = null);

internal sealed record StockCountHeader(Guid Id, string CountNumber, string Status, string? Scope, DateTimeOffset CreatedAt,
    Guid? ParentCountId, string? ParentCountNumber, Guid? CountedByUserId);

public sealed record StockCountLineRow(Guid BatchId, decimal SnapshotQuantity, decimal? CountedQuantity, decimal? Difference,
    string? Reason, string Sku, string NameAr, string NameEn, string BatchNumber, DateOnly ExpiryDate);

public sealed record StockCountPostRequest(Guid? ApproverId = null);

public sealed record StockCountRow(Guid Id, string CountNumber, string Status, string? Scope, DateTimeOffset CreatedAt,
    DateTimeOffset? ApprovedAt, string? CountedBy, string? ApprovedBy, string? ParentCountNumber, int LineCount,
    int VarianceCount, decimal NetDifference);

public sealed record StockCountDetail(Guid Id, string CountNumber, string Status, string? Scope,
    DateTimeOffset CreatedAt, Guid? ParentCountId, string? ParentCountNumber, Guid? CountedByUserId,
    IReadOnlyList<StockCountLineRow> Lines);
