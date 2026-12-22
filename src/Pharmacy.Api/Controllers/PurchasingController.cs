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
public sealed class PurchasingController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpPost("/purchase-orders")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> CreateOrder([FromBody] PurchaseOrderRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        if (request.Lines.Count == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "An order needs at least one line.");
        }

        var branchId = requestContext.BranchId.Value;
        var supplierId = await ResolveSupplierAsync(request.SupplierId, cancellationToken);
        if (supplierId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A supplier is required and none exists.");
        }

        var prepared = new List<(Guid ProductId, Guid UnitId, decimal Quantity, decimal UnitCost)>();
        foreach (var line in request.Lines)
        {
            if (line.Quantity <= 0 || line.UnitCost < 0)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Quantities must be positive and costs cannot be negative.");
            }

            var unitId = await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM medicine_units WHERE medicine_id = {line.ProductId} AND is_base_unit LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken);

            if (unitId == Guid.Empty)
            {
                return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "A line points at a product that does not exist.");
            }

            prepared.Add((line.ProductId, unitId, line.Quantity, line.UnitCost));
        }

        var orderId = Guid.NewGuid();
        var orderNumber = $"PO-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO purchase_orders (id, order_number, supplier_id, branch_id, expected_date, status, notes, created_by)
            VALUES ({orderId}, {orderNumber}, {supplierId.Value}, {branchId}, {request.ExpectedDate}, 'APPROVED',
                    {request.Notes}, {requestContext.UserId.Value})
            """, cancellationToken);

        foreach (var line in prepared)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO purchase_order_items (purchase_order_id, medicine_id, unit_id, quantity, unit_cost)
                VALUES ({orderId}, {line.ProductId}, {line.UnitId}, {line.Quantity}, {line.UnitCost})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return Ok(new
        {
            id = orderId,
            orderNumber,
            supplierId = supplierId.Value,
            status = "APPROVED",
            expectedDate = request.ExpectedDate,
            total = prepared.Sum(x => x.Quantity * x.UnitCost),
            lines = prepared.Select(x => new { productId = x.ProductId, quantity = x.Quantity, unitCost = x.UnitCost })
        });
    }

    [HttpPost("/supplier-returns")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> CreateSupplierReturn([FromBody] SupplierReturnRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        if (request.Lines.Count == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A supplier return needs at least one line.");
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A supplier return needs a reason.");
        }

        var branchId = requestContext.BranchId.Value;
        var supplierId = await ResolveSupplierAsync(request.SupplierId, cancellationToken);
        if (supplierId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A supplier is required and none exists.");
        }

        var returnType = (request.ReturnType ?? "STANDARD").Trim().ToUpperInvariant();
        if (returnType is not ("STANDARD" or "EXPIRY"))
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The return type must be STANDARD or EXPIRY.");
        }

        var prepared = new List<(Guid BatchId, decimal Quantity, decimal Credit)>();
        foreach (var line in request.Lines)
        {
            if (line.Quantity <= 0)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Every line needs a positive quantity.");
            }

            var onHand = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(on_hand), 0)::numeric AS "Value"
                FROM stock_balances WHERE batch_id = {line.BatchId} AND branch_id = {branchId}
                """).SingleAsync(cancellationToken);

            if (onHand < line.Quantity)
            {
                return this.ProblemWithCode(StatusCodes.Status409Conflict, "OUT_OF_STOCK",
                    $"The batch holds {onHand:0.###} units and {line.Quantity:0.###} were requested.");
            }

            var unitCost = await db.Database.SqlQuery<decimal>($"""
                SELECT effective_unit_cost AS "Value" FROM batches WHERE id = {line.BatchId}
                """).SingleAsync(cancellationToken);

            prepared.Add((line.BatchId, line.Quantity, Math.Round(unitCost * line.Quantity, 2, MidpointRounding.AwayFromZero)));
        }

        var returnId = Guid.NewGuid();
        var returnNumber = $"PRET-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        var totalCredit = prepared.Sum(x => x.Credit);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO purchase_returns (id, return_number, return_type, supplier_id, branch_id, reason,
                                          total_credit_amount, status, created_by)
            VALUES ({returnId}, {returnNumber}, {returnType}, {supplierId.Value}, {branchId}, {request.Reason},
                    {totalCredit}, 'POSTED', {requestContext.UserId.Value})
            """, cancellationToken);

        foreach (var line in prepared)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO purchase_return_items (purchase_return_id, batch_id, quantity, credit_amount)
                VALUES ({returnId}, {line.BatchId}, {line.Quantity}, {line.Credit})
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances SET on_hand = on_hand - {line.Quantity}, row_version = row_version + 1
                WHERE batch_id = {line.BatchId} AND branch_id = {branchId} AND on_hand >= {line.Quantity}
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {line.BatchId}, {(returnType == "EXPIRY" ? "EXPIRY_RETURN" : "PURCHASE_RETURN")},
                        {-line.Quantity}, 'SUPPLIER_RETURN', {returnId}, {request.Reason}, {requestContext.UserId.Value})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return Ok(new
        {
            id = returnId,
            returnNumber,
            returnType,
            supplierId = supplierId.Value,
            totalCredit,
            status = "POSTED",
            lines = prepared.Select(x => new { batchId = x.BatchId, quantity = x.Quantity, credit = x.Credit })
        });
    }

    private async Task<Guid?> ResolveSupplierAsync(Guid? supplierId, CancellationToken cancellationToken)
    {
        if (supplierId is not null)
        {
            var exists = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM suppliers WHERE id = {supplierId.Value} AND is_active")
                .SingleAsync(cancellationToken);
            return exists > 0 ? supplierId : null;
        }

        var fallback = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM suppliers WHERE is_active ORDER BY name LIMIT 1")
            .FirstOrDefaultAsync(cancellationToken);

        return fallback == Guid.Empty ? null : fallback;
    }
}

public sealed record PurchaseOrderRequest(Guid? SupplierId, IReadOnlyList<PurchaseOrderLine> Lines,
    DateOnly? ExpectedDate = null, string? Notes = null);

public sealed record PurchaseOrderLine(Guid ProductId, decimal Quantity, decimal UnitCost);

public sealed record SupplierReturnRequest(Guid? SupplierId, string? Reason, IReadOnlyList<SupplierReturnLine> Lines,
    string? ReturnType = null);

public sealed record SupplierReturnLine(Guid BatchId, decimal Quantity);
