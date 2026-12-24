using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The delivery write, moved off the API controller. Same statements, same order, same transaction: the
/// receipt row, then each line's batch, its stock balance and its movement, then the supplier invoice when
/// one was typed, then the order's status. Nothing about the rules changed in the move; only who runs them.
/// </summary>
public sealed class EfReceivingWriteRepository(PmsDbContext db) : IReceivingWriteRepository
{
    public async Task<GoodsReceiptWriteResult> PostAsync(GoodsReceiptWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        // The commit is the boundary. Anything thrown before it wrote nothing, and telling the person holding
        // the delivery note that it "may have been booked" sends them to check a shelf that never changed;
        // anything thrown by the commit itself may have landed, and then unknown is the honest answer. The
        // commit is the last statement in this method, so the flag is only true while it runs.
        var committing = false;
        try
        {
            return await PostInProcessAsync(request, () => committing = true, cancellationToken);
        }
        catch (Exception exception) when (!committing)
        {
            return GoodsReceiptWriteResult.Fail("NOT_SAVED",
                "The delivery was not booked. The terminal's database refused the write: "
                + exception.GetBaseException().Message, 500);
        }
        catch (Exception exception)
        {
            return GoodsReceiptWriteResult.Fail("OUTCOME_UNKNOWN",
                "The delivery may have been booked: the write reached the terminal's own database and the commit's "
                + "answer was lost. Check the receiving history before posting it again. "
                + exception.GetBaseException().Message, 500);
        }
    }

    private async Task<GoodsReceiptWriteResult> PostInProcessAsync(GoodsReceiptWriteRequest request,
        Action startingCommit, CancellationToken cancellationToken)
    {
        // A receipt puts stock on the shelf and a payable in the books. On the server this method carried
        // [RequirePermission("purchases.receive")]; the copy has to ask the roles table itself.
        if (!await InProcessPermissions.HasAsync(db, request.UserId, InProcessPermissions.PurchasesReceive,
                cancellationToken))
        {
            return GoodsReceiptWriteResult.Fail("FORBIDDEN",
                "Receiving goods needs the purchases.receive permission.", 403);
        }

        if (request.Lines.Count == 0)
        {
            return GoodsReceiptWriteResult.Fail("INVALID_REQUEST", "A receipt needs at least one line.", 400);
        }

        var branchId = request.BranchId;
        var supplierId = await ResolveSupplierAsync(request.SupplierId, cancellationToken);
        if (supplierId is null)
        {
            return GoodsReceiptWriteResult.Fail("INVALID_REQUEST",
                "A supplier is required and none exists for this branch.", 400);
        }

        var prepared = new List<PreparedLine>();
        foreach (var line in request.Lines)
        {
            if (line.Quantity <= 0)
            {
                return GoodsReceiptWriteResult.Fail("INVALID_REQUEST", "Every line needs a positive quantity.", 400);
            }

            if (line.UnitCost < 0)
            {
                return GoodsReceiptWriteResult.Fail("INVALID_REQUEST", "The unit cost cannot be negative.", 400);
            }

            if (string.IsNullOrWhiteSpace(line.BatchNumber))
            {
                return GoodsReceiptWriteResult.Fail("INVALID_REQUEST",
                    "Every line needs the batch number printed on the pack.", 400);
            }

            if (line.BonusQuantity < 0)
            {
                return GoodsReceiptWriteResult.Fail("INVALID_REQUEST", "The bonus quantity cannot be negative.", 400);
            }

            if (line.DiscountAmount < 0)
            {
                return GoodsReceiptWriteResult.Fail("INVALID_REQUEST", "A line discount cannot be negative.", 400);
            }

            if (line.DiscountAmount > line.Quantity * line.UnitCost)
            {
                return GoodsReceiptWriteResult.Fail("DISCOUNT_TOO_LARGE",
                    "A line discount cannot be more than the line is worth.", 400);
            }

            var precision = line.ExpiryPrecision ?? ExpiryPrecision.Month;
            if (precision is not (ExpiryPrecision.Month or ExpiryPrecision.Day))
            {
                return GoodsReceiptWriteResult.Fail("INVALID_REQUEST",
                    "The expiry precision must be MONTH or DAY.", 400);
            }

            // A batch past its last sellable day is waste, and the sale path refuses it anyway.
            if (ExpiryDatePolicy.IsExpired(line.ExpiryDate, precision, CairoTime.Today))
            {
                return GoodsReceiptWriteResult.Fail("BATCH_EXPIRED",
                    $"Batch {line.BatchNumber.Trim()} expired on " +
                    $"{ExpiryDatePolicy.GetEffectiveLastSellableDay(line.ExpiryDate, precision):yyyy-MM-dd} " +
                    "and cannot be received as sellable stock.", 400);
            }

            var unit = await db.Database.SqlQuery<UnitRow>($"""
                SELECT u.id AS "Id", m.name_en AS "NameEn"
                FROM medicine_units u
                JOIN medicines m ON m.id = u.medicine_id
                WHERE u.medicine_id = {line.ProductId} AND u.is_base_unit
                LIMIT 1
                """).FirstOrDefaultAsync(cancellationToken);

            if (unit is null)
            {
                return GoodsReceiptWriteResult.Fail("NOT_FOUND",
                    "The product does not exist or has no base unit.", 404);
            }

            var locationId = await ResolveLocationAsync(line.LocationCode, branchId, cancellationToken);
            prepared.Add(new PreparedLine(line, unit.Id, locationId, unit.NameEn));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        Guid? purchaseOrderId = null;
        if (!string.IsNullOrWhiteSpace(request.PurchaseOrderNumber))
        {
            var orderNumber = request.PurchaseOrderNumber.Trim();
            var found = await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM purchase_orders
                WHERE branch_id = {branchId} AND order_number = {orderNumber}
                """).FirstOrDefaultAsync(cancellationToken);

            if (found == Guid.Empty)
            {
                return GoodsReceiptWriteResult.Fail("NOT_FOUND", "No purchase order carries that number.", 404);
            }

            purchaseOrderId = found;

            // One receipt at a time per order: two tills that check outstanding against the same
            // uncommitted rows both pass and both deliver.
            await db.Database.SqlQuery<Guid>($"""
                SELECT id AS "Value" FROM purchase_orders WHERE id = {purchaseOrderId.Value} FOR UPDATE
                """).SingleAsync(cancellationToken);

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

            // Checked per product over the whole request: two lines of four against six outstanding each
            // pass a per-line check and deliver eight.
            var requested = request.Lines
                .GroupBy(line => line.ProductId)
                .ToDictionary(group => group.Key, group => group.Sum(line => line.Quantity));

            foreach (var (productId, quantity) in requested)
            {
                var remaining = openLines.FirstOrDefault(x => x.ProductId == productId)?.Remaining ?? 0m;
                if (quantity > remaining)
                {
                    return GoodsReceiptWriteResult.Fail("OVER_RECEIPT",
                        $"Product {productId} has {remaining:0.###} units outstanding and {quantity:0.###} were received.",
                        409);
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

        // What the pharmacy owes for this delivery: the paid units at their cost, less each line's discount. The
        // bonus units are stock but never money. A payable of zero means the document says the goods were free,
        // and a purchase that costs nothing is a typing mistake, so it is refused before anything is written.
        var payable = Math.Round(prepared.Sum(item =>
            item.Line.Quantity * item.Line.UnitCost - item.Line.DiscountAmount), 2, MidpointRounding.AwayFromZero);

        if (payable <= 0m)
        {
            return GoodsReceiptWriteResult.Fail("ZERO_PAYABLE",
                "The discount leaves nothing to pay for this delivery. Check the discount before posting it.", 400);
        }

        var receiptId = Guid.NewGuid();
        var receiptNumber = $"GRN-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO goods_receipts (id, receipt_number, purchase_order_id, supplier_id, branch_id, status, posted_at, received_by)
            VALUES ({receiptId}, {receiptNumber}, {purchaseOrderId}, {supplierId.Value}, {branchId}, 'POSTED', NOW(), {request.UserId})
            """, cancellationToken);

        foreach (var (line, unitId, locationId, _) in prepared)
        {
            // The largest remaining order line takes it, so duplicate request lines do not pile every
            // unit on the first order line and drive it negative.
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
            // A distributor's 3 + 1 is priced on the units paid for, so the free units are stock too and the
            // cost of the whole delivery is spread over everything that arrived.
            var received = line.Quantity + line.BonusQuantity;
            var effectiveCost = received <= 0
                ? line.UnitCost
                : Math.Round(line.Quantity * line.UnitCost / received, 4, MidpointRounding.AwayFromZero);
            var batchNumber = line.BatchNumber.Trim();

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

            // Receiving into a recalled or quarantined batch puts retired medicine back in stock.
            var batchStatus = await db.Database.SqlQuery<string>($"""
                SELECT status AS "Value" FROM batches WHERE id = {batchId}
                """).SingleAsync(cancellationToken);
            if (batchStatus != "ACTIVE")
            {
                await transaction.RollbackAsync(cancellationToken);
                return GoodsReceiptWriteResult.Fail("BATCH_NOT_RECEIVABLE",
                    $"Batch {batchNumber} is {batchStatus} and cannot receive stock.", 409);
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO goods_receipt_items (goods_receipt_id, purchase_order_item_id, medicine_id, batch_id, batch_number,
                                                 expiration_date, expiry_precision, unit_id, quantity_received, bonus_quantity, unit_cost,
                                                 discount_percent, discount_amount)
                VALUES ({receiptId}, {orderLineId}, {line.ProductId}, {batchId}, {batchNumber}, {line.ExpiryDate},
                        {line.ExpiryPrecision ?? "MONTH"}, {unitId}, {line.Quantity}, {line.BonusQuantity}, {line.UnitCost},
                        {(line.UnitCost <= 0 || line.Quantity <= 0 ? 0m : Math.Round(line.DiscountAmount / (line.Quantity * line.UnitCost) * 100m, 4, MidpointRounding.AwayFromZero))},
                        {line.DiscountAmount})
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_balances (branch_id, batch_id, location_id, on_hand, reserved)
                VALUES ({branchId}, {batchId}, {locationId}, {received}, 0)
                ON CONFLICT (branch_id, batch_id)
                DO UPDATE SET on_hand = stock_balances.on_hand + EXCLUDED.on_hand,
                              location_id = COALESCE(EXCLUDED.location_id, stock_balances.location_id),
                              updated_at = NOW(), updated_by = {request.UserId}
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                             reference_type, reference_id, created_by)
                VALUES ({branchId}, {batchId}, 'PURCHASE_RECEIPT', {received}, {effectiveCost}, 'GOODS_RECEIPT',
                        {receiptId}, {request.UserId})
                """, cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(request.SupplierInvoiceNumber))
        {
            var invoiceNumber = request.SupplierInvoiceNumber.Trim();
            var already = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM supplier_invoices WHERE supplier_id = {supplierId.Value} AND invoice_number = {invoiceNumber}")
                .SingleAsync(cancellationToken);

            if (already > 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return GoodsReceiptWriteResult.Fail("DUPLICATE_INVOICE",
                    "A supplier invoice with this number is already recorded for this supplier.", 409);
            }

            var subtotal = Math.Round(prepared.Sum(item => item.Line.Quantity * item.Line.UnitCost), 2,
                MidpointRounding.AwayFromZero);
            var discountTotal = Math.Round(prepared.Sum(item => item.Line.DiscountAmount), 2,
                MidpointRounding.AwayFromZero);

            // The prices on the supplier's invoice include the tax, so the tax is the part of the payable that
            // belongs to the tax authority, worked back out of it: net = gross / (1 + rate).
            var taxIncluded = Math.Round(prepared.Sum(item =>
            {
                var net = item.Line.Quantity * item.Line.UnitCost - item.Line.DiscountAmount;
                var rate = item.Line.TaxPercent / 100m;
                return rate <= 0m ? 0m : net - net / (1m + rate);
            }), 2, MidpointRounding.AwayFromZero);

            // What he handed the distributor, the distributor's own discount beside the ordinary one, the real
            // price he negotiated, the due date and his notes are part of the document, so they are written with
            // it. The cash itself is not posted from here: paying a supplier moves the drawer, and that is the
            // supplier payment path's job, not the delivery's.
            if (request.CashPaid < 0m)
            {
                await transaction.RollbackAsync(cancellationToken);
                return GoodsReceiptWriteResult.Fail("INVALID_REQUEST", "Cash paid cannot be negative.", 400);
            }

            if (request.CompanyDiscount < 0m)
            {
                await transaction.RollbackAsync(cancellationToken);
                return GoodsReceiptWriteResult.Fail("INVALID_REQUEST", "The company discount cannot be negative.", 400);
            }

            if (request.CashPaid > subtotal - discountTotal)
            {
                await transaction.RollbackAsync(cancellationToken);
                return GoodsReceiptWriteResult.Fail("CASH_EXCEEDS_PAYABLE",
                    "The cash paid is more than the invoice leaves to pay.", 400);
            }

            var invoiceId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO supplier_invoices (id, supplier_id, goods_receipt_id, branch_id, invoice_number, invoice_date,
                                               due_date, subtotal, discount_amount, tax_amount, total_amount, status,
                                               cash_paid, company_discount_amount, real_purchase_price, notes, entered_by)
                VALUES ({invoiceId}, {supplierId.Value}, {receiptId}, {branchId}, {invoiceNumber},
                        {request.SupplierInvoiceDate ?? DateOnly.FromDateTime(DateTime.UtcNow)},
                        {request.DueDate},
                        {subtotal}, {discountTotal}, 0, {subtotal - discountTotal}, 'UNPAID',
                        {request.CashPaid}, {request.CompanyDiscount}, {request.RealPurchasePrice},
                        {(string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim())}, {request.UserId})
                """, cancellationToken);

            foreach (var (line, _, _, name) in prepared)
            {
                var lineTotal = Math.Round((line.Quantity + line.BonusQuantity) * line.UnitCost - line.DiscountAmount, 2,
                    MidpointRounding.AwayFromZero);
                var lineTax = line.TaxPercent <= 0m
                    ? 0m
                    : Math.Round(lineTotal - lineTotal / (1m + line.TaxPercent / 100m), 2, MidpointRounding.AwayFromZero);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO supplier_invoice_items (supplier_invoice_id, description, quantity, unit_cost,
                                                       discount_amount, tax_amount, line_total)
                    VALUES ({invoiceId}, {name}, {line.Quantity + line.BonusQuantity}, {line.UnitCost},
                            {line.DiscountAmount}, {lineTax}, {lineTotal})
                    """, cancellationToken);
            }
        }

        // The delivery is a debt. Receiving used to write the invoice and nothing in the supplier's ledger, so a
        // pharmacy that owed its distributor for everything on the shelf showed a balance of zero and the supplier
        // screen was decoration. It is recorded for the delivery, not for the invoice: a number the supplier has
        // not given yet does not make the goods free.
        var delivered = payable;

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

            // The books: the shelf gained what the delivery is worth and the supplier is owed it.
            await new JournalWriter(db).PostAsync(branchId, request.UserId, "GOODS_RECEIPT", receiptId,
                "Goods receipt " + receiptNumber,
                [
                    new JournalLine(JournalWriter.Inventory, delivered, 0m, "Received " + receiptNumber),
                    new JournalLine(JournalWriter.AccountsPayable, 0m, delivered, "Owed to supplier")
                ], cancellationToken);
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

        await AuditSql.WriteAsync(db, branchId, request.UserId, "GOODS_RECEIPT_POSTED", "goods_receipts", receiptId,
            new { receiptNumber, lineCount = prepared.Count, purchaseOrderId }, cancellationToken);

        startingCommit();
        await transaction.CommitAsync(cancellationToken);

        return new GoodsReceiptWriteResult(true, receiptId, receiptNumber, "POSTED", prepared.Count,
            purchaseOrderId, purchaseOrderStatus);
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

    /// <summary>
    /// The shelf a delivery is put on. A code the branch has not used yet is created, because a stock keeper
    /// who cannot say where a batch went has lost it.
    /// </summary>
    private async Task<Guid?> ResolveLocationAsync(string? locationCode, Guid branchId,
        CancellationToken cancellationToken)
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

    private sealed record PreparedLine(GoodsReceiptWriteLine Line, Guid UnitId, Guid? LocationId, string NameEn);

    private sealed record OpenOrderLine(Guid ProductId, decimal Remaining);

    private sealed record OrderLineRef(Guid LineId, Guid ProductId, decimal Remaining);

    private sealed record UnitRow(Guid Id, string NameEn);
}
