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

        foreach (var line in request.Lines)
        {
            if (line.CountedQuantity < 0)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A counted quantity cannot be negative.");
            }

            var onHand = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(on_hand), 0)::numeric AS "Value"
                FROM stock_balances WHERE batch_id = {line.BatchId} AND branch_id = {branchId}
                """).SingleAsync(cancellationToken);

            prepared.Add(new PreparedAdjustment(line.BatchId, onHand, line.CountedQuantity, line.CountedQuantity - onHand));
        }

        var adjustmentId = Guid.NewGuid();
        var adjustmentNumber = $"ADJ-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_adjustments (id, branch_id, adjustment_number, reason, status, created_by, posted_at)
            VALUES ({adjustmentId}, {branchId}, {adjustmentNumber}, {request.Reason}, 'POSTED', {requestContext.UserId.Value}, NOW())
            """, cancellationToken);

        foreach (var line in prepared)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_adjustment_items (adjustment_id, batch_id, system_quantity, counted_quantity)
                VALUES ({adjustmentId}, {line.BatchId}, {line.SystemQuantity}, {line.CountedQuantity})
                """, cancellationToken);

            if (line.Difference == 0)
            {
                continue;
            }

            // The movement has to land on a balance row. Writing it without one leaves the ledger saying units
            // moved and the shelf with nothing, which the reconciliation then reports as drift nobody can
            // explain. A gain on a batch this branch has never held creates the row; a loss with no row is a
            // shortage that was never there, so it is refused rather than invented.
            var balanced = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances
                SET on_hand = on_hand + {line.Difference}, row_version = row_version + 1
                WHERE batch_id = {line.BatchId} AND branch_id = {branchId}
                """, cancellationToken);

            if (balanced == 0)
            {
                if (line.Difference < 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return this.ProblemWithCode(StatusCodes.Status409Conflict, "NO_BALANCE",
                        "That batch has no stock record on this branch, so there is nothing to count down.");
                }

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved)
                    VALUES ({branchId}, {line.BatchId}, {line.Difference}, 0)
                    """, cancellationToken);
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {line.BatchId}, {(line.Difference > 0 ? "ADJUSTMENT_GAIN" : "ADJUSTMENT_LOSS")},
                        {line.Difference}, 'STOCK_ADJUSTMENT', {adjustmentId}, {request.Reason}, {requestContext.UserId.Value})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return Ok(new
        {
            id = adjustmentId,
            adjustmentNumber,
            status = "POSTED",
            lines = prepared.Select(x => new
            {
                batchId = x.BatchId,
                systemQuantity = x.SystemQuantity,
                countedQuantity = x.CountedQuantity,
                difference = x.Difference
            })
        });
    }

    private sealed record PreparedAdjustment(Guid BatchId, decimal SystemQuantity, decimal CountedQuantity, decimal Difference);
}

public sealed record StockAdjustmentRequest(string? Reason, IReadOnlyList<StockAdjustmentLine> Lines);

public sealed record StockAdjustmentLine(Guid BatchId, decimal CountedQuantity);
