using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;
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

            if (string.IsNullOrWhiteSpace(line.BatchNumber))
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                    "Every line needs the batch number printed on the pack.");
            }

            if (line.BonusQuantity < 0)
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The bonus quantity cannot be negative.");
            }

            var precision = line.ExpiryPrecision ?? ExpiryPrecision.Month;
            if (precision is not (ExpiryPrecision.Month or ExpiryPrecision.Day))
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                    "The expiry precision must be MONTH or DAY.");
            }

            // A batch already past its last sellable day is not stock, it is waste - and the sale path
            // refuses it anyway. Receiving it as ACTIVE only hid expired goods on the shelf.
            if (ExpiryDatePolicy.IsExpired(line.ExpiryDate, precision, CairoTime.Today))
            {
                return this.ProblemWithCode(StatusCodes.Status400BadRequest, "BATCH_EXPIRED",
                    $"Batch {line.BatchNumber.Trim()} expired on " +
                    $"{ExpiryDatePolicy.GetEffectiveLastSellableDay(line.ExpiryDate, precision):yyyy-MM-dd} " +
                    "and cannot be received as sellable stock.");
            }

            var unit = await db.Database.SqlQuery<UnitRow>($"""
                SELECT u.id AS "Id", m.name_en AS "NameEn", m.name_ar AS "NameAr"
                FROM medicine_units u
                JOIN medicines m ON m.id = u.medicine_id
                WHERE u.medicine_id = {line.ProductId} AND u.is_base_unit
                LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken);

            if (unit is null)
            {
                return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "The product does not exist or has no base unit.");
            }

            var unitId = unit.Id;

            var locationId = await ResolveLocationAsync(line.LocationCode, branchId, cancellationToken);
            prepared.Add(new PreparedLine(line, unitId, locationId, unit.NameEn));
        }

        // A receipt raised against an order is linked to it, so the order's status is the server's view
        // and not something only the screen knows.
        Guid? purchaseOrderId = null;
        if (!string.IsNullOrWhiteSpace(request.PurchaseOrderNumber))
        {
            var orderNumber = request.PurchaseOrderNumber.Trim();
            purchaseOrderId = await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM purchase_orders
                WHERE branch_id = {branchId} AND order_number = {orderNumber}
                """).FirstOrDefaultAsync(cancellationToken);

            if (purchaseOrderId == Guid.Empty)
            {
                return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No purchase order carries that number.");
            }
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        if (purchaseOrderId is not null)
        {
            // One receipt at a time per order: two tills that check outstanding against the same
            // uncommitted rows both pass and both deliver.
            await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM purchase_orders WHERE id = {purchaseOrderId.Value} FOR UPDATE
                """).SingleAsync(cancellationToken);

            // A receipt cannot deliver more than the order still has outstanding for that product.
            var openLines = await db.Database.SqlQuery<OpenOrderLine>($"""
                SELECT poi.medicine_id AS "ProductId",
                       sum(poi.quantity - coalesce(rec.received, 0))::numeric AS "Remaining"
                FROM purchase_order_items poi
                LEFT JOIN (
                    SELECT gri.purchase_order_item_id, sum(gri.quantity_received) AS received
                    FROM goods_receipt_items gri
                    JOIN goods_receipts gr ON gr.id = gri.goods_receipt_id AND gr.status = 'POSTED'
                    GROUP BY gri.purchase_order_item_id
                ) rec ON rec.purchase_order_item_id = poi.id
                WHERE poi.purchase_order_id = {purchaseOrderId.Value}
                GROUP BY poi.medicine_id
                """).ToListAsync(cancellationToken);

            // The check is per product over the whole request: two lines of four against six outstanding
            // each pass a per-line check and deliver eight. The order is locked while it is checked and
            // received so another till cannot take the same outstanding units between the two.
            var requested = request.Lines
                .GroupBy(line => line.ProductId)
                .ToDictionary(group => group.Key, group => group.Sum(line => line.Quantity));

            foreach (var (productId, quantity) in requested)
            {
                var remaining = openLines.FirstOrDefault(x => x.ProductId == productId)?.Remaining ?? 0m;
                if (quantity > remaining)
                {
                    return this.ProblemWithCode(StatusCodes.Status409Conflict, "OVER_RECEIPT",
                        $"Product {productId} has {remaining:0.###} units outstanding and {quantity:0.###} were received.");
                }
            }
        }

        var orderLines = new List<OrderLineRef>();
        if (purchaseOrderId is not null)
        {
            orderLines = await db.Database.SqlQuery<OrderLineRef>($"""
                SELECT poi.id AS "LineId", poi.medicine_id AS "ProductId",
                       (poi.quantity - coalesce(rec.received, 0))::numeric AS "Remaining"
                FROM purchase_order_items poi
                LEFT JOIN (
                    SELECT gri.purchase_order_item_id, sum(gri.quantity_received) AS received
                    FROM goods_receipt_items gri
                    JOIN goods_receipts gr ON gr.id = gri.goods_receipt_id AND gr.status = 'POSTED'
                    GROUP BY gri.purchase_order_item_id
                ) rec ON rec.purchase_order_item_id = poi.id
                WHERE poi.purchase_order_id = {purchaseOrderId.Value}
                ORDER BY poi.id
                """).ToListAsync(cancellationToken);
        }

        var receiptId = Guid.NewGuid();
        var receiptNumber = $"GRN-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO goods_receipts (id, receipt_number, purchase_order_id, supplier_id, branch_id, status, posted_at, received_by)
            VALUES ({receiptId}, {receiptNumber}, {purchaseOrderId}, {supplierId.Value}, {branchId}, 'POSTED', NOW(), {requestContext.UserId.Value})
            """, cancellationToken);

        foreach (var (line, unitId, locationId, _) in prepared)
        {
            // A line of a linked receipt points at the order line it fulfils, so received quantities and the
            // order's status come from the same rows. The largest remaining line takes it, so duplicate
            // request lines do not pile every unit on the first order line and drive it negative.
            Guid? orderLineId = null;
            var slotIndex = -1;
            for (var index = 0; index < orderLines.Count; index++)
            {
                if (orderLines[index].ProductId == line.ProductId && orderLines[index].Remaining > 0
                    && (slotIndex < 0 || orderLines[index].Remaining > orderLines[slotIndex].Remaining))
                {
                    slotIndex = index;
                }
            }

            if (slotIndex >= 0)
            {
                orderLineId = orderLines[slotIndex].LineId;
                orderLines[slotIndex] = orderLines[slotIndex] with
                {
                    Remaining = orderLines[slotIndex].Remaining - line.Quantity
                };
            }
            // A distributor's 3 + 1 is priced on the units paid for, so the free units are stock too and the cost
            // of the whole delivery is spread over everything that arrived. Without this the shelf is short by
            // the bonus and the margin on that line is wrong for as long as the batch lives.
            var received = line.Quantity + line.BonusQuantity;
            var effectiveCost = received <= 0
                ? line.UnitCost
                : Math.Round(line.Quantity * line.UnitCost / received, 4, MidpointRounding.AwayFromZero);
            var batchNumber = line.BatchNumber.Trim();

            // The same batch delivered twice is the same batch: reuse it rather than fail on the unique key.
            // INSERT ... RETURNING is not composable through SqlQuery, so write it and read the id back.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO batches (id, medicine_id, supplier_id, batch_number, expiration_date, expiry_precision,
                                     effective_unit_cost, status)
                VALUES ({Guid.NewGuid()}, {line.ProductId}, {supplierId.Value}, {batchNumber}, {line.ExpiryDate},
                        {line.ExpiryPrecision ?? "MONTH"}, {effectiveCost}, 'ACTIVE')
                ON CONFLICT (medicine_id, batch_number, expiration_date)
                DO UPDATE SET effective_unit_cost = EXCLUDED.effective_unit_cost, updated_at = NOW()
                """, cancellationToken);

            var batchId = await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM batches
                WHERE medicine_id = {line.ProductId} AND batch_number = {batchNumber} AND expiration_date = {line.ExpiryDate}
                """).SingleAsync(cancellationToken);

            // A recalled, quarantined or otherwise retired batch is not a shelf. Receiving into it put
            // recalled medicine back in sellable stock.
            var batchStatus = await db.Database.SqlQuery<string>($"""
                SELECT status AS "Value" FROM batches WHERE id = {batchId}
                """).SingleAsync(cancellationToken);
            if (batchStatus != "ACTIVE")
            {
                await transaction.RollbackAsync(cancellationToken);
                return this.ProblemWithCode(StatusCodes.Status409Conflict, "BATCH_NOT_RECEIVABLE",
                    $"Batch {batchNumber} is {batchStatus} and cannot receive stock.");
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO goods_receipt_items (goods_receipt_id, purchase_order_item_id, medicine_id, batch_id, batch_number,
                                                 expiration_date, expiry_precision, unit_id, quantity_received, bonus_quantity, unit_cost)
                VALUES ({receiptId}, {orderLineId}, {line.ProductId}, {batchId}, {batchNumber}, {line.ExpiryDate},
                        {line.ExpiryPrecision ?? "MONTH"}, {unitId}, {line.Quantity}, {line.BonusQuantity}, {line.UnitCost})
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_balances (branch_id, batch_id, location_id, on_hand, reserved)
                VALUES ({branchId}, {batchId}, {locationId}, {received}, 0)
                ON CONFLICT (branch_id, batch_id)
                DO UPDATE SET on_hand = stock_balances.on_hand + EXCLUDED.on_hand,
                              location_id = COALESCE(EXCLUDED.location_id, stock_balances.location_id),
                              updated_at = NOW(), updated_by = {requestContext.UserId.Value}
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                             reference_type, reference_id, created_by)
                VALUES ({branchId}, {batchId}, 'PURCHASE_RECEIPT', {received}, {effectiveCost}, 'GOODS_RECEIPT',
                        {receiptId}, {requestContext.UserId.Value})
                """, cancellationToken);
        }

        // The distributor's own invoice number, which used to be typed into the screen and thrown away.
        if (!string.IsNullOrWhiteSpace(request.SupplierInvoiceNumber))
        {
            var invoiceNumber = request.SupplierInvoiceNumber.Trim();
            var already = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM supplier_invoices WHERE supplier_id = {supplierId.Value} AND invoice_number = {invoiceNumber}")
                .SingleAsync(cancellationToken);

            if (already > 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return this.ProblemWithCode(StatusCodes.Status409Conflict, "DUPLICATE_INVOICE",
                    "A supplier invoice with this number is already recorded for this supplier.");
            }

            var subtotal = Math.Round(prepared.Sum(item => item.Line.Quantity * item.Line.UnitCost), 2, MidpointRounding.AwayFromZero);
            var invoiceId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO supplier_invoices (id, supplier_id, goods_receipt_id, branch_id, invoice_number, invoice_date,
                                               subtotal, discount_amount, tax_amount, total_amount, status)
                VALUES ({invoiceId}, {supplierId.Value}, {receiptId}, {branchId}, {invoiceNumber},
                        {request.SupplierInvoiceDate ?? DateOnly.FromDateTime(DateTime.UtcNow)},
                        {subtotal}, 0, 0, {subtotal}, 'UNPAID')
                """, cancellationToken);

            foreach (var (line, _, _, name) in prepared)
            {
                var lineTotal = Math.Round((line.Quantity + line.BonusQuantity) * line.UnitCost, 2, MidpointRounding.AwayFromZero);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO supplier_invoice_items (supplier_invoice_id, description, quantity, unit_cost,
                                                       discount_amount, tax_amount, line_total)
                    VALUES ({invoiceId}, {name}, {line.Quantity + line.BonusQuantity}, {line.UnitCost}, 0, 0, {lineTotal})
                    """, cancellationToken);
            }
        }

        string? purchaseOrderStatus = null;
        if (purchaseOrderId is not null)
        {
            var outstanding = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(poi.quantity - coalesce(rec.received, 0)), 0)::numeric AS "Value"
                FROM purchase_order_items poi
                LEFT JOIN (
                    SELECT gri.purchase_order_item_id, sum(gri.quantity_received) AS received
                    FROM goods_receipt_items gri
                    JOIN goods_receipts gr ON gr.id = gri.goods_receipt_id AND gr.status = 'POSTED'
                    GROUP BY gri.purchase_order_item_id
                ) rec ON rec.purchase_order_item_id = poi.id
                WHERE poi.purchase_order_id = {purchaseOrderId.Value}
                """).SingleAsync(cancellationToken);

            purchaseOrderStatus = outstanding <= 0 ? "RECEIVED" : "PARTIALLY_RECEIVED";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE purchase_orders SET status = {purchaseOrderStatus}, row_version = row_version + 1, updated_at = NOW()
                WHERE id = {purchaseOrderId.Value}
                """, cancellationToken);
        }

        // The delivery is a debt, exactly as the in-process receiving writer records it: the shelf gained
        // what the delivery is worth and the supplier is owed it. Without this the API path left the
        // supplier's balance at zero while their goods sat on the shelf.
        var delivered = Math.Round(
            prepared.Sum(item => (item.Line.Quantity + item.Line.BonusQuantity) * item.Line.UnitCost),
            2, MidpointRounding.AwayFromZero);

        if (delivered > 0m)
        {
            var supplierBalance = await db.Database.SqlQuery<decimal>($"""
                SELECT (coalesce(s.opening_balance, 0) + coalesce(sum(l.credit - l.debit), 0))::numeric AS "Value"
                FROM suppliers s
                LEFT JOIN supplier_ledger l ON l.supplier_id = s.id
                WHERE s.id = {supplierId.Value}
                GROUP BY s.opening_balance
                """).SingleAsync(cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO supplier_ledger (supplier_id, branch_id, document_type, document_id, debit, credit, balance_after)
                VALUES ({supplierId.Value}, {branchId}, 'GOODS_RECEIPT', {receiptId}, 0, {delivered},
                        {supplierBalance + delivered})
                """, cancellationToken);

            await new JournalWriter(db).PostAsync(branchId, requestContext.UserId.Value, "GOODS_RECEIPT",
                receiptId, "Goods receipt " + receiptNumber,
                [
                    new JournalLine(JournalWriter.Inventory, delivered, 0m, "Received " + receiptNumber),
                    new JournalLine(JournalWriter.AccountsPayable, 0m, delivered, "Owed to supplier")
                ], cancellationToken);
        }

        await AuditSql.WriteAsync(db, branchId, requestContext.UserId.Value, "GOODS_RECEIPT_POSTED",
            "goods_receipts", receiptId, new { receiptNumber, lineCount = prepared.Count, purchaseOrderId },
            cancellationToken);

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

        return Ok(new { id = receiptId, receiptNumber, status = "POSTED", purchaseOrderId, purchaseOrderStatus, batches });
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

    /// <summary>
    /// The shelf a delivery is put on. The stock keeper's finding: storage_locations existed but nothing ever
    /// wrote location_id, so no one could find a batch. A code the branch has not used yet is created.
    /// </summary>
    private async Task<Guid?> ResolveLocationAsync(string? locationCode, Guid branchId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(locationCode))
        {
            return null;
        }

        var code = locationCode.Trim().ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO storage_locations (id, branch_id, location_code, is_active)
            VALUES ({Guid.NewGuid()}, {branchId}, {code}, TRUE)
            ON CONFLICT (branch_id, location_code) DO UPDATE SET is_active = TRUE
            """, cancellationToken);

        return await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM storage_locations WHERE branch_id = {branchId} AND location_code = {code}
            """).SingleAsync(cancellationToken);
    }

    private sealed record PreparedLine(GoodsReceiptLineRequest Line, Guid UnitId, Guid? LocationId, string NameEn);

    internal sealed record OpenOrderLine(Guid ProductId, decimal Remaining);

    internal sealed record OrderLineRef(Guid LineId, Guid ProductId, decimal Remaining);

    private sealed record UnitRow(Guid Id, string NameEn, string NameAr);
}

public sealed record GoodsReceiptRequest(
    Guid? SupplierId,
    IReadOnlyList<GoodsReceiptLineRequest> Lines,
    string? PurchaseOrderNumber = null,
    string? SupplierInvoiceNumber = null,
    DateOnly? SupplierInvoiceDate = null);

public sealed record GoodsReceiptLineRequest(
    Guid ProductId,
    string BatchNumber,
    DateOnly ExpiryDate,
    decimal Quantity,
    decimal UnitCost,
    string? ExpiryPrecision = null,
    decimal BonusQuantity = 0m,
    string? LocationCode = null);
