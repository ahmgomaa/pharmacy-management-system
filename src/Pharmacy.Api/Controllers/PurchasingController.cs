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

            if (!request.Draft)
            {
                var available = await OnHandAsync(line.BatchId, branchId, cancellationToken);
                if (available < line.Quantity)
                {
                    return this.ProblemWithCode(StatusCodes.Status409Conflict, "OUT_OF_STOCK",
                        $"The batch holds {available:0.###} units and {line.Quantity:0.###} were requested.");
                }
            }

            var unitCost = await db.Database.SqlQuery<decimal>($"""
                SELECT effective_unit_cost AS "Value" FROM batches WHERE id = {line.BatchId}
                """).SingleAsync(cancellationToken);

            prepared.Add((line.BatchId, line.Quantity, Math.Round(unitCost * line.Quantity, 2, MidpointRounding.AwayFromZero)));
        }

        var returnId = Guid.NewGuid();
        var returnNumber = $"PRET-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        var totalCredit = prepared.Sum(x => x.Credit);
        var status = request.Draft ? "DRAFT" : "POSTED";

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO purchase_returns (id, return_number, return_type, supplier_id, branch_id, reason,
                                          total_credit_amount, status, created_by, posted_at)
            VALUES ({returnId}, {returnNumber}, {returnType}, {supplierId.Value}, {branchId}, {request.Reason},
                    {totalCredit}, {status}, {requestContext.UserId.Value}, {PostedAtOrNull(request.Draft)})
            """, cancellationToken);

        await InsertReturnLinesAsync(returnId, prepared, cancellationToken);

        if (!request.Draft)
        {
            if (!await ApplyReturnMovementsAsync(returnId, branchId, supplierId.Value, returnType, request.Reason,
                    requestContext.UserId.Value, prepared, cancellationToken))
            {
                await transaction.RollbackAsync(cancellationToken);
                return this.ProblemWithCode(StatusCodes.Status409Conflict, "OUT_OF_STOCK",
                    "The shelf ran out while this return was being written.");
            }
        }

        await transaction.CommitAsync(cancellationToken);

        return Ok(new
        {
            id = returnId,
            returnNumber,
            returnType,
            supplierId = supplierId.Value,
            totalCredit,
            status,
            lines = prepared.Select(x => new { batchId = x.BatchId, quantity = x.Quantity, credit = x.Credit })
        });
    }

    [HttpPost("/supplier-returns/{id:guid}/post")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> PostSupplierReturn(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        var branchId = requestContext.BranchId.Value;
        var header = await LoadDraftAsync(id, branchId, cancellationToken);
        if (header is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No supplier return with that id on this branch.");
        }

        if (header.Status != "DRAFT")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "NOT_A_DRAFT",
                $"That supplier return is {header.Status} and only a draft can be posted.");
        }

        var lines = await LoadReturnLinesAsync(id, cancellationToken);
        if (lines.Count == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "INVALID_REQUEST", "That draft has no lines left to post.");
        }

        foreach (var line in lines)
        {
            var available = await OnHandAsync(line.BatchId, branchId, cancellationToken);
            if (available < line.Quantity)
            {
                return this.ProblemWithCode(StatusCodes.Status409Conflict, "OUT_OF_STOCK",
                    $"The batch holds {available:0.###} units and the draft asks for {line.Quantity:0.###}.");
            }
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Claim the draft before moving anything. The status in the WHERE clause is what makes the second of
        // two concurrent posts lose: the first has already changed it, so this updates no rows, and the count
        // says so. Without it both posts apply the movements and the supplier is credited twice.
        var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE purchase_returns SET status = 'POSTED', posted_at = NOW(), row_version = row_version + 1
            WHERE id = {id} AND branch_id = {branchId} AND status = 'DRAFT'
            """, cancellationToken);

        if (claimed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "NOT_A_DRAFT",
                "That supplier return was posted by someone else while this request was running.");
        }

        // And check the shelf again inside the transaction, holding the balance rows while it is read: the
        // check above the transaction is only a fast refusal, and the units can leave between the two.
        foreach (var line in lines)
        {
            // One row per branch and batch, locked while it is read: an aggregate cannot carry FOR UPDATE.
            var available = await db.Database.SqlQuery<decimal>($"""
                SELECT on_hand AS "Value"
                FROM stock_balances
                WHERE batch_id = {line.BatchId} AND branch_id = {branchId}
                FOR UPDATE
                """).FirstOrDefaultAsync(cancellationToken);

            if (available < line.Quantity)
            {
                await transaction.RollbackAsync(cancellationToken);
                return this.ProblemWithCode(StatusCodes.Status409Conflict, "OUT_OF_STOCK",
                    $"The batch holds {available:0.###} units and the draft asks for {line.Quantity:0.###}.");
            }
        }

        if (!await ApplyReturnMovementsAsync(id, branchId, header.SupplierId, header.ReturnType, header.Reason,
                requestContext.UserId.Value, lines, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "OUT_OF_STOCK",
                "The shelf ran out while this return was being posted.");
        }

        await transaction.CommitAsync(cancellationToken);

        return Ok(new
        {
            id,
            returnNumber = header.Number,
            returnType = header.ReturnType,
            supplierId = header.SupplierId,
            totalCredit = lines.Sum(x => x.Credit),
            status = "POSTED",
            lines = lines.Select(x => new { batchId = x.BatchId, quantity = x.Quantity, credit = x.Credit })
        });
    }

    [HttpPut("/supplier-returns/{id:guid}")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> UpdateSupplierReturn(Guid id, [FromBody] SupplierReturnDraftUpdate request, CancellationToken cancellationToken)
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
        var header = await LoadDraftAsync(id, branchId, cancellationToken);
        if (header is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No supplier return with that id on this branch.");
        }

        if (header.Status != "DRAFT")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "NOT_A_DRAFT",
                $"That supplier return is {header.Status} and only a draft can be edited.");
        }

        var prepared = new List<(Guid BatchId, decimal Quantity, decimal Credit)>();
        foreach (var line in request.Lines)
        {
            if (line.Quantity <= 0)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Every line needs a positive quantity.");
            }

            var unitCost = await db.Database.SqlQuery<decimal>($"""
                SELECT effective_unit_cost AS "Value" FROM batches WHERE id = {line.BatchId}
                """).SingleAsync(cancellationToken);

            prepared.Add((line.BatchId, line.Quantity, Math.Round(unitCost * line.Quantity, 2, MidpointRounding.AwayFromZero)));
        }

        var totalCredit = prepared.Sum(x => x.Credit);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM purchase_return_items WHERE purchase_return_id = {id}
            """, cancellationToken);

        await InsertReturnLinesAsync(id, prepared, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE purchase_returns SET reason = {request.Reason}, total_credit_amount = {totalCredit},
                                        row_version = row_version + 1
            WHERE id = {id} AND branch_id = {branchId} AND status = 'DRAFT'
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Ok(new
        {
            id,
            returnNumber = header.Number,
            returnType = header.ReturnType,
            supplierId = header.SupplierId,
            totalCredit,
            status = "DRAFT",
            lines = prepared.Select(x => new { batchId = x.BatchId, quantity = x.Quantity, credit = x.Credit })
        });
    }

    [HttpDelete("/supplier-returns/{id:guid}")]
    [RequirePermission("purchases.create")]
    public async Task<IActionResult> DeleteSupplierReturn(Guid id, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        var branchId = requestContext.BranchId.Value;
        var header = await LoadDraftAsync(id, branchId, cancellationToken);
        if (header is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No supplier return with that id on this branch.");
        }

        if (header.Status != "DRAFT")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "NOT_A_DRAFT",
                $"That supplier return is {header.Status} and only a draft can be deleted.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM purchase_return_items WHERE purchase_return_id = {id}
            """, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM purchase_returns WHERE id = {id} AND branch_id = {branchId} AND status = 'DRAFT'
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Ok(new { id, deleted = true });
    }

    private static DateTime? PostedAtOrNull(bool draft) => draft ? null : DateTime.UtcNow;

    private async Task<decimal> OnHandAsync(Guid batchId, Guid branchId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(on_hand), 0)::numeric AS "Value"
            FROM stock_balances WHERE batch_id = {batchId} AND branch_id = {branchId}
            """).SingleAsync(cancellationToken);

    private async Task InsertReturnLinesAsync(Guid returnId, IReadOnlyList<(Guid BatchId, decimal Quantity, decimal Credit)> lines,
        CancellationToken cancellationToken)
    {
        foreach (var line in lines)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO purchase_return_items (purchase_return_id, batch_id, quantity, credit_amount)
                VALUES ({returnId}, {line.BatchId}, {line.Quantity}, {line.Credit})
                """, cancellationToken);
        }
    }

    /// <summary>
    /// Takes the returned units off the shelf, writes their movements, and books the credit the supplier
    /// owes us: their balance goes down and the goods come out of inventory. Returns false when the shelf
    /// no longer holds the units - the caller rolls the whole return back.
    /// </summary>
    private async Task<bool> ApplyReturnMovementsAsync(Guid returnId, Guid branchId, Guid supplierId,
        string returnType, string reason, Guid userId,
        IReadOnlyList<(Guid BatchId, decimal Quantity, decimal Credit)> lines, CancellationToken cancellationToken)
    {
        foreach (var line in lines)
        {
            // The affected count is the answer: an update that matched nothing must not be followed by a
            // movement, or the ledger says units left a shelf that never had them.
            var moved = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances SET on_hand = on_hand - {line.Quantity}, row_version = row_version + 1
                WHERE batch_id = {line.BatchId} AND branch_id = {branchId} AND on_hand >= {line.Quantity}
                """, cancellationToken);

            if (moved == 0)
            {
                return false;
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                             reference_type, reference_id, reason, created_by)
                VALUES ({branchId}, {line.BatchId}, {(returnType == "EXPIRY" ? "EXPIRY_RETURN" : "PURCHASE_RETURN")},
                        {-line.Quantity}, {Math.Round(line.Credit / line.Quantity, 4)}, 'SUPPLIER_RETURN',
                        {returnId}, {reason}, {userId})
                """, cancellationToken);
        }

        var totalCredit = lines.Sum(line => line.Credit);
        if (totalCredit > 0m)
        {
            var balance = await db.Database.SqlQuery<decimal>($"""
                SELECT (coalesce(s.opening_balance, 0) + coalesce(sum(l.credit - l.debit), 0))::numeric AS "Value"
                FROM suppliers s
                LEFT JOIN supplier_ledger l ON l.supplier_id = s.id
                WHERE s.id = {supplierId}
                GROUP BY s.opening_balance
                """).SingleAsync(cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO supplier_ledger (supplier_id, branch_id, document_type, document_id, debit, credit, balance_after)
                VALUES ({supplierId}, {branchId}, 'PURCHASE_RETURN', {returnId}, {totalCredit}, 0, {balance - totalCredit})
                """, cancellationToken);

            await new JournalWriter(db).PostAsync(branchId, userId, "SUPPLIER_RETURN", returnId,
                "Supplier return " + returnType,
                [
                    new JournalLine(JournalWriter.AccountsPayable, totalCredit, 0m, "Owed to supplier reduced"),
                    new JournalLine(JournalWriter.Inventory, 0m, totalCredit, "Goods returned")
                ], cancellationToken);
        }

        return true;
    }

    private async Task<SupplierReturnHeader?> LoadDraftAsync(Guid id, Guid branchId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<SupplierReturnHeader>($"""
            SELECT pr.return_number AS "Number", pr.return_type AS "ReturnType", pr.supplier_id AS "SupplierId",
                   pr.reason AS "Reason", pr.status AS "Status"
            FROM purchase_returns pr
            WHERE pr.id = {id} AND pr.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

    private async Task<List<(Guid BatchId, decimal Quantity, decimal Credit)>> LoadReturnLinesAsync(Guid returnId,
        CancellationToken cancellationToken)
    {
        var rows = await db.Database.SqlQuery<SupplierReturnLineRow>($"""
            SELECT pri.batch_id AS "BatchId", pri.quantity AS "Quantity", pri.credit_amount AS "Credit"
            FROM purchase_return_items pri
            WHERE pri.purchase_return_id = {returnId}
            ORDER BY pri.batch_id
            """).ToListAsync(cancellationToken);

        return rows.Select(x => (x.BatchId, x.Quantity, x.Credit)).ToList();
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
              AND ({from}::date IS NULL OR (pr.created_at AT TIME ZONE 'Africa/Cairo')::date >= {from}::date)
              AND ({to}::date IS NULL OR (pr.created_at AT TIME ZONE 'Africa/Cairo')::date <= {to}::date)
            """).SingleAsync(cancellationToken);

        var rows = await db.Database.SqlQuery<SupplierReturnRow>($"""
            SELECT pr.id AS "Id", pr.return_number AS "Number", pr.return_type AS "ReturnType",
                   pr.supplier_id AS "SupplierId", s.name AS "SupplierName", (pr.created_at AT TIME ZONE 'Africa/Cairo')::date AS "ReturnDate",
                   pr.status AS "Status", pr.total_credit_amount AS "TotalCredit"
            FROM purchase_returns pr
            JOIN suppliers s ON s.id = pr.supplier_id
            WHERE pr.branch_id = {branchId.Value}
              AND ({supplierId}::uuid IS NULL OR pr.supplier_id = {supplierId}::uuid)
              AND ({from}::date IS NULL OR (pr.created_at AT TIME ZONE 'Africa/Cairo')::date >= {from}::date)
              AND ({to}::date IS NULL OR (pr.created_at AT TIME ZONE 'Africa/Cairo')::date <= {to}::date)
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

public sealed record PurchaseOrderRequest(Guid? SupplierId, IReadOnlyList<PurchaseOrderLine> Lines,
    DateOnly? ExpectedDate = null, string? Notes = null);

public sealed record PurchaseOrderLine(Guid ProductId, decimal Quantity, decimal UnitCost);

public sealed record SupplierReturnRequest(Guid? SupplierId, string? Reason, IReadOnlyList<SupplierReturnLine> Lines,
    string? ReturnType = null, bool Draft = false);

public sealed record SupplierReturnDraftUpdate(string? Reason, IReadOnlyList<SupplierReturnLine> Lines);

public sealed record SupplierReturnLine(Guid BatchId, decimal Quantity);

public sealed record SupplierReturnHeader(string Number, string ReturnType, Guid SupplierId, string Reason, string Status);

public sealed record SupplierReturnLineRow(Guid BatchId, decimal Quantity, decimal Credit);
