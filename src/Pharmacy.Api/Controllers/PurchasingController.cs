using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Contracts.Common;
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

    [HttpGet("/purchase-orders")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> ListOrders(
        [FromQuery] string? status,
        [FromQuery] Guid? supplierId,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        var branchId = requestContext.BranchId;
        if (branchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        (page, pageSize) = PageWindow.Normalise(page, pageSize);
        var statusFilter = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        var skip = (page - 1) * pageSize;

        var totalCount = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM purchase_orders po
            WHERE po.branch_id = {branchId.Value}
              AND ({statusFilter}::text IS NULL OR po.status = {statusFilter}::text)
              AND ({supplierId}::uuid IS NULL OR po.supplier_id = {supplierId}::uuid)
              AND ({from}::date IS NULL OR po.order_date >= {from}::date)
              AND ({to}::date IS NULL OR po.order_date <= {to}::date)
            """).SingleAsync(cancellationToken);

        var rows = await db.Database.SqlQuery<PurchaseOrderRow>($"""
            SELECT po.id AS "Id", po.order_number AS "Number", po.supplier_id AS "SupplierId",
                   s.name AS "SupplierName", po.order_date AS "OrderDate", po.status AS "Status",
                   coalesce(t.total, 0)::numeric AS "Total", coalesce(r.received_total, 0)::numeric AS "ReceivedTotal"
            FROM purchase_orders po
            JOIN suppliers s ON s.id = po.supplier_id
            LEFT JOIN (
                SELECT poi.purchase_order_id, sum(poi.quantity * poi.unit_cost) AS total
                FROM purchase_order_items poi GROUP BY poi.purchase_order_id
            ) t ON t.purchase_order_id = po.id
            LEFT JOIN (
                SELECT poi.purchase_order_id, sum(gri.quantity_received * gri.unit_cost) AS received_total
                FROM goods_receipt_items gri
                JOIN goods_receipts gr ON gr.id = gri.goods_receipt_id AND gr.status = 'POSTED'
                JOIN purchase_order_items poi ON poi.id = gri.purchase_order_item_id
                GROUP BY poi.purchase_order_id
            ) r ON r.purchase_order_id = po.id
            WHERE po.branch_id = {branchId.Value}
              AND ({statusFilter}::text IS NULL OR po.status = {statusFilter}::text)
              AND ({supplierId}::uuid IS NULL OR po.supplier_id = {supplierId}::uuid)
              AND ({from}::date IS NULL OR po.order_date >= {from}::date)
              AND ({to}::date IS NULL OR po.order_date <= {to}::date)
            ORDER BY po.order_date DESC, po.order_number DESC
            LIMIT {pageSize} OFFSET {skip}
            """).ToListAsync(cancellationToken);

        return Ok(new PagedResult<PurchaseOrderRow>(rows, page, pageSize, totalCount));
    }

    [HttpGet("/purchase-orders/{id:guid}")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> GetOrder(Guid id, CancellationToken cancellationToken)
    {
        var branchId = requestContext.BranchId;
        if (branchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        var header = await db.Database.SqlQuery<PurchaseOrderDetailRow>($"""
            SELECT po.id AS "Id", po.order_number AS "Number", po.supplier_id AS "SupplierId", s.name AS "SupplierName",
                   po.order_date AS "OrderDate", po.expected_date AS "ExpectedDate", po.status AS "Status",
                   po.notes AS "Notes", coalesce(t.total, 0)::numeric AS "Total"
            FROM purchase_orders po
            JOIN suppliers s ON s.id = po.supplier_id
            LEFT JOIN (
                SELECT poi.purchase_order_id, sum(poi.quantity * poi.unit_cost) AS total
                FROM purchase_order_items poi GROUP BY poi.purchase_order_id
            ) t ON t.purchase_order_id = po.id
            WHERE po.id = {id} AND po.branch_id = {branchId.Value}
            """).FirstOrDefaultAsync(cancellationToken);

        if (header is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "The purchase order does not exist.");
        }

        var lines = await db.Database.SqlQuery<PurchaseOrderLineRow>($"""
            SELECT poi.id AS "LineId", poi.medicine_id AS "ProductId", m.name_en AS "ProductName",
                   poi.unit_id AS "UnitId", poi.quantity AS "Quantity", poi.unit_cost AS "UnitCost",
                   coalesce(rec.received, 0)::numeric AS "ReceivedQuantity",
                   (poi.quantity - coalesce(rec.received, 0))::numeric AS "RemainingQuantity"
            FROM purchase_order_items poi
            JOIN medicines m ON m.id = poi.medicine_id
            LEFT JOIN (
                SELECT gri.purchase_order_item_id, sum(gri.quantity_received) AS received
                FROM goods_receipt_items gri
                JOIN goods_receipts gr ON gr.id = gri.goods_receipt_id AND gr.status = 'POSTED'
                GROUP BY gri.purchase_order_item_id
            ) rec ON rec.purchase_order_item_id = poi.id
            WHERE poi.purchase_order_id = {id}
            ORDER BY m.name_en
            """).ToListAsync(cancellationToken);

        return Ok(new { order = header, lines });
    }

    [HttpPost("/purchase-orders/{id:guid}/receive")]
    [RequirePermission("purchases.receive")]
    public async Task<IActionResult> Receive(Guid id, [FromBody] ReceiveOrderRequest request, CancellationToken cancellationToken)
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

        var order = await db.Database.SqlQuery<OrderHeaderRow>($"""
            SELECT po.id AS "Id", po.supplier_id AS "SupplierId", po.status AS "Status"
            FROM purchase_orders po WHERE po.id = {id} AND po.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (order is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "The purchase order does not exist.");
        }

        if (order.Status is "CANCELLED")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "INVALID_STATE", "A cancelled order cannot be received.");
        }

        var openLines = await db.Database.SqlQuery<OpenLineRow>($"""
            SELECT poi.id AS "LineId", poi.medicine_id AS "ProductId", poi.unit_id AS "UnitId",
                   poi.quantity AS "Quantity", poi.unit_cost AS "UnitCost",
                   coalesce(rec.received, 0)::numeric AS "Received"
            FROM purchase_order_items poi
            LEFT JOIN (
                SELECT gri.purchase_order_item_id, sum(gri.quantity_received) AS received
                FROM goods_receipt_items gri
                JOIN goods_receipts gr ON gr.id = gri.goods_receipt_id AND gr.status = 'POSTED'
                GROUP BY gri.purchase_order_item_id
            ) rec ON rec.purchase_order_item_id = poi.id
            WHERE poi.purchase_order_id = {id}
            """).ToListAsync(cancellationToken);

        var prepared = new List<(OpenLineRow Line, ReceiveOrderLine Request)>();
        foreach (var line in request.Lines)
        {
            var open = openLines.FirstOrDefault(x => x.LineId == line.LineId);
            if (open is null)
            {
                return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "A receipt line does not belong to this order.");
            }

            if (line.Quantity <= 0 || line.UnitCost < 0)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Quantities must be positive and costs cannot be negative.");
            }

            var remaining = open.Quantity - open.Received;
            if (line.Quantity > remaining)
            {
                return this.ProblemWithCode(StatusCodes.Status409Conflict, "OVER_RECEIPT",
                    $"Line {line.LineId} has {remaining:0.###} units outstanding and {line.Quantity:0.###} were sent.");
            }

            prepared.Add((open, line));
        }

        var receiptId = Guid.NewGuid();
        var receiptNumber = $"GRN-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO goods_receipts (id, receipt_number, purchase_order_id, supplier_id, branch_id, status, posted_at, received_by)
            VALUES ({receiptId}, {receiptNumber}, {id}, {order.SupplierId}, {branchId}, 'POSTED', NOW(), {requestContext.UserId.Value})
            """, cancellationToken);

        foreach (var (open, line) in prepared)
        {
            var batchId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO batches (id, medicine_id, supplier_id, batch_number, expiration_date, expiry_precision,
                                     effective_unit_cost, status)
                VALUES ({batchId}, {open.ProductId}, {order.SupplierId}, {line.BatchNumber}, {line.Expiry},
                        {line.ExpiryPrecision ?? "MONTH"}, {line.UnitCost}, 'ACTIVE')
                ON CONFLICT (medicine_id, batch_number, expiration_date) DO NOTHING
                """, cancellationToken);

            var existing = await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM batches
                WHERE medicine_id = {open.ProductId} AND batch_number = {line.BatchNumber} AND expiration_date = {line.Expiry}
                """).FirstOrDefaultAsync(cancellationToken);
            if (existing != Guid.Empty)
            {
                batchId = existing;
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO goods_receipt_items (goods_receipt_id, purchase_order_item_id, medicine_id, batch_id, batch_number,
                                                 expiration_date, expiry_precision, unit_id, quantity_received, bonus_quantity, unit_cost)
                VALUES ({receiptId}, {open.LineId}, {open.ProductId}, {batchId}, {line.BatchNumber}, {line.Expiry},
                        {line.ExpiryPrecision ?? "MONTH"}, {open.UnitId}, {line.Quantity}, 0, {line.UnitCost})
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved, updated_by)
                VALUES ({branchId}, {batchId}, {line.Quantity}, 0, {requestContext.UserId.Value})
                ON CONFLICT (branch_id, batch_id) DO UPDATE
                SET on_hand = stock_balances.on_hand + EXCLUDED.on_hand,
                    row_version = stock_balances.row_version + 1,
                    updated_at = NOW(),
                    updated_by = EXCLUDED.updated_by
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                             reference_type, reference_id, created_by)
                VALUES ({branchId}, {batchId}, 'PURCHASE_RECEIPT', {line.Quantity}, {line.UnitCost}, 'GOODS_RECEIPT',
                        {receiptId}, {requestContext.UserId.Value})
                """, cancellationToken);
        }

        var outstanding = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(poi.quantity - coalesce(rec.received, 0)), 0)::numeric AS "Value"
            FROM purchase_order_items poi
            LEFT JOIN (
                SELECT gri.purchase_order_item_id, sum(gri.quantity_received) AS received
                FROM goods_receipt_items gri
                JOIN goods_receipts gr ON gr.id = gri.goods_receipt_id AND gr.status = 'POSTED'
                GROUP BY gri.purchase_order_item_id
            ) rec ON rec.purchase_order_item_id = poi.id
            WHERE poi.purchase_order_id = {id}
            """).SingleAsync(cancellationToken);

        var newStatus = outstanding <= 0 ? "RECEIVED" : "PARTIALLY_RECEIVED";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE purchase_orders SET status = {newStatus}, row_version = row_version + 1, updated_at = NOW()
            WHERE id = {id}
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Ok(new
        {
            id = receiptId,
            receiptNumber,
            purchaseOrderId = id,
            status = "POSTED",
            purchaseOrderStatus = newStatus,
            outstandingQuantity = outstanding,
            lines = prepared.Select(x => new
            {
                lineId = x.Line.LineId,
                productId = x.Line.ProductId,
                quantity = x.Request.Quantity,
                unitCost = x.Request.UnitCost
            })
        });
    }

    [HttpGet("/supplier-returns")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> ListSupplierReturns(
        [FromQuery] Guid? supplierId,
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        var branchId = requestContext.BranchId;
        if (branchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        (page, pageSize) = PageWindow.Normalise(page, pageSize);
        var skip = (page - 1) * pageSize;

        var totalCount = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM purchase_returns pr
            WHERE pr.branch_id = {branchId.Value}
              AND ({supplierId}::uuid IS NULL OR pr.supplier_id = {supplierId}::uuid)
              AND ({from}::date IS NULL OR pr.created_at::date >= {from}::date)
              AND ({to}::date IS NULL OR pr.created_at::date <= {to}::date)
            """).SingleAsync(cancellationToken);

        var rows = await db.Database.SqlQuery<SupplierReturnRow>($"""
            SELECT pr.id AS "Id", pr.return_number AS "Number", pr.return_type AS "ReturnType",
                   pr.supplier_id AS "SupplierId", s.name AS "SupplierName", pr.created_at::date AS "ReturnDate",
                   pr.status AS "Status", pr.total_credit_amount AS "TotalCredit"
            FROM purchase_returns pr
            JOIN suppliers s ON s.id = pr.supplier_id
            WHERE pr.branch_id = {branchId.Value}
              AND ({supplierId}::uuid IS NULL OR pr.supplier_id = {supplierId}::uuid)
              AND ({from}::date IS NULL OR pr.created_at::date >= {from}::date)
              AND ({to}::date IS NULL OR pr.created_at::date <= {to}::date)
            ORDER BY pr.created_at DESC
            LIMIT {pageSize} OFFSET {skip}
            """).ToListAsync(cancellationToken);

        return Ok(new PagedResult<SupplierReturnRow>(rows, page, pageSize, totalCount));
    }

    [HttpGet("/suppliers")]
    [RequirePermission("inventory.view")]
    public async Task<IActionResult> ListSuppliers(
        [FromQuery] string? q,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        (page, pageSize) = PageWindow.Normalise(page, pageSize);
        var skip = (page - 1) * pageSize;
        var term = string.IsNullOrWhiteSpace(q) ? null : $"%{q.Trim()}%";

        var totalCount = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM suppliers s
            WHERE s.is_active
              AND ({term}::text IS NULL OR s.name ILIKE {term}::text OR s.supplier_code ILIKE {term}::text)
            """).SingleAsync(cancellationToken);

        var rows = await db.Database.SqlQuery<SupplierRow>($"""
            SELECT s.id AS "Id", s.supplier_code AS "SupplierCode", s.name AS "Name", s.phone AS "Phone",
                   s.tax_number AS "TaxRegNo", s.opening_balance AS "OpeningBalance",
                   (s.opening_balance + coalesce(l.balance, 0))::numeric AS "Balance"
            FROM suppliers s
            LEFT JOIN (
                SELECT supplier_id, sum(credit - debit) AS balance FROM supplier_ledger GROUP BY supplier_id
            ) l ON l.supplier_id = s.id
            WHERE s.is_active
              AND ({term}::text IS NULL OR s.name ILIKE {term}::text OR s.supplier_code ILIKE {term}::text)
            ORDER BY s.name
            LIMIT {pageSize} OFFSET {skip}
            """).ToListAsync(cancellationToken);

        return Ok(new PagedResult<SupplierRow>(rows, page, pageSize, totalCount));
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

public sealed record ReceiveOrderRequest(IReadOnlyList<ReceiveOrderLine> Lines);

public sealed record ReceiveOrderLine(Guid LineId, string BatchNumber, DateOnly Expiry, decimal Quantity,
    decimal UnitCost, string? ExpiryPrecision = null);

public sealed record PurchaseOrderRow(Guid Id, string Number, Guid SupplierId, string SupplierName,
    DateOnly OrderDate, string Status, decimal Total, decimal ReceivedTotal);

public sealed record PurchaseOrderDetailRow(Guid Id, string Number, Guid SupplierId, string SupplierName,
    DateOnly OrderDate, DateOnly? ExpectedDate, string Status, string? Notes, decimal Total);

public sealed record PurchaseOrderLineRow(Guid LineId, Guid ProductId, string ProductName, Guid UnitId,
    decimal Quantity, decimal UnitCost, decimal ReceivedQuantity, decimal RemainingQuantity);

public sealed record SupplierReturnRow(Guid Id, string Number, string ReturnType, Guid SupplierId,
    string SupplierName, DateOnly ReturnDate, string Status, decimal TotalCredit);

public sealed record SupplierRow(Guid Id, string SupplierCode, string Name, string? Phone, string? TaxRegNo,
    decimal OpeningBalance, decimal Balance);

internal static class PageWindow
{
    public static (int Page, int PageSize) Normalise(int page, int pageSize)
    {
        if (page < 1)
        {
            page = 1;
        }

        if (pageSize < 1)
        {
            pageSize = 25;
        }

        if (pageSize > 200)
        {
            pageSize = 200;
        }

        return (page, pageSize);
    }
}

internal sealed record OrderHeaderRow(Guid Id, Guid SupplierId, string Status);

internal sealed record OpenLineRow(Guid LineId, Guid ProductId, Guid UnitId, decimal Quantity, decimal UnitCost, decimal Received);

public sealed record PurchaseOrderRequest(Guid? SupplierId, IReadOnlyList<PurchaseOrderLine> Lines,
    DateOnly? ExpectedDate = null, string? Notes = null);

public sealed record PurchaseOrderLine(Guid ProductId, decimal Quantity, decimal UnitCost);

public sealed record SupplierReturnRequest(Guid? SupplierId, string? Reason, IReadOnlyList<SupplierReturnLine> Lines,
    string? ReturnType = null);

public sealed record SupplierReturnLine(Guid BatchId, decimal Quantity);
