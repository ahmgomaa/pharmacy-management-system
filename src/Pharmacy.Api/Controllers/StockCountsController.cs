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
        var countId = Guid.NewGuid();
        var countNumber = $"CNT-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_counts (id, branch_id, count_number, scope_description, status, blind, snapshot_at,
                                      counted_by, created_by)
            VALUES ({countId}, {branchId}, {countNumber}, {request.Scope}, 'COUNTING', TRUE, NOW(),
                    {requestContext.UserId.Value}, {requestContext.UserId.Value})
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

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_count_items (stock_count_id, batch_id, snapshot_quantity, counted_quantity)
                VALUES ({countId}, {line.BatchId}, {snapshot}, {line.CountedQuantity})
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
        else if (countedBy is { } counterOnly && counterOnly == requestContext.UserId.Value)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "APPROVER_REQUIRED",
                "Name the approver: a count has to be approved by someone other than the person who counted it.");
        }

        var approvedBy = approverId ?? requestContext.UserId.Value;
        var branchId = requestContext.BranchId.Value;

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
                        {line.Difference.Value}, 'STOCK_COUNT', {id}, {"Stock count " + count.CountNumber},
                        {requestContext.UserId.Value})
                """, cancellationToken);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE stock_counts SET status = 'APPROVED', approved_by = {approvedBy},
                                    approved_at = NOW(), updated_at = NOW(), row_version = row_version + 1
            WHERE id = {id}
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Ok(await LoadAsync(id, cancellationToken));
    }

    [HttpGet("/stock-counts/{id:guid}")]
    [RequirePermission("inventory.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var count = await LoadAsync(id, cancellationToken);
        return count is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No stock count exists with this identifier.")
            : Ok(count);
    }

    private async Task<StockCountDetail?> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var header = await db.Database.SqlQuery<StockCountHeader>($"""
            SELECT c.id AS "Id", c.count_number AS "CountNumber", c.status AS "Status", c.scope_description AS "Scope",
                   c.created_at AS "CreatedAt"
            FROM stock_counts c WHERE c.id = {id}
            """).FirstOrDefaultAsync(cancellationToken);

        if (header is null)
        {
            return null;
        }

        var lines = await db.Database.SqlQuery<StockCountLineRow>($"""
            SELECT i.batch_id AS "BatchId", i.snapshot_quantity AS "SnapshotQuantity",
                   i.counted_quantity AS "CountedQuantity", i.difference AS "Difference"
            FROM stock_count_items i
            WHERE i.stock_count_id = {id}
            """).ToListAsync(cancellationToken);

        return new StockCountDetail(header.Id, header.CountNumber, header.Status, header.Scope, header.CreatedAt, lines);
    }
}

public sealed record StockCountRequest(IReadOnlyList<StockCountLine> Lines, string? Scope = null);

public sealed record StockCountLine(Guid BatchId, decimal CountedQuantity);

internal sealed record StockCountHeader(Guid Id, string CountNumber, string Status, string? Scope, DateTimeOffset CreatedAt);

public sealed record StockCountLineRow(Guid BatchId, decimal SnapshotQuantity, decimal? CountedQuantity, decimal? Difference);

public sealed record StockCountPostRequest(Guid? ApproverId = null);

public sealed record StockCountDetail(Guid Id, string CountNumber, string Status, string? Scope,
    DateTimeOffset CreatedAt, IReadOnlyList<StockCountLineRow> Lines);
