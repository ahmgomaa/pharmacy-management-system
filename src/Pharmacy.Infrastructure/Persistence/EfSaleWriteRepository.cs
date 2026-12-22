using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// Posts a sale straight into the tables, in one transaction. The rules are the ones the API applied
/// while it existed, kept in the same order so a refusal reads the same way to the cashier.
/// </summary>
public sealed class EfSaleWriteRepository(PmsDbContext db) : ISaleWriteRepository
{
    private static readonly string[] AllowedTenders = ["CASH", "INSTAPAY", "WALLET", "CREDIT"];

    public async Task<SaleWriteResult> CreateAsync(SaleWriteRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Lines.Count == 0)
        {
            return SaleWriteResult.Fail("INVALID_REQUEST", "A sale needs at least one line.");
        }

        var shift = await db.Database.SqlQuery<ShiftState>($"""
            SELECT s.id AS "Id", s.register_id AS "RegisterId", s.status AS "Status"
            FROM cash_sessions s
            WHERE s.id = {request.ShiftId} AND s.branch_id = {request.BranchId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (shift is null)
        {
            return SaleWriteResult.Fail("NOT_FOUND", "No shift exists with this identifier for this branch.");
        }

        if (shift.Status != "OPEN")
        {
            return SaleWriteResult.Fail("SHIFT_CLOSED", "The shift is not open.");
        }

        var priced = new List<PricedLine>();
        foreach (var line in request.Lines)
        {
            if (line.Units <= 0)
            {
                return SaleWriteResult.Fail("INVALID_REQUEST", "Every line needs a positive unit count.");
            }

            var batch = await db.Database.SqlQuery<BatchState>($"""
                SELECT b.id AS "Id", b.medicine_id AS "ProductId", b.expiration_date AS "ExpiryDate",
                       b.expiry_precision AS "ExpiryPrecision", b.status AS "Status", b.effective_unit_cost AS "UnitCost"
                FROM batches b WHERE b.id = {line.BatchId}
                """).FirstOrDefaultAsync(cancellationToken);

            if (batch is null)
            {
                return SaleWriteResult.Fail("NOT_FOUND", "A line points at a batch that does not exist.");
            }

            if (batch.Status != "ACTIVE")
            {
                return SaleWriteResult.Fail("BATCH_EXPIRED", "The batch is not sellable.");
            }

            var sellableUntil = batch.ExpiryPrecision == "MONTH"
                ? new DateOnly(batch.ExpiryDate.Year, batch.ExpiryDate.Month,
                    DateTime.DaysInMonth(batch.ExpiryDate.Year, batch.ExpiryDate.Month))
                : batch.ExpiryDate;
            if (sellableUntil < DateOnly.FromDateTime(DateTime.UtcNow))
            {
                return SaleWriteResult.Fail("BATCH_EXPIRED", "The batch is past its expiry date.");
            }

            var product = await db.Database.SqlQuery<ProductState>($"""
                SELECT m.id AS "Id", m.name_ar AS "NameAr", m.name_en AS "NameEn", m.selling_price AS "SellingPrice",
                       m.units_per_pack::int AS "UnitsPerPack", m.prescription_required AS "RequiresRx",
                       m.controlled_class AS "ControlledClass", t.rate AS "TaxRate", t.id AS "TaxRateId"
                FROM medicines m
                JOIN tax_rates t ON t.id = m.tax_rate_id
                WHERE m.id = {batch.ProductId}
                """).FirstOrDefaultAsync(cancellationToken);

            if (product is null)
            {
                return SaleWriteResult.Fail("NOT_FOUND", "The batch points at a product that does not exist.");
            }

            if ((product.RequiresRx || product.ControlledClass != "NONE") && request.PrescriptionId is null)
            {
                return SaleWriteResult.Fail("PRESCRIPTION_REQUIRED",
                    product.ControlledClass != "NONE"
                        ? "This is a controlled medicine and needs a prescription before it can be sold."
                        : "This product needs a prescription before it can be sold.");
            }

            var saleUnit = line.UnitId is null
                ? await db.Database.SqlQuery<SaleUnitState>($"""
                    SELECT id AS "Id", unit_name_en AS "Name", conversion_to_base AS "Conversion", is_base_unit AS "IsBase"
                    FROM medicine_units WHERE medicine_id = {product.Id} AND is_base_unit LIMIT 1
                    """).FirstOrDefaultAsync(cancellationToken)
                : await db.Database.SqlQuery<SaleUnitState>($"""
                    SELECT id AS "Id", unit_name_en AS "Name", conversion_to_base AS "Conversion", is_base_unit AS "IsBase"
                    FROM medicine_units WHERE medicine_id = {product.Id} AND id = {line.UnitId.Value} LIMIT 1
                    """).FirstOrDefaultAsync(cancellationToken);

            if (saleUnit is null)
            {
                return SaleWriteResult.Fail("NOT_FOUND", "A line asks for a unit this product does not have.");
            }

            var baseQuantity = Math.Round(line.Units * saleUnit.Conversion, 3, MidpointRounding.AwayFromZero);
            var onHand = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(on_hand), 0)::numeric AS "Value"
                FROM stock_balances WHERE batch_id = {batch.Id} AND branch_id = {request.BranchId}
                """).SingleAsync(cancellationToken);

            if (onHand < baseQuantity)
            {
                return SaleWriteResult.Fail("OUT_OF_STOCK",
                    $"The batch holds {onHand:0.###} base units and the line needs {baseQuantity:0.###}.");
            }

            var packSize = product.UnitsPerPack is > 0 ? product.UnitsPerPack.Value : 1;
            var baseUnitPrice = Math.Round(product.SellingPrice / packSize, 2, MidpointRounding.AwayFromZero);
            var unitPrice = Math.Round(baseUnitPrice * saleUnit.Conversion, 2, MidpointRounding.AwayFromZero);
            var lineTotal = Math.Round(unitPrice * line.Units, 2, MidpointRounding.AwayFromZero);
            var taxAmount = Math.Round(lineTotal - (lineTotal / (1 + product.TaxRate)), 2, MidpointRounding.AwayFromZero);

            priced.Add(new PricedLine(batch.Id, product.Id, product.NameAr, product.NameEn, saleUnit.Id, baseQuantity,
                unitPrice, product.TaxRateId, product.TaxRate, lineTotal - taxAmount, taxAmount, lineTotal,
                batch.UnitCost, saleUnit.IsBase ? null : saleUnit.Id, line.Units));
        }

        var subtotal = priced.Sum(line => line.NetAmount);
        var taxTotal = priced.Sum(line => line.TaxAmount);

        var discountPercent = request.DiscountPercent ?? 0m;
        if (discountPercent < 0m || discountPercent > 100m)
        {
            return SaleWriteResult.Fail("INVALID_REQUEST", "The discount percent must be between 0 and 100.");
        }

        var discountAmount = Math.Round(subtotal * discountPercent / 100m, 2, MidpointRounding.AwayFromZero);
        if (discountAmount > subtotal)
        {
            return SaleWriteResult.Fail("INVALID_REQUEST", "The discount cannot exceed the subtotal.");
        }

        var total = subtotal - discountAmount + taxTotal;

        // Cash rounding, when the pharmacy has switched it on: the till cannot give a five-piaster coin, so the
        // total is rounded to the increment and the difference is a rounding amount. It has to be on the sale
        // row and in the entry, or the entry stops balancing and the sale cannot be completed at all.
        var roundingAmount = 0m;
        var increment = await CashRoundingIncrementAsync(request.BranchId, cancellationToken);
        var paidInCash = request.Payments.Any(payment =>
            string.Equals(payment.Method?.Trim(), "CASH", StringComparison.OrdinalIgnoreCase));
        if (increment > 0m && paidInCash)
        {
            var rounded = Math.Round(total / increment, MidpointRounding.AwayFromZero) * increment;
            rounded = Math.Round(rounded, 2, MidpointRounding.AwayFromZero);
            roundingAmount = Math.Round(rounded - total, 2, MidpointRounding.AwayFromZero);
            total = rounded;
        }

        foreach (var payment in request.Payments)
        {
            var method = payment.Method?.Trim().ToUpperInvariant() ?? string.Empty;
            if (!AllowedTenders.Contains(method))
            {
                return SaleWriteResult.Fail("INVALID_TENDER",
                    $"{payment.Method} is not a tender this till accepts. Use cash, InstaPay, wallet or credit.");
            }

            if (payment.Amount < 0)
            {
                return SaleWriteResult.Fail("INVALID_REQUEST", "A payment cannot be negative.");
            }
        }

        var creditAmount = request.Payments
            .Where(payment => string.Equals(payment.Method, "CREDIT", StringComparison.OrdinalIgnoreCase))
            .Sum(payment => payment.Amount);

        if (creditAmount > 0m)
        {
            if (request.CustomerId is null)
            {
                return SaleWriteResult.Fail("CUSTOMER_REQUIRED", "A credit sale needs a customer on the invoice.");
            }

            var customer = await db.Database.SqlQuery<CustomerCreditState>($"""
                SELECT c.id AS "Id", c.credit_limit AS "CreditLimit", c.is_blacklisted AS "IsBlacklisted"
                FROM customers c WHERE c.id = {request.CustomerId.Value}
                """).FirstOrDefaultAsync(cancellationToken);

            if (customer is null)
            {
                return SaleWriteResult.Fail("NOT_FOUND", "The customer does not exist.");
            }

            if (customer.IsBlacklisted)
            {
                return SaleWriteResult.Fail("CUSTOMER_BLACKLISTED",
                    "This customer is blacklisted and cannot buy on credit.");
            }

            var balanceBefore = await LedgerBalanceAsync(request.CustomerId.Value, cancellationToken);
            var remainingCredit = customer.CreditLimit - balanceBefore;
            if (creditAmount > remainingCredit)
            {
                return SaleWriteResult.Fail("CREDIT_LIMIT_EXCEEDED",
                    $"The customer has {remainingCredit:0.00} of credit left and {creditAmount:0.00} was put on account.");
            }
        }

        var paid = request.Payments.Sum(payment => payment.Amount);
        if (paid < total)
        {
            return SaleWriteResult.Fail("INVALID_REQUEST",
                $"The payments cover {paid:0.00} of the {total:0.00} total.");
        }

        // Safe to repeat. A client that presses Pay twice - or retries after a dropped connection - sends the
        // same sale id, and the second call answers with the sale that is already there instead of posting a
        // second invoice and taking the stock twice. This is the half that matters: a guard in the window
        // cannot help the second request when the first one already committed.
        var saleId = request.SaleId ?? Guid.NewGuid();
        if (request.SaleId is not null && await ExistingSaleAsync(saleId, cancellationToken) is { } already)
        {
            return already;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var periodKey = DateTime.UtcNow.Year.ToString();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO number_sequences (document_type, branch_id, period_key, prefix, last_value)
            VALUES ('SALE', {request.BranchId}, {periodKey}, 'INV-', 1)
            ON CONFLICT (document_type, branch_id, period_key)
            DO UPDATE SET last_value = number_sequences.last_value + 1
            """, cancellationToken);

        var sequence = await db.Database.SqlQuery<long>($"""
            SELECT last_value AS "Value" FROM number_sequences
            WHERE document_type = 'SALE' AND branch_id = {request.BranchId} AND period_key = {periodKey}
            """).SingleAsync(cancellationToken);

        var invoiceNumber = $"INV-{DateTime.UtcNow.Year}-{sequence:D6}";

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sales (id, invoice_number, branch_id, register_id, cash_session_id, cashier_id, customer_id,
                               subtotal, discount_amount, discount_percent, tax_amount, rounding_amount, total_amount,
                               amount_due, payment_status, status, posted_at)
            VALUES ({saleId}, {invoiceNumber}, {request.BranchId}, {shift.RegisterId}, {shift.Id}, {request.UserId},
                    {request.CustomerId}, {subtotal}, {discountAmount}, {discountPercent}, {taxTotal},
                    {roundingAmount}, {total}, 0, 'PAID', 'COMPLETED', NOW())
            """, cancellationToken);

        var lineResults = new List<SaleWriteLineResult>();
        foreach (var line in priced)
        {
            var itemId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sale_items (id, sale_id, medicine_id, unit_id, display_unit_id, display_quantity, quantity,
                                        unit_price, tax_rate_id, tax_rate, tax_amount, line_total)
                VALUES ({itemId}, {saleId}, {line.ProductId}, {line.UnitId}, {line.DisplayUnitId}, {line.DisplayQuantity},
                        {line.Quantity}, {line.UnitPrice}, {line.TaxRateId}, {line.TaxRate}, {line.TaxAmount},
                        {line.LineTotal})
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sale_item_batches (sale_item_id, batch_id, quantity, unit_cost)
                VALUES ({itemId}, {line.BatchId}, {line.Quantity}, {line.UnitCost})
                """, cancellationToken);

            var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances
                SET on_hand = on_hand - {line.Quantity}, row_version = row_version + 1
                WHERE batch_id = {line.BatchId} AND branch_id = {request.BranchId} AND on_hand >= {line.Quantity}
                """, cancellationToken);

            if (affected == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return SaleWriteResult.Fail("OUT_OF_STOCK", "The stock changed while the sale was being saved.");
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                             reference_type, reference_id, created_by)
                VALUES ({request.BranchId}, {line.BatchId}, 'SALE', {-line.Quantity}, {line.UnitCost}, 'SALE',
                        {saleId}, {request.UserId})
                """, cancellationToken);

            lineResults.Add(new SaleWriteLineResult(itemId, line.ProductId, line.NameAr, line.NameEn,
                line.DisplayQuantity, line.UnitPrice, line.LineTotal));
        }

        foreach (var payment in request.Payments)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sale_payments (sale_id, cash_session_id, payment_method, amount, received_by)
                VALUES ({saleId}, {shift.Id}, {payment.Method.ToUpperInvariant()}, {payment.Amount}, {request.UserId})
                """, cancellationToken);
        }

        if (creditAmount > 0m && request.CustomerId is not null)
        {
            // Lock the customer row so two tills cannot both spend the same remaining credit, then check the
            // limit again under that lock. The check above the transaction is only a fast refusal: two sales
            // that both pass it can still commit, and the second one takes credit the customer does not have.
            var lockedLimit = await db.Database.SqlQuery<decimal>($"""
                SELECT c.credit_limit AS "Value" FROM customers c WHERE c.id = {request.CustomerId.Value} FOR UPDATE
                """).SingleAsync(cancellationToken);

            var balanceNow = await LedgerBalanceAsync(request.CustomerId.Value, cancellationToken);
            var remainingNow = lockedLimit - balanceNow;
            if (creditAmount > remainingNow)
            {
                await transaction.RollbackAsync(cancellationToken);
                return SaleWriteResult.Fail("CREDIT_LIMIT_EXCEEDED",
                    $"The customer has {remainingNow:0.00} of credit left and {creditAmount:0.00} was put on account.");
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO customer_ledger (customer_id, branch_id, document_type, document_id, debit, credit, balance_after)
                VALUES ({request.CustomerId.Value}, {request.BranchId}, 'SALE', {saleId}, {creditAmount}, 0,
                        {balanceNow + creditAmount})
                """, cancellationToken);
        }

        // The books, in the same transaction as the sale. A sale that commits and leaves no entry is a till that
        // is busy all day and a set of accounts that says nothing happened.
        var journal = new JournalWriter(db);
        var cost = priced.Sum(line => line.UnitCost * line.Quantity);

        // Each tender is its own account. Booking the whole total to whichever method came first is how a sale
        // of a hundred with fifty cash and fifty on account debited the drawer for a hundred and left the
        // customer owing nothing.
        // Only the total stays with the till: a customer who hands over more gets change, and the books record
        // what the sale was worth on each account, not the notes that crossed the counter.
        var saleLines = new List<JournalLine>();
        var unapplied = total;
        foreach (var payment in request.Payments.Where(payment => payment.Amount > 0m))
        {
            var applied = Math.Min(payment.Amount, unapplied);
            if (applied <= 0m)
            {
                continue;
            }

            saleLines.Add(new JournalLine(TenderAccount(payment.Method), applied, 0m, "Sale " + invoiceNumber));
            unapplied -= applied;
        }

        saleLines.Add(new JournalLine(JournalWriter.SalesRevenue, 0m, subtotal - discountAmount, "Sale " + invoiceNumber));
        saleLines.Add(new JournalLine(JournalWriter.OutputVat, 0m, taxTotal, "VAT on " + invoiceNumber));

        // Rounding is part of the total by the schema's own invariant, so the entry carries it too: a rounded
        // cash sale whose rounding is not posted is an entry that does not balance, and PostAsync refuses it.
        var rounding = Math.Round(total - (subtotal - discountAmount + taxTotal), 2, MidpointRounding.AwayFromZero);
        if (rounding > 0m)
        {
            saleLines.Add(new JournalLine(JournalWriter.RoundingIncome, 0m, rounding, "Rounding on " + invoiceNumber));
        }
        else if (rounding < 0m)
        {
            saleLines.Add(new JournalLine(JournalWriter.RoundingExpense, -rounding, 0m, "Rounding on " + invoiceNumber));
        }

        if (cost > 0m)
        {
            saleLines.Add(new JournalLine(JournalWriter.CostOfGoodsSold, cost, 0m, "Cost of " + invoiceNumber));
            saleLines.Add(new JournalLine(JournalWriter.Inventory, 0m, cost, "Cost of " + invoiceNumber));
        }

        await journal.PostAsync(request.BranchId, request.UserId, "SALE", saleId, "Sale " + invoiceNumber,
            saleLines, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return new SaleWriteResult(true, saleId, invoiceNumber, subtotal, discountAmount, taxTotal, total, lineResults);
    }

    /// <summary>The branch's cash rounding increment, or zero when rounding is off.</summary>
    private async Task<decimal> CashRoundingIncrementAsync(Guid branchId, CancellationToken cancellationToken)
    {
        // SqlQueryRaw formats its placeholders, so the JSON operator's braces are doubled: a single pair is a
        // format hole and throws before the query ever reaches the database.
        var raw = await db.Database.SqlQueryRaw<string?>("""
            SELECT coalesce(
                     (SELECT setting_value #>> '{{}}' FROM system_settings
                      WHERE setting_key = 'pos.cash_rounding_increment' AND branch_id = {0}),
                     (SELECT setting_value #>> '{{}}' FROM system_settings
                      WHERE setting_key = 'pos.cash_rounding_increment' AND branch_id IS NULL),
                     '0') AS "Value"
            """, branchId).SingleAsync(cancellationToken);

        return decimal.TryParse(raw, System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var increment) && increment > 0m
            ? increment
            : 0m;
    }

    /// <summary>Where a tender lands in the books. A method with no account of its own is a till error, not cash.</summary>
    private static string TenderAccount(string? method) => (method ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "CREDIT" => JournalWriter.AccountsReceivable,
        "INSTAPAY" or "CARD" or "VISA" => JournalWriter.Bank,
        "WALLET" => JournalWriter.Wallet,
        _ => JournalWriter.Cash
    };

    /// <summary>
    /// The sale a repeated request is asking about, read back as the answer it would have got the first time.
    /// </summary>
    private async Task<SaleWriteResult?> ExistingSaleAsync(Guid saleId, CancellationToken cancellationToken)
    {
        var sale = await db.Database.SqlQuery<SaleReplay>($"""
            SELECT id AS "Id", invoice_number AS "InvoiceNumber", subtotal AS "Subtotal",
                   discount_amount AS "DiscountAmount", tax_amount AS "TaxAmount", total_amount AS "TotalAmount"
            FROM sales WHERE id = {saleId}
            """).FirstOrDefaultAsync(cancellationToken);
        if (sale is null)
        {
            return null;
        }

        var lines = await db.Database.SqlQuery<SaleWriteLineResult>($"""
            SELECT i.id AS "Id", i.medicine_id AS "ProductId", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   i.quantity AS "Units", i.unit_price AS "UnitPrice", i.line_total AS "LineTotal"
            FROM sale_items i JOIN medicines m ON m.id = i.medicine_id
            WHERE i.sale_id = {saleId}
            ORDER BY i.id
            """).ToListAsync(cancellationToken);

        return new SaleWriteResult(true, sale.Id, sale.InvoiceNumber, sale.Subtotal, sale.DiscountAmount,
            sale.TaxAmount, sale.TotalAmount, lines);
    }

    private sealed record SaleReplay(Guid Id, string InvoiceNumber, decimal Subtotal, decimal DiscountAmount,
        decimal TaxAmount, decimal TotalAmount);

    private Task<decimal> LedgerBalanceAsync(Guid customerId, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(debit - credit), 0)::numeric AS "Value"
            FROM customer_ledger WHERE customer_id = {customerId}
            """).SingleAsync(cancellationToken);

    private sealed record ShiftState(Guid Id, Guid RegisterId, string Status);

    private sealed record BatchState(Guid Id, Guid ProductId, DateOnly ExpiryDate, string ExpiryPrecision,
        string Status, decimal UnitCost);

    private sealed record ProductState(Guid Id, string NameAr, string NameEn, decimal SellingPrice, int? UnitsPerPack,
        bool RequiresRx, string ControlledClass, decimal TaxRate, Guid TaxRateId);

    private sealed record SaleUnitState(Guid Id, string Name, decimal Conversion, bool IsBase);

    private sealed record CustomerCreditState(Guid Id, decimal CreditLimit, bool IsBlacklisted);

    private sealed record PricedLine(Guid BatchId, Guid ProductId, string NameAr, string NameEn, Guid UnitId,
        decimal Quantity, decimal UnitPrice, Guid TaxRateId, decimal TaxRate, decimal NetAmount, decimal TaxAmount,
        decimal LineTotal, decimal UnitCost, Guid? DisplayUnitId, decimal DisplayQuantity);
}
