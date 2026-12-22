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
public sealed class StockAdjustmentsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpPost("/stock-adjustments")]
    [RequirePermission("inventory.adjust")]
    public async Task<IActionResult> Create([FromBody] StockAdjustmentRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "An adjustment needs a reason.");
        }

        if (request.Lines.Count == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "An adjustment needs at least one line.");
        }

        var branchId = requestContext.BranchId.Value;
        var prepared = new List<PreparedAdjustment>();
        var seen = new HashSet<Guid>();

        foreach (var line in request.Lines)
        {
            if (line.CountedQuantity < 0)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A counted quantity cannot be negative.");
            }

            // Two lines for one batch would each be counted against the same starting quantity and the
            // second would apply to a shelf the first already moved.
            if (!seen.Add(line.BatchId))
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                    "Each batch may appear once; combine its lines into one counted quantity.");
            }

            prepared.Add(new PreparedAdjustment(line.BatchId, line.CountedQuantity));
        }

        var adjustmentId = Guid.NewGuid();
        var adjustmentNumber = $"ADJ-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_adjustments (id, branch_id, adjustment_number, reason, status, created_by, posted_at)
            VALUES ({adjustmentId}, {branchId}, {adjustmentNumber}, {request.Reason}, 'POSTED', {requestContext.UserId.Value}, NOW())
            """, cancellationToken);

        var results = new List<AdjustmentResult>();

        foreach (var line in prepared)
        {
            // Read the shelf under its own lock: two adjustments that both read ten and count twelve and
            // eight used to leave ten, when the second count said the shelf holds eight.
            var balances = await db.Database.SqlQuery<BalanceRow>($"""
                SELECT on_hand AS "OnHand", reserved AS "Reserved"
                FROM stock_balances
                WHERE batch_id = {line.BatchId} AND branch_id = {branchId}
                FOR UPDATE
                """).ToListAsync(cancellationToken);

            var systemQuantity = balances.Sum(balance => balance.OnHand);
            var reserved = balances.Sum(balance => balance.Reserved);
            var difference = line.CountedQuantity - systemQuantity;

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_adjustment_items (adjustment_id, batch_id, system_quantity, counted_quantity)
                VALUES ({adjustmentId}, {line.BatchId}, {systemQuantity}, {line.CountedQuantity})
                """, cancellationToken);

            results.Add(new AdjustmentResult(line.BatchId, systemQuantity, line.CountedQuantity, difference));

            if (difference == 0)
            {
                continue;
            }

            if (balances.Count == 0)
            {
                // A loss with no balance row is a shortage that was never there: refuse it rather than
                // invent one. A gain creates the shelf row it needs.
                if (difference < 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return this.ProblemWithCode(StatusCodes.Status409Conflict, "NO_BALANCE",
                        "That batch has no stock record on this branch, so there is nothing to count down.");
                }

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved)
                    VALUES ({branchId}, {line.BatchId}, {difference}, 0)
                    """, cancellationToken);
            }
            else
            {
                if (line.CountedQuantity < reserved)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return this.ProblemWithCode(StatusCodes.Status409Conflict, "RESERVED_STOCK",
                        $"The counted quantity is below the {reserved:0.###} units already reserved on this batch.");
                }

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE stock_balances
                    SET on_hand = {line.CountedQuantity}, row_version = row_version + 1, updated_at = NOW(),
                        updated_by = {requestContext.UserId.Value}
                    WHERE batch_id = {line.BatchId} AND branch_id = {branchId}
                    """, cancellationToken);
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {line.BatchId}, {(difference > 0 ? "ADJUSTMENT_GAIN" : "ADJUSTMENT_LOSS")},
                        {difference}, 'STOCK_ADJUSTMENT', {adjustmentId}, {request.Reason}, {requestContext.UserId.Value})
                """, cancellationToken);
        }

        await AuditSql.WriteAsync(db, branchId, requestContext.UserId.Value, "STOCK_ADJUSTMENT_POSTED",
            "stock_adjustments", adjustmentId, new { adjustmentNumber, lines = results.Count }, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Ok(new { id = adjustmentId, adjustmentNumber, status = "POSTED", lines = results });
    }

    private sealed record PreparedAdjustment(Guid BatchId, decimal CountedQuantity);

    private sealed record BalanceRow(decimal OnHand, decimal Reserved);

    private sealed record AdjustmentResult(Guid BatchId, decimal SystemQuantity, decimal CountedQuantity, decimal Difference);
}

public sealed record StockAdjustmentRequest(string? Reason, IReadOnlyList<StockAdjustmentLine> Lines);

public sealed record StockAdjustmentLine(Guid BatchId, decimal CountedQuantity);
