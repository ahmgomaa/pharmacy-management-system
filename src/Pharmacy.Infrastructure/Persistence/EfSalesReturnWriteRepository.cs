using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;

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

    /// <summary>
    /// The refund methods this till can account for. Cash moves the drawer, credit moves the customer's ledger,
    /// and nothing else has a ledger yet - so a wallet or InstaPay refund is refused rather than booked as cash,
    /// which is how a non-cash refund becomes a cash shortage the cashier cannot explain at close.
    /// </summary>
    private static readonly string[] RefundMethods = ["CASH", "CREDIT"];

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

        // The refund goes back the way the till pays out. A card or Visa refund is refused, not stored.
        var refundMethod = (request.RefundMethod ?? "CASH").Trim().ToUpperInvariant();
        if (!RefundMethods.Contains(refundMethod))
        {
            return SalesReturnWriteResult.Fail("INVALID_TENDER",
                $"{request.RefundMethod} is not a refund method this till can account for. Use cash, or credit to the customer's account.",
                400);
        }

        var branchId = request.BranchId;
        var sale = await db.Database.SqlQuery<SaleHeader>($"""
            SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber", s.cash_session_id AS "ShiftId",
                   s.total_amount AS "Total", s.subtotal AS "Subtotal", s.discount_amount AS "DiscountAmount"
            FROM sales s
            WHERE s.id = {request.SaleId} AND s.branch_id = {branchId} AND s.status = 'COMPLETED'
            """).FirstOrDefaultAsync(cancellationToken);

        if (sale is null)
        {
            return SalesReturnWriteResult.Fail("NOT_FOUND",
                "No completed sale exists with this identifier.", 404);
        }

        // The refund comes out of the drawer that is open now, not the one the sale was rung up in: a customer
        // can bring something back the next day, and booking the cash into a closed shift leaves the till that
        // actually paid it out over at close and the closed one wrong for ever.
        var openShift = await db.Database.SqlQuery<OpenShift>($"""
            SELECT s.id AS "Id", s.cash_container_id AS "ContainerId"
            FROM cash_sessions s
            WHERE s.branch_id = {branchId} AND s.status = 'OPEN'
            ORDER BY s.opened_at DESC
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        if (openShift is null)
        {
            return SalesReturnWriteResult.Fail("NO_OPEN_SHIFT",
                "A refund has to come out of an open shift. Open the drawer first, then take the return.", 409);
        }

        var prepared = new List<PreparedReturn>();
        foreach (var line in request.Lines)
        {
            if (line.Quantity <= 0)
            {
                return SalesReturnWriteResult.Fail("INVALID_REQUEST",
                    "Every return line needs a positive quantity.", 400);
            }

            var item = await db.Database.SqlQuery<SaleItemState>($"""
                SELECT si.id AS "Id", si.quantity AS "Quantity", si.line_total AS "LineTotal",
                       si.tax_amount AS "TaxAmount", si.returned_quantity AS "ReturnedQuantity",
                       sb.batch_id AS "BatchId"
                FROM sale_items si
                LEFT JOIN sale_item_batches sb ON sb.sale_item_id = si.id
                WHERE si.id = {line.SaleLineId} AND si.sale_id = {request.SaleId}
                """).FirstOrDefaultAsync(cancellationToken);

            if (item is null)
            {
                return SalesReturnWriteResult.Fail("NOT_FOUND",
                    "A return line points at an item that is not on this sale.", 404);
            }

            var remaining = item.Quantity - item.ReturnedQuantity;
            if (line.Quantity > remaining)
            {
                return SalesReturnWriteResult.Fail("RETURN_EXCEEDS_SOLD",
                    $"Only {remaining:0.###} units of this line can still be returned.", 409);
            }

            // Refund what was actually paid for these units. The line total is tax inclusive and net of the
            // line's own discount, but not of the invoice-level discount, so apportion that discount across the
            // lines by their net share of the subtotal - otherwise a discounted invoice refunds more than the
            // customer handed over, and the drawer is short by the difference every time.
            var netTotal = item.LineTotal - item.TaxAmount;
            var lineDiscount = sale.Subtotal > 0m
                ? Math.Round(sale.DiscountAmount * netTotal / sale.Subtotal, 2, MidpointRounding.AwayFromZero)
                : 0m;
            var units = item.Quantity > 0m ? item.Quantity : 1m;

            var refundNet = Math.Round((netTotal - lineDiscount) / units * line.Quantity, 2, MidpointRounding.AwayFromZero);
            var tax = Math.Round(item.TaxAmount / units * line.Quantity, 2, MidpointRounding.AwayFromZero);
            var discountReversed = Math.Round(lineDiscount / units * line.Quantity, 2, MidpointRounding.AwayFromZero);

            prepared.Add(new PreparedReturn(item.Id, item.BatchId, line.Quantity, refundNet + tax, tax,
                discountReversed, line.Restockable));
        }

        var totalRefund = prepared.Sum(x => x.Refund);
        var returnId = Guid.NewGuid();
        var returnNumber = $"RET-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        // The day the goods came back, at the clock time the return is typed at: a return entered the morning
        // after belongs to the day it happened, not to the day somebody got round to it. No date means now.

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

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
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE sales_returns SET posted_at = ({returnDay}::date + LOCALTIME)::timestamptz WHERE id = {returnId}
                """, cancellationToken);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sales_return_payments (sales_return_id, payment_method, amount)
            VALUES ({returnId}, {refundMethod}, {totalRefund})
            """, cancellationToken);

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
            // ledger, and a return that writes one without the other is a shelf that never gets its units back
            // - the copy this repository was made from had this statement and the copy lost it.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances SET on_hand = on_hand + {line.Quantity}, row_version = row_version + 1
                WHERE batch_id = {line.BatchId} AND branch_id = {branchId}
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
        if (refundMethod == "CASH")
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cash_movements (branch_id, cash_container_id, cash_session_id, movement_type, amount,
                                            reference_type, reference_id, description, created_by)
                VALUES ({branchId}, {openShift.ContainerId}, {openShift.Id}, 'CASH_REFUND', {-totalRefund},
                        'SALES_RETURN', {returnId}, {request.Reason}, {request.UserId})
                """, cancellationToken);
        }

        // A credit sale gave the customer a receivable; the return has to take it back down. A refund paid to the
        // customer's account does the same even when the original sale was cash.
        var creditPaid = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount), 0)::numeric AS "Value"
            FROM sale_payments WHERE sale_id = {request.SaleId} AND payment_method = 'CREDIT'
            """).SingleAsync(cancellationToken);

        if (refundMethod == "CREDIT")
        {
            var refundCustomer = await db.Database.SqlQuery<Guid>($"""
                SELECT customer_id AS "Value" FROM sales WHERE id = {request.SaleId} AND customer_id IS NOT NULL
                """).FirstOrDefaultAsync(cancellationToken);

            if (refundCustomer == Guid.Empty)
            {
                return SalesReturnWriteResult.Fail("CUSTOMER_REQUIRED",
                    "A refund to the customer's account needs a customer on the original sale.", 409);
            }
        }

        if (creditPaid > 0m || refundMethod == "CREDIT")
        {
            var customerId = await db.Database.SqlQuery<Guid>($"""
                SELECT customer_id AS "Value" FROM sales WHERE id = {request.SaleId} AND customer_id IS NOT NULL
                """).FirstOrDefaultAsync(cancellationToken);

            if (customerId != Guid.Empty)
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

                // Money that came off the customer's account is what goes back onto it. A credit refund takes the
                // whole refund; a cash refund against a credit sale only unwinds the part that was on account.
                var creditBack = refundMethod == "CREDIT" ? totalRefund : Math.Min(totalRefund, creditPaid);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO customer_ledger (customer_id, branch_id, document_type, document_id, debit, credit, balance_after)
                    VALUES ({customerId}, {branchId}, 'SALE_RETURN', {returnId}, 0, {creditBack}, {balanceNow - creditBack})
                    """, cancellationToken);
            }
        }

        // The books for the return: the refund leaves the drawer (or the customer's account), the sale and its
        // VAT come back down, and the restocked units go back onto the shelf's value.
        var journal = new JournalWriter(db);
        // The refund goes back the way it came, so the account follows the method rather than defaulting to cash.
        var refundAccount = refundMethod switch
        {
            "CREDIT" => JournalWriter.AccountsReceivable,
            "INSTAPAY" or "CARD" or "VISA" => JournalWriter.Bank,
            "WALLET" => JournalWriter.Wallet,
            _ => JournalWriter.Cash
        };
        var taxReversed = prepared.Sum(line => line.Tax);
        var netReversed = totalRefund - taxReversed;

        var returnLines = new List<JournalLine>
        {
            new(refundAccount, 0m, totalRefund, "Refund " + returnNumber),
            new(JournalWriter.SalesReturns, netReversed, 0m, "Return " + returnNumber),
            new(JournalWriter.OutputVat, taxReversed, 0m, "VAT reversed on " + returnNumber)
        };

        var restockedValue = 0m;
        foreach (var line in prepared.Where(item => item.Restockable))
        {
            var unitCost = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(effective_unit_cost, 0)::numeric AS "Value" FROM batches WHERE id = {line.BatchId}
                """).SingleAsync(cancellationToken);
            restockedValue += line.Quantity * unitCost;
        }
        if (restockedValue > 0m)
        {
            returnLines.Add(new JournalLine(JournalWriter.Inventory, restockedValue, 0m, "Restocked " + returnNumber));
            returnLines.Add(new JournalLine(JournalWriter.CostOfGoodsSold, 0m, restockedValue, "Restocked " + returnNumber));
        }

        await journal.PostAsync(branchId, request.UserId, "SALES_RETURN", returnId, "Return " + returnNumber,
            returnLines, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return new SalesReturnWriteResult(true, returnId, returnNumber, request.SaleId, sale.InvoiceNumber,
            totalRefund, refundMethod, "POSTED",
            prepared.Select(line => new SalesReturnLineResult(line.SaleItemId, line.Quantity, line.Refund,
                line.Restockable)).ToList());
    }

    private sealed record OpenShift(Guid Id, Guid ContainerId);

    private sealed record SaleHeader(Guid Id, string InvoiceNumber, Guid ShiftId, decimal Total, decimal Subtotal,
        decimal DiscountAmount);

    private sealed record SaleItemState(Guid Id, decimal Quantity, decimal LineTotal, decimal TaxAmount,
        decimal ReturnedQuantity, Guid? BatchId);

    private sealed record PreparedReturn(Guid SaleItemId, Guid? BatchId, decimal Quantity, decimal Refund,
        decimal Tax, decimal DiscountReversed, bool Restockable);
}
