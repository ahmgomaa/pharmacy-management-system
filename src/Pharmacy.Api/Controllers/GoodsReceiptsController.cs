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
public sealed class GoodsReceiptsController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpPost("/goods-receipts")]
    [RequirePermission("purchases.receive")]
    public async Task<IActionResult> Post([FromBody] GoodsReceiptRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        if (request.Lines.Count == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A receipt needs at least one line.");
        }

        var branchId = requestContext.BranchId.Value;
        var supplierId = await ResolveSupplierAsync(request.SupplierId, branchId, cancellationToken);
        if (supplierId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A supplier is required and none exists for this branch.");
        }

        var prepared = new List<PreparedLine>();
        foreach (var line in request.Lines)
        {
            if (line.Quantity <= 0)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Every line needs a positive quantity.");
            }

            if (line.UnitCost < 0)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The unit cost cannot be negative.");
            }

            var unitId = await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM medicine_units WHERE medicine_id = {line.ProductId} AND is_base_unit LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken);

            if (unitId == Guid.Empty)
            {
                return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "The product does not exist or has no base unit.");
            }

            prepared.Add(new PreparedLine(line, unitId));
        }

        var receiptId = Guid.NewGuid();
        var receiptNumber = $"GRN-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO goods_receipts (id, receipt_number, supplier_id, branch_id, status, posted_at, received_by)
            VALUES ({receiptId}, {receiptNumber}, {supplierId.Value}, {branchId}, 'POSTED', NOW(), {requestContext.UserId.Value})
            """, cancellationToken);

        foreach (var (line, unitId) in prepared)
        {
            var batchId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO batches (id, medicine_id, supplier_id, batch_number, expiration_date, expiry_precision,
                                     effective_unit_cost, status)
                VALUES ({batchId}, {line.ProductId}, {supplierId.Value}, {line.BatchNumber}, {line.ExpiryDate},
                        {line.ExpiryPrecision ?? "MONTH"}, {line.UnitCost}, 'ACTIVE')
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO goods_receipt_items (goods_receipt_id, medicine_id, batch_id, batch_number, expiration_date,
                                                 expiry_precision, unit_id, quantity_received, bonus_quantity, unit_cost)
                VALUES ({receiptId}, {line.ProductId}, {batchId}, {line.BatchNumber}, {line.ExpiryDate},
                        {line.ExpiryPrecision ?? "MONTH"}, {unitId}, {line.Quantity}, 0, {line.UnitCost})
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved)
                VALUES ({branchId}, {batchId}, {line.Quantity}, 0)
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                             reference_type, reference_id, created_by)
                VALUES ({branchId}, {batchId}, 'PURCHASE_RECEIPT', {line.Quantity}, {line.UnitCost}, 'GOODS_RECEIPT',
                        {receiptId}, {requestContext.UserId.Value})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        var batches = await db.Database.SqlQuery<BatchRow>($"""
            SELECT b.id AS "Id", b.medicine_id AS "ProductId", b.batch_number AS "BatchNumber",
                   b.expiration_date AS "ExpiryDate", b.expiry_precision AS "ExpiryPrecision", b.status AS "Status",
                   coalesce(sum(sb.on_hand), 0)::numeric AS "OnHand", b.effective_unit_cost AS "UnitCost"
            FROM batches b
            LEFT JOIN stock_balances sb ON sb.batch_id = b.id
            WHERE b.id IN (SELECT batch_id FROM goods_receipt_items WHERE goods_receipt_id = {receiptId})
            GROUP BY b.id, b.medicine_id, b.batch_number, b.expiration_date, b.expiry_precision, b.status, b.effective_unit_cost
            """).ToListAsync(cancellationToken);

        return Ok(new { id = receiptId, receiptNumber, status = "POSTED", batches });
    }

    private async Task<Guid?> ResolveSupplierAsync(Guid? supplierId, Guid branchId, CancellationToken cancellationToken)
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

    private sealed record PreparedLine(GoodsReceiptLineRequest Line, Guid UnitId);
}

public sealed record GoodsReceiptRequest(
    Guid? SupplierId,
    IReadOnlyList<GoodsReceiptLineRequest> Lines,
    string? PurchaseOrderNumber = null);

public sealed record GoodsReceiptLineRequest(
    Guid ProductId,
    string BatchNumber,
    DateOnly ExpiryDate,
    decimal Quantity,
    decimal UnitCost,
    string? ExpiryPrecision = null);
