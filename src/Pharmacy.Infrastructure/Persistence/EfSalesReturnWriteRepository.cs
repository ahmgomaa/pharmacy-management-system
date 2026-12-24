using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// The sales return, moved off SalesReturnsController. The statements are the controller's own: the return
/// header, its payment row, each line with the stock it puts back, the cash refund against the drawer, and
/// the credit ledger when the original sale was on account - all inside one transaction, so a return that
/// fails half way leaves nothing behind.
/// </summary>
public sealed class EfSalesReturnWriteRepository(PmsDbContext db) : ISalesReturnWriteRepository
{
    public async Task<bool> CanReadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\"").SingleAsync(cancellationToken) == 1;
        }
        catch
        {
            return false;
        }
    }

    private static readonly string[] DrawerRefundMethods = ["CASH", "CREDIT"];
    private static readonly string[] ElectronicRefundMethods = ["INSTAPAY", "WALLET"];

    public async Task<SalesReturnSale?> FindSaleAsync(Guid branchId, string receipt,
        CancellationToken cancellationToken = default)
    {
        var sale = await db.Database.SqlQuery<SaleRow>($"""
            SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber", s.sale_date AS "SaleDate",
                   s.total_amount AS "TotalAmount", s.payment_status AS "PaymentStatus", s.status AS "Status"
            FROM sales s
            WHERE s.branch_id = {branchId} AND s.invoice_number = {receipt.Trim()}
            ORDER BY s.sale_date DESC
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        if (sale is null)
        {
            return null;
        }

        var lines = await db.Database.SqlQuery<SalesReturnSaleLine>($"""
            SELECT si.id AS "Id", si.medicine_id AS "ProductId", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   si.quantity AS "Units", si.unit_price AS "UnitPrice", si.tax_amount AS "TaxAmount",
                   si.line_total AS "LineTotal"
            FROM sale_items si
            JOIN medicines m ON m.id = si.medicine_id
            WHERE si.sale_id = {sale.Id}
            ORDER BY m.name_en
            """).ToListAsync(cancellationToken);

        var tenders = await db.Database.SqlQuery<string>($"""
            SELECT payment_method AS "Value" FROM sale_payments
            WHERE sale_id = {sale.Id}
            ORDER BY amount DESC
            """).ToListAsync(cancellationToken);

        return new SalesReturnSale(sale.Id, sale.InvoiceNumber, sale.SaleDate, sale.TotalAmount, sale.PaymentStatus,
            sale.Status, lines, tenders);
    }

    private sealed record SaleRow(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal TotalAmount,
        string PaymentStatus, string Status);

    public async Task<SalesReturnWriteResult> CreateAsync(SalesReturnWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        // A return pays money out of the drawer and puts stock back on the shelf: sales.refund on the server,
        // and now at the write, because the screen's button is not a refusal.
        if (!await InProcessPermissions.HasAsync(db, request.UserId, InProcessPermissions.SalesRefund,
                cancellationToken))
        {
            return SalesReturnWriteResult.Fail("FORBIDDEN",
                "Taking a return needs the sales.refund permission.", 403);
        }

        if (request.Lines.Count == 0)
        {
            return SalesReturnWriteResult.Fail("INVALID_REQUEST", "A return needs at least one line.", 400);
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return SalesReturnWriteResult.Fail("INVALID_REQUEST", "A return needs a reason.", 400);
        }

        // The refund goes back the way the till pays out. Card/Visa has no ledger at all; InstaPay and
        // wallet are accepted by callers that book them as bank/wallet (API and desktop), and the default
        // in-process contract keeps them refused unless explicitly allowed.
        var refundMethod = (request.RefundMethod ?? "CASH").Trim().ToUpperInvariant();
        var allowedMethods = request.AllowElectronicTenders
            ? DrawerRefundMethods.Concat(ElectronicRefundMethods).ToArray()
            : DrawerRefundMethods;
        if (!allowedMethods.Contains(refundMethod))
        {
            // The pharmacist has to be able to say this to the customer across the counter: a card refund
            // cannot be accounted for here, and the money has to come back outside the program.
            return SalesReturnWriteResult.Fail("INVALID_TENDER",
                $"{request.RefundMethod} cannot be refunded from this till. Cash, InstaPay, wallet or the customer's "
                + "account can be refunded here; a card refund has to be made outside the program.",
                400);
        }

        var branchId = request.BranchId;
        var today = CairoTime.Today;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Lock the sale header and its lines for the whole return. Without the lock two tills can both read
        // "2 units left" and both return them, which puts more stock back on the shelf than was ever sold.
        var sale = await db.Database.SqlQuery<SaleHeader>($"""
            SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber", s.cash_session_id AS "ShiftId",
                   s.register_id AS "RegisterId", s.customer_id AS "CustomerId",
                   s.total_amount AS "Total", s.subtotal AS "Subtotal", s.discount_amount AS "DiscountAmount",
                   s.tax_amount AS "TaxAmount"
            FROM sales s
            WHERE s.id = {request.SaleId} AND s.branch_id = {branchId} AND s.status = 'COMPLETED'
            FOR UPDATE
            """).FirstOrDefaultAsync(cancellationToken);

        if (sale is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SalesReturnWriteResult.Fail("NOT_FOUND",
                "No completed sale exists with this identifier.", 404);
        }

        // The refund comes out of the drawer that is open now, not the one the sale was rung up in: a customer
        // can bring something back the next day, and booking the cash into a closed shift leaves the till that
        // actually paid it out over at close and the closed one wrong for ever. Prefer the sale's own register
        // and the current cashier when the branch has more than one open shift.
        var openShift = await db.Database.SqlQuery<OpenShift>($"""
            SELECT s.id AS "Id", s.cash_container_id AS "ContainerId"
            FROM cash_sessions s
            WHERE s.branch_id = {branchId} AND s.status IN ('OPEN', 'REOPENED')
            ORDER BY (s.register_id = {sale.RegisterId}) DESC, (s.opened_by = {request.UserId}) DESC,
                     s.opened_at DESC
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        if (openShift is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SalesReturnWriteResult.Fail("NO_OPEN_SHIFT",
                "A refund has to come out of an open shift. Open the drawer first, then take the return.", 409);
        }

        var totalLineTax = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(tax_amount), 0)::numeric AS "Value"
            FROM sale_items WHERE sale_id = {request.SaleId}
            """).SingleAsync(cancellationToken);

        var prepared = new List<PreparedReturn>();
        var claimedByLine = new Dictionary<Guid, decimal>();
        foreach (var line in request.Lines)
        {
            if (line.Quantity <= 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return SalesReturnWriteResult.Fail("INVALID_REQUEST",
                    "Every return line needs a positive quantity.", 400);
            }

            var item = await db.Database.SqlQuery<SaleItemState>($"""
                SELECT si.id AS "Id", si.quantity AS "Quantity", si.line_total AS "LineTotal",
                       si.tax_amount AS "TaxAmount", si.returned_quantity AS "ReturnedQuantity",
                       (SELECT sb.batch_id FROM sale_item_batches sb
                        WHERE sb.sale_item_id = si.id ORDER BY sb.quantity DESC LIMIT 1) AS "BatchId"
                FROM sale_items si
                WHERE si.id = {line.SaleLineId} AND si.sale_id = {request.SaleId}
                FOR UPDATE OF si
                """).FirstOrDefaultAsync(cancellationToken);

            if (item is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return SalesReturnWriteResult.Fail("NOT_FOUND",
                    "A return line points at an item that is not on this sale.", 404);
            }

            if (item.BatchId is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return SalesReturnWriteResult.Fail("INVALID_REQUEST",
                    "This sale line has no batch to return to.", 400);
            }

            claimedByLine.TryGetValue(item.Id, out var alreadyClaimed);
            var remaining = item.Quantity - item.ReturnedQuantity - alreadyClaimed;
            if (line.Quantity > remaining)
            {
                await transaction.RollbackAsync(cancellationToken);
                return SalesReturnWriteResult.Fail("RETURN_EXCEEDS_SOLD",
                    $"Only {Math.Max(remaining, 0):0.###} units of this line can still be returned.", 409);
            }

            if (line.Restockable)
            {
                var batch = await db.Database.SqlQuery<BatchState>($"""
                    SELECT status AS "Status", expiration_date AS "ExpiryDate", expiry_precision AS "Precision"
                    FROM batches WHERE id = {item.BatchId.Value}
                    """).SingleAsync(cancellationToken);
                var sellableUntil = ExpiryDatePolicy.GetEffectiveLastSellableDay(batch.ExpiryDate, batch.Precision);
                if (batch.Status != "ACTIVE" || sellableUntil < today)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return SalesReturnWriteResult.Fail("BATCH_NOT_RESTOCKABLE",
                        "This batch is recalled, quarantined or expired and cannot go back on the shelf. Mark the line as not restockable.",
                        409);
                }
            }

            // Refund what was actually paid for these units. The line total is tax inclusive and net of the
            // line's own discount, but not of the invoice-level discount, so apportion that discount across the
            // lines by their net share of the subtotal - otherwise a discounted invoice refunds more than the
            // customer handed over, and the drawer is short by the difference every time. A discounted invoice
            // also charged VAT on the discounted base, so the line's tax is scaled by the sale's effective tax.
            var netTotal = item.LineTotal - item.TaxAmount;
            var lineDiscount = sale.Subtotal > 0m
                ? Math.Round(sale.DiscountAmount * netTotal / sale.Subtotal, 2, MidpointRounding.AwayFromZero)
                : 0m;
            var units = item.Quantity > 0m ? item.Quantity : 1m;
            var effectiveLineTax = totalLineTax > 0m
                ? Math.Round(sale.TaxAmount * item.TaxAmount / totalLineTax, 2, MidpointRounding.AwayFromZero)
                : 0m;

            var refundNet = Math.Round((netTotal - lineDiscount) / units * line.Quantity, 2, MidpointRounding.AwayFromZero);
            var tax = Math.Round(effectiveLineTax / units * line.Quantity, 2, MidpointRounding.AwayFromZero);
            var discountReversed = Math.Round(lineDiscount / units * line.Quantity, 2, MidpointRounding.AwayFromZero);

            var unitCost = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(unit_cost * quantity) / NULLIF(sum(quantity), 0), 0)::numeric AS "Value"
                FROM sale_item_batches WHERE sale_item_id = {item.Id} AND batch_id = {item.BatchId.Value}
                """).SingleAsync(cancellationToken);

            claimedByLine[item.Id] = alreadyClaimed + line.Quantity;
            prepared.Add(new PreparedReturn(item.Id, item.BatchId.Value, line.Quantity, refundNet + tax, tax,
                discountReversed, line.Restockable, unitCost));
        }

        var totalRefund = prepared.Sum(x => x.Refund);

        // How much of the original sale went on the customer's account. A cash refund against a credit sale
        // only pays out the part that was actually paid in cash; the rest has to reduce the receivable - paying
        // both is paying the customer twice.
        var creditPaid = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount), 0)::numeric AS "Value"
            FROM sale_payments WHERE sale_id = {request.SaleId} AND payment_method = 'CREDIT'
            """).SingleAsync(cancellationToken);

        decimal creditBack;
        decimal cashOut;
        if (refundMethod == "CASH")
        {
            creditBack = Math.Min(totalRefund, creditPaid);
            cashOut = Math.Round(totalRefund - creditBack, 2, MidpointRounding.AwayFromZero);
        }
        else if (refundMethod == "CREDIT")
        {
            creditBack = totalRefund;
            cashOut = 0m;
        }
        else
        {
            creditBack = 0m;
            cashOut = 0m;
        }

        if (creditBack > 0m && sale.CustomerId is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SalesReturnWriteResult.Fail("CUSTOMER_REQUIRED",
                "A refund to the customer's account needs a customer on the original sale.", 409);
        }

        var effectiveMethod = refundMethod == "CASH" && cashOut == 0m && creditBack > 0m
            ? "CREDIT"
            : refundMethod;

        // Number the return from the branch sequence, like the sale, so the printed number has a gap-free
        // order and concurrent tills cannot collide on a random suffix.
        var periodKey = today.Year.ToString();
        var returnPrefix = "RET-" + periodKey + "-%";
        var lockKey = "SALES_RETURN-" + periodKey;

        // The number has to be unique across the program - the table carries a unique constraint on the number
        // itself, not only per branch - so it is taken from the highest number any branch has printed this year,
        // under a lock that keeps two tills from taking the same one.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_advisory_xact_lock(hashtext({lockKey}))
            """, cancellationToken);

        var sequence = await db.Database.SqlQuery<long>($"""
            SELECT (coalesce(max(nullif(regexp_replace(r.return_number, '^RET-[0-9][0-9][0-9][0-9]-', ''), '')::bigint), 0) + 1)::bigint AS "Value"
            FROM sales_returns r
            WHERE r.return_number LIKE {returnPrefix}
            """).SingleAsync(cancellationToken);

        var returnId = Guid.NewGuid();
        var returnNumber = $"RET-{today.Year}-{sequence:D6}";

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sales_returns (id, return_number, original_sale_id, branch_id, cash_session_id, reason,
                                       total_refund, status, created_by, posted_at)
            VALUES ({returnId}, {returnNumber}, {request.SaleId}, {branchId}, {openShift.Id}, {request.Reason},
                    {totalRefund}, 'POSTED', {request.UserId}, NOW())
            """, cancellationToken);

        // The day the goods came back. A return entered the morning after belongs to the day it happened, not to
        // the day somebody got round to typing it.
        if (request.ReturnDate is { } returnDay)
        {
            // The Cairo day the goods came back, at the clock time the return is being typed at - a UTC day
            // would put a return made at 23:30 in the wrong day's takings.
            var postedAt = CairoTime.StartOfDayUtc(returnDay)
                + (CairoTime.Now - CairoTime.StartOfDayUtc(CairoTime.Today));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE sales_returns SET posted_at = {postedAt} WHERE id = {returnId}
                """, cancellationToken);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sales_return_payments (sales_return_id, payment_method, amount)
            VALUES ({returnId}, {refundMethod}, {totalRefund})
            """, cancellationToken);
        if (refundMethod == "CASH")
        {
            if (cashOut > 0m)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO sales_return_payments (sales_return_id, payment_method, amount)
                    VALUES ({returnId}, 'CASH', {cashOut})
                    """, cancellationToken);
            }
            if (creditBack > 0m)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO sales_return_payments (sales_return_id, payment_method, amount)
                    VALUES ({returnId}, 'CREDIT', {creditBack})
                    """, cancellationToken);
            }
        }
        else
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sales_return_payments (sales_return_id, payment_method, amount)
                VALUES ({returnId}, {effectiveMethod}, {totalRefund})
                """, cancellationToken);
        }

        foreach (var line in prepared)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sales_return_items (sales_return_id, sale_item_id, batch_id, quantity, refund_amount,
                                                tax_reversed, discount_reversed, restockable)
                VALUES ({returnId}, {line.SaleItemId}, {line.BatchId}, {line.Quantity}, {line.Refund}, {line.Tax},
                        {line.DiscountReversed}, {line.Restockable})
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE sale_items SET returned_quantity = returned_quantity + {line.Quantity} WHERE id = {line.SaleItemId}
                """, cancellationToken);

            if (!line.Restockable)
            {
                continue;
            }

            // The stock comes back to the batch it left from. The balance is the shelf and the movement is the
            // ledger, and a return that writes one without the other is a shelf that never gets its units back.
            // Upsert the balance: a batch sold without a balance row (or one removed by a count) must still get
            // its units back rather than the UPDATE silently matching zero rows.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_balances (branch_id, batch_id, on_hand, updated_at, updated_by)
                VALUES ({branchId}, {line.BatchId}, {line.Quantity}, NOW(), {request.UserId})
                ON CONFLICT (branch_id, batch_id) DO UPDATE
                SET on_hand = stock_balances.on_hand + EXCLUDED.on_hand,
                    row_version = stock_balances.row_version + 1,
                    updated_at = NOW(),
                    updated_by = EXCLUDED.updated_by
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {line.BatchId}, 'SALES_RETURN_RESTOCK', {line.Quantity}, 'SALES_RETURN',
                        {returnId}, {request.Reason}, {request.UserId})
                """, cancellationToken);
        }

        // Cash leaves the drawer; a credit refund is a reduction of what the customer owes, not money out of the
        // till, so it must not write a cash movement at all.
        if (cashOut > 0m)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cash_movements (branch_id, cash_container_id, cash_session_id, movement_type, amount,
                                            reference_type, reference_id, description, created_by)
                VALUES ({branchId}, {openShift.ContainerId}, {openShift.Id}, 'CASH_REFUND', {-cashOut},
                        'SALES_RETURN', {returnId}, {request.Reason}, {request.UserId})
                """, cancellationToken);
        }

        // A credit sale gave the customer a receivable; the return has to take it back down. A refund paid to the
        // customer's account does the same even when the original sale was cash.
        if (creditBack > 0m && sale.CustomerId is { } customerId)
        {
            // The row is locked before the balance is read, so two tills returning at once cannot both
            // compute a balance from the same starting point.
            await db.Database.SqlQuery<Guid>($"""
                SELECT c.id AS "Value" FROM customers c WHERE c.id = {customerId} FOR UPDATE
                """).SingleAsync(cancellationToken);

            var balanceNow = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(debit - credit), 0)::numeric AS "Value"
                FROM customer_ledger WHERE customer_id = {customerId}
                """).SingleAsync(cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO customer_ledger (customer_id, branch_id, document_type, document_id, debit, credit, balance_after)
                VALUES ({customerId}, {branchId}, 'SALE_RETURN', {returnId}, 0, {creditBack}, {balanceNow - creditBack})
                """, cancellationToken);
        }

        // The books for the return: the refund leaves the drawer (and/or the customer's account), the sale and
        // its VAT come back down, and the restocked units go back onto the shelf's value at the cost they left
        // with, not today's batch cost.
        var journal = new JournalWriter(db);
        var taxReversed = prepared.Sum(line => line.Tax);
        var netReversed = totalRefund - taxReversed;

        var returnLines = new List<JournalLine>
        {
            new(JournalWriter.SalesReturns, netReversed, 0m, "Return " + returnNumber),
            new(JournalWriter.OutputVat, taxReversed, 0m, "VAT reversed on " + returnNumber)
        };

        if (creditBack > 0m)
        {
            returnLines.Add(new JournalLine(JournalWriter.AccountsReceivable, 0m, creditBack,
                "Credit on " + returnNumber));
        }

        if (cashOut > 0m)
        {
            returnLines.Add(new JournalLine(JournalWriter.Cash, 0m, cashOut, "Refund " + returnNumber));
        }

        if (refundMethod is "INSTAPAY" or "WALLET")
        {
            var refundAccount = refundMethod == "WALLET" ? JournalWriter.Wallet : JournalWriter.Bank;
            returnLines.Add(new JournalLine(refundAccount, 0m, totalRefund, "Refund " + returnNumber));
        }

        var restockedValue = prepared
            .Where(item => item.Restockable)
            .Sum(item => Math.Round(item.UnitCost * item.Quantity, 2, MidpointRounding.AwayFromZero));
        if (restockedValue > 0m)
        {
            returnLines.Add(new JournalLine(JournalWriter.Inventory, restockedValue, 0m, "Restocked " + returnNumber));
            returnLines.Add(new JournalLine(JournalWriter.CostOfGoodsSold, 0m, restockedValue, "Restocked " + returnNumber));
        }

        await journal.PostAsync(branchId, request.UserId, "SALES_RETURN", returnId, "Return " + returnNumber,
            returnLines, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audit_logs (branch_id, user_id, action, entity_name, entity_id, new_values, result)
            VALUES ({branchId}, {request.UserId}, 'SALES_RETURN_POSTED', 'SALES_RETURN', {returnId},
                    jsonb_build_object('returnNumber', {returnNumber}, 'saleId', {request.SaleId},
                                       'totalRefund', {totalRefund}, 'refundMethod', {effectiveMethod}),
                    'SUCCESS')
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return new SalesReturnWriteResult(true, returnId, returnNumber, request.SaleId, sale.InvoiceNumber,
            totalRefund, effectiveMethod, "POSTED",
            prepared.Select(line => new SalesReturnLineResult(line.SaleItemId, line.Quantity, line.Refund,
                line.Restockable)).ToList());
    }

    private sealed record OpenShift(Guid Id, Guid ContainerId);

    private sealed record SaleHeader(Guid Id, string InvoiceNumber, Guid ShiftId, Guid RegisterId,
        Guid? CustomerId, decimal Total, decimal Subtotal, decimal DiscountAmount, decimal TaxAmount);

    private sealed record SaleItemState(Guid Id, decimal Quantity, decimal LineTotal, decimal TaxAmount,
        decimal ReturnedQuantity, Guid? BatchId);

    private sealed record BatchState(string Status, DateOnly ExpiryDate, string Precision);

    private sealed record PreparedReturn(Guid SaleItemId, Guid BatchId, decimal Quantity, decimal Refund,
        decimal Tax, decimal DiscountReversed, bool Restockable, decimal UnitCost);
}
