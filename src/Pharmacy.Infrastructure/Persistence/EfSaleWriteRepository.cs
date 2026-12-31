using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Infrastructure.Persistence;

/// <summary>
/// Posts a sale straight into the tables, in one transaction. The API and the desktop till both call this
/// class, so there is one arithmetic, one set of locks and one journal for both paths.
/// </summary>
public sealed class EfSaleWriteRepository(PmsDbContext db) : ISaleWriteRepository, ISaleEditor
{
    private static readonly string[] AllowedTenders = ["CASH", "INSTAPAY", "WALLET", "CREDIT"];

    public async Task<SaleWriteResult> CreateAsync(SaleWriteRequest request, CancellationToken cancellationToken = default)
    {
        // Posting an invoice is a permission, not a screen: the till can hide the button, but a caller that
        // reaches this method directly still has to hold sales.create, and the roles table is asked here.
        if (!await InProcessPermissions.HasAsync(db, request.UserId, InProcessPermissions.SalesCreate,
                cancellationToken))
        {
            return SaleWriteResult.Fail("FORBIDDEN", "Posting a sale needs the sales.create permission.");
        }

        if (request.Lines.Count == 0)
        {
            return SaleWriteResult.Fail("INVALID_REQUEST", "A sale needs at least one line.");
        }

        var saleId = request.SaleId ?? Guid.NewGuid();
        if (request.SaleId is not null && await ExistingSaleAsync(saleId, request.BranchId, cancellationToken) is { } already)
        {
            return already;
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

        if (shift.Status is not ("OPEN" or "REOPENED"))
        {
            return SaleWriteResult.Fail("SHIFT_CLOSED", "The shift is not open.");
        }

        if (request.PrescriptionId is { } prescriptionId)
        {
            var prescriptionExists = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM prescriptions
                WHERE id = {prescriptionId} AND branch_id = {request.BranchId}
                """).SingleAsync(cancellationToken);
            if (prescriptionExists == 0)
            {
                return SaleWriteResult.Fail("NOT_FOUND",
                    "No prescription exists with this identifier for this branch.");
            }
        }

        var (priced, refusal) = await PriceAsync(request, cancellationToken);
        if (priced is null)
        {
            return refusal ?? SaleWriteResult.Fail("INVALID_REQUEST", "The sale could not be priced.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // The invoice number is unique across the program, not only within a branch, so it is taken from the
        // highest number any branch has printed this year, under a lock that keeps two tills from taking the
        // same one. A per-branch counter printed INV-2026-000001 in two branches and the second was refused.
        var periodKey = CairoTime.Now.Year.ToString();
        var invoicePrefix = "INV-" + periodKey + "-%";
        var lockKey = "SALE-" + periodKey;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_advisory_xact_lock(hashtext({lockKey}))
            """, cancellationToken);

        var sequence = await db.Database.SqlQuery<long>($"""
            SELECT (coalesce(max(nullif(regexp_replace(s.invoice_number, '^INV-[0-9][0-9][0-9][0-9]-', ''), '')::bigint), 0) + 1)::bigint AS "Value"
            FROM sales s
            WHERE s.invoice_number LIKE {invoicePrefix}
            """).SingleAsync(cancellationToken);

        var invoiceNumber = $"INV-{CairoTime.Now.Year}-{sequence:D6}";

        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sales (id, invoice_number, branch_id, register_id, cash_session_id, cashier_id, customer_id,
                               subtotal, discount_amount, discount_percent, tax_amount, rounding_amount, total_amount,
                               amount_due, payment_status, status, posted_at)
            VALUES ({saleId}, {invoiceNumber}, {request.BranchId}, {shift.RegisterId}, {shift.Id}, {request.UserId},
                    {request.CustomerId}, {priced.Subtotal}, {priced.DiscountAmount}, {priced.DiscountPercent}, {priced.TaxTotal},
                    {priced.RoundingAmount}, {priced.Total}, {priced.AmountDue}, {priced.PaymentStatus}, 'COMPLETED', NOW())
            ON CONFLICT (id) DO NOTHING
            """, cancellationToken);

        if (inserted == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return await ExistingSaleAsync(saleId, request.BranchId, cancellationToken)
                   ?? SaleWriteResult.Fail("INVALID_REQUEST", "A sale with this identifier already exists.");
        }

        var lineResults = new List<SaleWriteLineResult>();
        foreach (var line in priced.Lines)
        {
            var itemId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sale_items (id, sale_id, medicine_id, unit_id, display_unit_id, display_quantity, quantity,
                                        unit_price, tax_rate_id, tax_rate, tax_amount, line_total)
                VALUES ({itemId}, {saleId}, {line.ProductId}, {line.UnitId}, {line.DisplayUnitId}, {line.DisplayQuantity},
                        {line.Quantity}, {line.UnitPrice}, {line.TaxRateId}, {line.TaxRate}, {line.TaxBeforeDiscount},
                        {line.LineTotal})
                """, cancellationToken);

            // Each slice is a real movement: the batch it came from, the units it gave, and the cost that was
            // on that batch. A return reads these rows to put each unit back where it came from.
            foreach (var slice in line.Slices)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO sale_item_batches (sale_item_id, batch_id, quantity, unit_cost)
                    VALUES ({itemId}, {slice.BatchId}, {slice.Quantity}, {slice.UnitCost})
                    """, cancellationToken);

                var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE stock_balances
                    SET on_hand = on_hand - {slice.Quantity}, row_version = row_version + 1, updated_at = NOW(),
                        updated_by = {request.UserId}
                    WHERE batch_id = {slice.BatchId} AND branch_id = {request.BranchId} AND on_hand >= {slice.Quantity}
                    """, cancellationToken);

                if (affected == 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return SaleWriteResult.Fail("OUT_OF_STOCK", "The stock changed while the sale was being saved.");
                }

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                                 reference_type, reference_id, created_by)
                    VALUES ({request.BranchId}, {slice.BatchId}, 'SALE', {-slice.Quantity}, {slice.UnitCost}, 'SALE',
                            {saleId}, {request.UserId})
                    """, cancellationToken);
            }

            lineResults.Add(new SaleWriteLineResult(itemId, line.ProductId, line.NameAr, line.NameEn,
                line.DisplayQuantity, line.UnitPrice, line.LineTotal));
        }

        // The prescription goes with the sale, not after it. The dispense is what writes the MED-014 register
        // entry for a controlled medicine, so it runs inside this transaction: a dispense that is refused now
        // takes the sale with it, and a posted invoice cannot exist without the register line for what it sold.
        if (request.PrescriptionId is { } dispensePrescription)
        {
            var dispense = await new EfPrescriptionDispenseRepository(db)
                .DispenseWithinAsync(dispensePrescription, saleId, request.BranchId, request.UserId, cancellationToken);
            if (!dispense.Success)
            {
                await transaction.RollbackAsync(cancellationToken);
                return SaleWriteResult.Fail(dispense.ErrorCode ?? "PRESCRIPTION_REFUSED",
                    dispense.ErrorMessage ?? "The prescription was refused, so the sale was not posted.");
            }
        }

        foreach (var payment in priced.Payments)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sale_payments (sale_id, cash_session_id, payment_method, amount, tendered_amount,
                                           change_amount, received_by)
                VALUES ({saleId}, {shift.Id}, {payment.Method}, {payment.Applied}, {payment.Tendered},
                        {payment.Change}, {request.UserId})
                """, cancellationToken);
        }

        if (priced.CreditAmount > 0m && request.CustomerId is not null)
        {
            // Lock the customer row so two tills cannot both spend the same remaining credit, then check the
            // limit again under that lock. The check above the transaction is only a fast refusal: two sales
            // that both pass it can still commit, and the second one takes credit the customer does not have.
            var lockedLimit = await db.Database.SqlQuery<decimal>($"""
                SELECT c.credit_limit AS "Value" FROM customers c WHERE c.id = {request.CustomerId.Value} FOR UPDATE
                """).SingleAsync(cancellationToken);

            var balanceNow = await LedgerBalanceAsync(request.CustomerId.Value, cancellationToken);
            var remainingNow = CreditPolicy.Available(lockedLimit, balanceNow);
            if (CreditPolicy.Refuse(priced.CreditAmount, true, false, remainingNow) is { } overLimitNow)
            {
                await transaction.RollbackAsync(cancellationToken);
                return SaleWriteResult.Fail(overLimitNow,
                    $"The customer has {remainingNow:0.00} of credit left and {priced.CreditAmount:0.00} was put on account.");
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO customer_ledger (customer_id, branch_id, document_type, document_id, debit, credit, balance_after)
                VALUES ({request.CustomerId.Value}, {request.BranchId}, 'SALE', {saleId}, {priced.CreditAmount}, 0,
                        {balanceNow + priced.CreditAmount})
                """, cancellationToken);
        }

        // The books, in the same transaction as the sale. A sale that commits and leaves no entry is a till that
        // is busy all day and a set of accounts that says nothing happened.
        var journal = new JournalWriter(db);
        // Cost follows the split: each slice carries the cost that sat on the batch it came from.
        var cost = priced.Lines.Sum(line => line.Slices.Sum(slice => slice.UnitCost * slice.Quantity));

        // Each tender is its own account. Only what was applied to the sale is booked; the excess cash was
        // change and belongs to the customer, not to the sale.
        var saleLines = SaleJournalLines(priced, invoiceNumber, cost);
        if (saleLines.Any(line => line.Debit != 0m || line.Credit != 0m))
        {
            await journal.PostAsync(request.BranchId, request.UserId, "SALE", saleId, "Sale " + invoiceNumber,
                saleLines, cancellationToken);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audit_logs (branch_id, user_id, action, entity_name, entity_id, new_values, result)
            VALUES ({request.BranchId}, {request.UserId}, 'SALE_POSTED', 'SALE', {saleId},
                    jsonb_build_object('invoiceNumber', {invoiceNumber}, 'totalAmount', {priced.Total},
                                       'paymentStatus', {priced.PaymentStatus}, 'amountDue', {priced.AmountDue}),
                    'SUCCESS')
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return new SaleWriteResult(true, saleId, invoiceNumber, priced.Subtotal, priced.DiscountAmount, priced.TaxTotal, priced.Total, lineResults);
    }

    private static DateOnly EffectiveExpiry(DateOnly expirationDate, string precision) =>
        string.Equals(precision, ExpiryPrecision.Month, StringComparison.OrdinalIgnoreCase)
            ? new DateOnly(expirationDate.Year, expirationDate.Month,
                DateTime.DaysInMonth(expirationDate.Year, expirationDate.Month))
            : expirationDate;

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

    /// <summary>The branch's cashier discount cap, or zero when nothing above zero may be discounted.</summary>
    private async Task<decimal> DiscountCapAsync(Guid branchId, CancellationToken cancellationToken)
    {
        var raw = await db.Database.SqlQueryRaw<string?>("""
            SELECT coalesce(
                     (SELECT setting_value #>> '{{}}' FROM system_settings
                      WHERE setting_key = 'pos.max_cashier_discount_pct' AND branch_id = {0}),
                     (SELECT setting_value #>> '{{}}' FROM system_settings
                      WHERE setting_key = 'pos.max_cashier_discount_pct' AND branch_id IS NULL),
                     '0') AS "Value"
            """, branchId).SingleAsync(cancellationToken);

        return decimal.TryParse(raw, System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var cap) && cap > 0m
            ? cap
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
    private async Task<SaleWriteResult?> ExistingSaleAsync(Guid saleId, Guid branchId, CancellationToken cancellationToken)
    {
        var sale = await db.Database.SqlQuery<SaleReplay>($"""
            SELECT id AS "Id", invoice_number AS "InvoiceNumber", subtotal AS "Subtotal",
                   discount_amount AS "DiscountAmount", tax_amount AS "TaxAmount", total_amount AS "TotalAmount"
            FROM sales WHERE id = {saleId} AND branch_id = {branchId}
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

    private sealed record AppliedPayment(string Method, decimal Applied, decimal Tendered, decimal Change);

    private sealed record PricedLine(IReadOnlyList<BatchSlice> Slices, Guid ProductId, string NameAr, string NameEn,
        Guid UnitId, decimal Quantity, decimal UnitPrice, Guid TaxRateId, decimal TaxRate, decimal NetAmount,
        decimal TaxBeforeDiscount, decimal LineTotal, Guid? DisplayUnitId, decimal DisplayQuantity);

    /// <summary>What one batch gave to a line: the units, and the cost that sat on that batch.</summary>
    private sealed record BatchSlice(Guid BatchId, decimal Quantity, decimal UnitCost);

    private sealed record BatchSliceState(Guid BatchId, DateOnly ExpiryDate, string ExpiryPrecision, decimal UnitCost,
        decimal OnHand);
    /// <summary>
    /// The sale as it would be posted: every line priced from the shelf it is actually on, the discount applied,
    /// VAT and cash rounding worked out, the tenders allocated against the total, and credit checked against what
    /// the customer has left. Posting a sale and correcting one both come through here, because two copies of
    /// this arithmetic is how one invoice ends up with two different totals.
    /// </summary>
    private async Task<(PricedSale? Priced, SaleWriteResult? Refusal)> PriceAsync(SaleWriteRequest request,
        CancellationToken cancellationToken, IReadOnlyList<CarriedLineMoney>? invoiceLines = null)
    {
        var today = CairoTime.Today;
        var priced = new List<PricedLine>();
        // One invoice line answers for one line of the corrected basket, and only once.
        var carried = invoiceLines?.ToList();
        foreach (var line in request.Lines)
        {
            if (line.Units <= 0)
            {
                return (null, SaleWriteResult.Fail("INVALID_REQUEST", "Every line needs a positive unit count."));
            }

            var batch = await db.Database.SqlQuery<BatchState>($"""
                SELECT b.id AS "Id", b.medicine_id AS "ProductId", b.expiration_date AS "ExpiryDate",
                       b.expiry_precision AS "ExpiryPrecision", b.status AS "Status", b.effective_unit_cost AS "UnitCost"
                FROM batches b WHERE b.id = {line.BatchId}
                """).FirstOrDefaultAsync(cancellationToken);

            if (batch is null)
            {
                return (null, SaleWriteResult.Fail("NOT_FOUND", "A line points at a batch that does not exist."));
            }

            if (batch.Status != "ACTIVE")
            {
                return (null, SaleWriteResult.Fail("BATCH_EXPIRED", "The batch is not sellable."));
            }

            var sellableUntil = EffectiveExpiry(batch.ExpiryDate, batch.ExpiryPrecision);
            if (sellableUntil < today)
            {
                return (null, SaleWriteResult.Fail("BATCH_EXPIRED", "The batch is past its expiry date."));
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
                return (null, SaleWriteResult.Fail("NOT_FOUND", "The batch points at a product that does not exist."));
            }

            if ((product.RequiresRx || product.ControlledClass != "NONE") && request.PrescriptionId is null)
            {
                return (null, SaleWriteResult.Fail("PRESCRIPTION_REQUIRED",
                    product.ControlledClass != "NONE"
                        ? "This is a controlled medicine and needs a prescription before it can be sold."
                        : "This product needs a prescription before it can be sold."));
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
                return (null, SaleWriteResult.Fail("NOT_FOUND", "A line asks for a unit this product does not have."));
            }

            var baseQuantity = Math.Round(line.Units * saleUnit.Conversion, 3, MidpointRounding.AwayFromZero);

            // A shelf is not one batch. Twenty units asked for and ten in each of two batches is a sale the
            // pharmacy can make, so the line is covered from the batches the product actually has, earliest
            // expiry first: what the first expiring batch holds, the rest carried to the next. The scanned
            // batch only names the product; it is not the one batch the whole line has to come from.
            var shelf = (await db.Database.SqlQuery<BatchSliceState>($"""
                SELECT b.id AS "BatchId", b.expiration_date AS "ExpiryDate", b.expiry_precision AS "ExpiryPrecision",
                       b.effective_unit_cost AS "UnitCost", coalesce(sb.on_hand, 0)::numeric AS "OnHand"
                FROM batches b
                JOIN stock_balances sb ON sb.batch_id = b.id AND sb.branch_id = {request.BranchId}
                WHERE b.medicine_id = {product.Id} AND b.status = 'ACTIVE' AND sb.on_hand > 0
                """).ToListAsync(cancellationToken))
                .Where(candidate => EffectiveExpiry(candidate.ExpiryDate, candidate.ExpiryPrecision) >= today)
                .OrderBy(candidate => EffectiveExpiry(candidate.ExpiryDate, candidate.ExpiryPrecision))
                .ThenBy(candidate => candidate.BatchId)
                .ToList();

            var allocations = new List<BatchSlice>();
            var stillNeeded = baseQuantity;
            foreach (var candidate in shelf)
            {
                if (stillNeeded <= 0m)
                {
                    break;
                }

                var take = Math.Min(stillNeeded, candidate.OnHand);
                if (take <= 0m)
                {
                    continue;
                }

                allocations.Add(new BatchSlice(candidate.BatchId, take,
                    Math.Round(candidate.UnitCost, 2, MidpointRounding.AwayFromZero)));
                stillNeeded -= take;
            }

            if (stillNeeded > 0m)
            {
                var onShelf = shelf.Sum(candidate => candidate.OnHand);
                return (null, SaleWriteResult.Fail("OUT_OF_STOCK",
                    $"The shelf holds {onShelf:0.###} sellable base units and the line needs {baseQuantity:0.###}."));
            }

            var packSize = product.UnitsPerPack is > 0 ? product.UnitsPerPack.Value : 1;
            var baseUnitPrice = Math.Round(product.SellingPrice / packSize, 2, MidpointRounding.AwayFromZero);
            var unitPrice = Math.Round(baseUnitPrice * saleUnit.Conversion, 2, MidpointRounding.AwayFromZero);
            var lineTotal = Math.Round(unitPrice * line.Units, 2, MidpointRounding.AwayFromZero);
            var taxRate = product.TaxRate;
            var taxRateId = product.TaxRateId;
            var displayUnitId = saleUnit.IsBase ? (Guid?)null : saleUnit.Id;
            var displayQuantity = line.Units;

            // A line the invoice already carried keeps the invoice's money. The invoice is a document: what it
            // charged the customer is what the correction must still charge, and a shelf price that moved since
            // - a repricing, a supplier increase, a catalogue fix - must not silently reprice yesterday's sale.
            // The shelf still decides where the units come from; only the money comes from the invoice.
            var kept = carried?.FirstOrDefault(invoice =>
                invoice.MedicineId == product.Id);
            if (kept is not null)
            {
                carried!.Remove(kept);
                taxRate = kept.TaxRate;
                taxRateId = kept.TaxRateId;
                if (kept.BaseQuantity == baseQuantity)
                {
                    // The same quantity that was sold: the line is carried over untouched, so its own total and
                    // its own tax come back with it rather than being re-derived a piaster at a time.
                    unitPrice = kept.UnitPrice;
                    lineTotal = kept.LineTotal;
                    displayUnitId = kept.DisplayUnitId;
                    displayQuantity = kept.DisplayQuantity ?? baseQuantity;
                }
                else
                {
                    // The quantity was changed on the till. The price per base unit is the one the invoice
                    // charged, so the line keeps its price and the new quantity is what moves the total.
                    var perBaseUnit = kept.BaseQuantity > 0m ? kept.LineTotal / kept.BaseQuantity : kept.UnitPrice;
                    unitPrice = Math.Round(perBaseUnit * saleUnit.Conversion, 2, MidpointRounding.AwayFromZero);
                    lineTotal = Math.Round(unitPrice * line.Units, 2, MidpointRounding.AwayFromZero);
                }
            }

            // Selling price is tax-inclusive. The line keeps its own tax share before the invoice-level
            // discount; the header tax is computed on the discounted net below. Returns use the line's tax
            // share and the header discount factor, so a discounted VAT sale refunds exactly what was paid.
            var taxBeforeDiscount = kept is not null && kept.BaseQuantity == baseQuantity
                ? kept.TaxAmount
                : taxRate <= 0m
                    ? 0m
                    : Math.Round(lineTotal - (lineTotal / (1 + taxRate)), 2, MidpointRounding.AwayFromZero);
            var netAmount = lineTotal - taxBeforeDiscount;

            priced.Add(new PricedLine(allocations, product.Id, product.NameAr, product.NameEn, saleUnit.Id, baseQuantity,
                unitPrice, taxRateId, taxRate, netAmount, taxBeforeDiscount, lineTotal, displayUnitId, displayQuantity));
        }

        var subtotal = priced.Sum(line => line.NetAmount);

        var discountPercent = request.DiscountPercent ?? 0m;
        if (discountPercent < 0m || discountPercent > 100m)
        {
            return (null, SaleWriteResult.Fail("INVALID_REQUEST", "The discount percent must be between 0 and 100."));
        }

        // A discount is money the owner gives away, so it is a permission, not a free text box. Up to the
        // configured cashier cap anyone at the till may apply it; above the cap needs sales.discount.
        if (discountPercent > 0m)
        {
            var cap = await DiscountCapAsync(request.BranchId, cancellationToken);
            if (discountPercent > cap &&
                !await InProcessPermissions.HasAsync(db, request.UserId, InProcessPermissions.SalesDiscount,
                    cancellationToken))
            {
                return (null, SaleWriteResult.Fail("FORBIDDEN",
                    $"A discount above {cap:0.##}% needs the sales.discount permission."));
            }
        }

        var discountAmount = Math.Round(subtotal * discountPercent / 100m, 2, MidpointRounding.AwayFromZero);
        if (discountAmount > subtotal)
        {
            return (null, SaleWriteResult.Fail("INVALID_REQUEST", "The discount cannot exceed the subtotal."));
        }

        // The invoice discount lowers the taxable base too: VAT is charged on what the customer actually
        // pays for the goods, not on the pre-discount shelf price.
        var discountFactor = subtotal > 0m ? (subtotal - discountAmount) / subtotal : 1m;
        var taxTotal = priced.Sum(line =>
            Math.Round(line.TaxBeforeDiscount * discountFactor, 2, MidpointRounding.AwayFromZero));
        var total = subtotal - discountAmount + taxTotal;

        // Cash rounding, when the pharmacy has switched it on: the till cannot give a five-piaster coin, so the
        // total is rounded to the increment and the difference is a rounding amount. It has to be on the sale
        // row and in the entry, or the entry stops balancing and the sale cannot be completed at all.
        var roundingAmount = 0m;
        var increment = await CashRoundingIncrementAsync(request.BranchId, cancellationToken);
        var paidInCash = request.Payments.Any(payment =>
            string.Equals(payment.Method?.Trim(), "CASH", StringComparison.OrdinalIgnoreCase)
            && (payment.Amount > 0m || payment.TenderedAmount > 0m));
        if (increment > 0m && paidInCash)
        {
            var rounded = Math.Round(total / increment, MidpointRounding.AwayFromZero) * increment;
            rounded = Math.Round(rounded, 2, MidpointRounding.AwayFromZero);
            roundingAmount = Math.Round(rounded - total, 2, MidpointRounding.AwayFromZero);
            total = rounded;
        }

        // Allocate each tender against what is still owed. Cash may be over-tendered (the excess is change);
        // the other tenders are exact, and zero tenders never become a payment row because the schema refuses
        // a zero payment.
        var remaining = total;
        var appliedPayments = new List<AppliedPayment>();
        foreach (var payment in request.Payments)
        {
            var method = payment.Method?.Trim().ToUpperInvariant() ?? string.Empty;
            if (!AllowedTenders.Contains(method))
            {
                return (null, SaleWriteResult.Fail("INVALID_TENDER",
                    $"{payment.Method} is not a tender this till accepts. Use cash, InstaPay, wallet or credit."));
            }

            if (payment.Amount < 0 || payment.TenderedAmount < 0 || payment.ChangeAmount < 0)
            {
                return (null, SaleWriteResult.Fail("INVALID_REQUEST", "A payment cannot be negative."));
            }

            var requested = Math.Round(payment.Amount, 2, MidpointRounding.AwayFromZero);
            if (requested == 0m && (payment.TenderedAmount ?? 0m) == 0m)
            {
                continue;
            }

            if (method == "CASH")
            {
                decimal applied;
                decimal tendered;
                if (payment.TenderedAmount is { } explicitTendered)
                {
                    applied = requested;
                    tendered = Math.Round(explicitTendered, 2, MidpointRounding.AwayFromZero);
                    if (applied <= 0m)
                    {
                        return (null, SaleWriteResult.Fail("INVALID_REQUEST", "A payment must be greater than zero."));
                    }

                    if (tendered < applied)
                    {
                        return (null, SaleWriteResult.Fail("INVALID_REQUEST",
                            "The cash tendered cannot be less than the amount applied to the sale."));
                    }

                    if (applied > remaining)
                    {
                        return (null, SaleWriteResult.Fail("INVALID_REQUEST", "The payments exceed the total due."));
                    }
                }
                else
                {
                    tendered = requested;
                    if (tendered <= 0m)
                    {
                        continue;
                    }

                    if (remaining <= 0m)
                    {
                        return (null, SaleWriteResult.Fail("INVALID_REQUEST", "The payments exceed the total due."));
                    }

                    applied = Math.Min(tendered, remaining);
                }

                var change = Math.Round(tendered - applied, 2, MidpointRounding.AwayFromZero);
                if (payment.ChangeAmount is { } declaredChange &&
                    Math.Abs(declaredChange - change) > 0.005m)
                {
                    return (null, SaleWriteResult.Fail("INVALID_REQUEST",
                        "The change does not match the cash tendered and the amount applied."));
                }

                remaining -= applied;
                appliedPayments.Add(new AppliedPayment(method, applied, tendered, change));
            }
            else
            {
                if (payment.TenderedAmount is { } tendered &&
                    Math.Round(tendered, 2, MidpointRounding.AwayFromZero) != requested)
                {
                    return (null, SaleWriteResult.Fail("INVALID_REQUEST", "Only a cash payment can be over-tendered."));
                }

                if (payment.ChangeAmount is > 0m)
                {
                    return (null, SaleWriteResult.Fail("INVALID_REQUEST", "Only a cash payment can have change."));
                }

                var applied = requested;
                if (applied <= 0m)
                {
                    continue;
                }

                if (applied > remaining)
                {
                    return (null, SaleWriteResult.Fail("INVALID_REQUEST", "The payments exceed the total due."));
                }

                remaining -= applied;
                appliedPayments.Add(new AppliedPayment(method, applied, applied, 0m));
            }
        }

        var paid = appliedPayments.Sum(payment => payment.Applied);
        if (paid < total)
        {
            return (null, SaleWriteResult.Fail("INVALID_REQUEST",
                $"The payments cover {paid:0.00} of the {total:0.00} total."));
        }

        var creditAmount = appliedPayments
            .Where(payment => payment.Method == "CREDIT")
            .Sum(payment => payment.Applied);
        var nonCreditPaid = appliedPayments
            .Where(payment => payment.Method != "CREDIT")
            .Sum(payment => payment.Applied);
        var amountDue = Math.Min(creditAmount, total);
        var paymentStatus = amountDue <= 0m ? "PAID" : nonCreditPaid > 0m ? "PARTIALLY_PAID" : "UNPAID";

        if (creditAmount > 0m)
        {
            if (request.CustomerId is null)
            {
                return (null, SaleWriteResult.Fail(CreditPolicy.CustomerRequired, CreditPolicy.CustomerRequiredMessage));
            }

            var customer = await db.Database.SqlQuery<CustomerCreditState>($"""
                SELECT c.id AS "Id", c.credit_limit AS "CreditLimit", c.is_blacklisted AS "IsBlacklisted"
                FROM customers c WHERE c.id = {request.CustomerId.Value} AND c.deleted_at IS NULL
                """).FirstOrDefaultAsync(cancellationToken);

            if (customer is null)
            {
                return (null, SaleWriteResult.Fail("NOT_FOUND", "The customer does not exist."));
            }

            if (customer.IsBlacklisted)
            {
                return (null, SaleWriteResult.Fail(CreditPolicy.CustomerBlacklisted, CreditPolicy.CustomerBlacklistedMessage));
            }

            var balanceBefore = await LedgerBalanceAsync(request.CustomerId.Value, cancellationToken);
            // Never below zero: a customer 380 over a 0 limit has nothing left, and the message says 0.00
            // rather than -380.00, which is the figure the till used to show them.
            var remainingCredit = CreditPolicy.Available(customer.CreditLimit, balanceBefore);
            if (CreditPolicy.Refuse(creditAmount, true, false, remainingCredit) is { } overLimit)
            {
                return (null, SaleWriteResult.Fail(overLimit,
                    $"The customer has {remainingCredit:0.00} of credit left and {creditAmount:0.00} was put on account."));
            }
        }


        return (new PricedSale(priced, appliedPayments, subtotal, discountAmount, discountPercent, taxTotal,
            roundingAmount, total, amountDue, paymentStatus, creditAmount), null);
    }

    /// <summary>What one sale costs and how it is paid, worked out from the shelf and the request.</summary>
    private sealed record PricedSale(List<PricedLine> Lines, List<AppliedPayment> Payments, decimal Subtotal,
        decimal DiscountAmount, decimal DiscountPercent, decimal TaxTotal, decimal RoundingAmount, decimal Total,
        decimal AmountDue, string PaymentStatus, decimal CreditAmount);

    /// <summary>
    /// One sale as the till can correct it, read by the number printed on the customer's copy. The three facts
    /// that decide whether it may be corrected at all come back with it, because the screen has to be able to say
    /// which one stands in the way rather than a generic refusal.
    /// </summary>
    public async Task<SaleEditDetail?> FindForEditAsync(Guid branchId, string invoiceNumber,
        CancellationToken cancellationToken = default)
    {
        var wanted = (invoiceNumber ?? string.Empty).Trim();
        if (wanted.Length == 0)
        {
            return null;
        }

        var header = await db.Database.SqlQuery<SaleEditHeader>($"""
            SELECT s.id AS "SaleId", s.invoice_number AS "InvoiceNumber", s.cash_session_id AS "ShiftId",
                   cs.status AS "ShiftStatus", s.customer_id AS "CustomerId",
                   s.discount_percent AS "DiscountPercent", s.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM sale_items i WHERE i.sale_id = s.id AND i.returned_quantity > 0)
                       AS "ReturnedItems",
                   (SELECT count(*)::int FROM sale_prescriptions p WHERE p.sale_id = s.id) AS "Prescriptions"
            FROM sales s
            JOIN cash_sessions cs ON cs.id = s.cash_session_id
            WHERE s.branch_id = {branchId} AND s.invoice_number = {wanted} AND s.status = 'COMPLETED'
            ORDER BY s.sale_date DESC
            LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        if (header is null)
        {
            return null;
        }

        // One line per sold item, carrying the batch and the unit it was sold in so the till can put it back on
        // the cart exactly as it was. A line taken from two batches keeps the larger slice, which is the batch a
        // correction of that line would be priced from again.
        var lines = await db.Database.SqlQuery<SaleEditLine>($"""
            SELECT i.medicine_id AS "ProductId", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   coalesce(m.units_per_pack, 1) AS "UnitsPerPack",
                   bs.batch_id AS "BatchId", b.batch_number AS "BatchNumber",
                   coalesce(b.expiration_date, DATE '2100-01-01') AS "ExpiryDate",
                   coalesce(i.display_unit_id, i.unit_id) AS "UnitId",
                   coalesce(i.display_quantity, i.quantity) AS "Units", i.quantity AS "Quantity",
                   i.unit_price AS "UnitPrice", i.line_total AS "LineTotal"
            FROM sale_items i
            JOIN medicines m ON m.id = i.medicine_id
            LEFT JOIN LATERAL (
                SELECT b.batch_id FROM sale_item_batches b
                WHERE b.sale_item_id = i.id ORDER BY b.quantity DESC LIMIT 1
            ) bs ON TRUE
            LEFT JOIN batches b ON b.id = bs.batch_id
            WHERE i.sale_id = {header.SaleId}
            ORDER BY i.id
            """).ToListAsync(cancellationToken);

        var payments = await db.Database.SqlQuery<SaleEditPayment>($"""
            SELECT payment_method AS "Method", amount AS "Amount", tendered_amount AS "TenderedAmount"
            FROM sale_payments WHERE sale_id = {header.SaleId} ORDER BY id
            """).ToListAsync(cancellationToken);

        return new SaleEditDetail(header.SaleId, header.InvoiceNumber, header.ShiftId, header.ShiftStatus,
            header.CustomerId, header.DiscountPercent, header.RowVersion, header.ReturnedItems > 0,
            header.Prescriptions > 0, lines, payments);
    }

    /// <summary>
    /// Corrects a posted sale, in one transaction: what the sale took comes back and what the corrected basket
    /// takes goes out, the entry it posted is reversed and marked, the charge on the customer's account is taken
    /// back before the corrected one is written, and the document's own lines and tenders are replaced. The
    /// invoice number, the shift and the customer's copy stay what they were.
    /// </summary>
    public async Task<SaleWriteResult> UpdateAsync(SaleEditRequest request,
        CancellationToken cancellationToken = default)
    {
        // Correcting a posted invoice is money, so it is a permission asked of the roles table, not a button
        // the screen can hide.
        if (!await InProcessPermissions.HasAsync(db, request.UserId, InProcessPermissions.SalesEdit,
                cancellationToken))
        {
            return SaleWriteResult.Fail("FORBIDDEN", "Correcting a posted sale needs the sales.edit permission.");
        }

        if (request.Lines.Count == 0)
        {
            return SaleWriteResult.Fail("INVALID_REQUEST", "A sale needs at least one line.");
        }

        // The invoice is taken under a lock, not read and then written. Two corrections of the same invoice at
        // once each put its stock back, each credited the customer and each posted a reversal - the shelf and
        // the books both carrying the sale twice - and two in sequence overwrote one another. The row is read
        // FOR UPDATE inside this transaction, and the version the caller was shown is held to it: the second
        // correction waits for the first to commit and is then refused, with the reason, instead of undoing it.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var sale = await db.Database.SqlQuery<SaleEditHeader>($"""
            SELECT s.id AS "SaleId", s.invoice_number AS "InvoiceNumber", s.cash_session_id AS "ShiftId",
                   cs.status AS "ShiftStatus", s.customer_id AS "CustomerId",
                   s.discount_percent AS "DiscountPercent", s.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM sale_items i WHERE i.sale_id = s.id AND i.returned_quantity > 0)
                       AS "ReturnedItems",
                   (SELECT count(*)::int FROM sale_prescriptions p WHERE p.sale_id = s.id) AS "Prescriptions"
            FROM sales s
            JOIN cash_sessions cs ON cs.id = s.cash_session_id
            WHERE s.id = {request.SaleId} AND s.branch_id = {request.BranchId} AND s.status = 'COMPLETED'
            FOR UPDATE OF s
            """).FirstOrDefaultAsync(cancellationToken);

        if (sale is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SaleWriteResult.Fail("NOT_FOUND", "No completed sale exists with this identifier for this branch.");
        }

        if (sale.RowVersion != request.ExpectedRowVersion)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SaleWriteResult.Fail("SALE_CHANGED",
                "This invoice was corrected after it was opened here. Nothing was changed; open it again to see "
                + "what it says now.");
        }

        // The three things a correction cannot undo, refused before anything moves. A return has already given
        // some of this sale back; a dispensed prescription owns the quantities that left the shelf; and a closed
        // shift has already had its drawer signed for, so a correction must not move that number afterwards.
        if (sale.ReturnedItems > 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SaleWriteResult.Fail("SALE_HAS_RETURN",
                "A return has already been taken against this invoice, so it cannot be corrected. Post another return instead.");
        }

        if (sale.Prescriptions > 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SaleWriteResult.Fail("SALE_HAS_PRESCRIPTION",
                "This invoice dispensed a prescription, so its lines cannot be rewritten. Correct it with a return.");
        }

        if (sale.ShiftStatus is not ("OPEN" or "REOPENED"))
        {
            await transaction.RollbackAsync(cancellationToken);
            return SaleWriteResult.Fail("SHIFT_CLOSED",
                "The shift that took this money is closed, so its drawer cannot be corrected. Correct it with a return.");
        }

        // What the sale wrote, read before anything is touched: the stock slices it took and the entry it posted.
        var oldSlices = await db.Database.SqlQuery<OldSaleSlice>($"""
            SELECT b.batch_id AS "BatchId", b.quantity AS "Quantity", b.unit_cost AS "UnitCost"
            FROM sale_item_batches b
            JOIN sale_items i ON i.id = b.sale_item_id
            WHERE i.sale_id = {request.SaleId}
            """).ToListAsync(cancellationToken);

        var oldEntryId = await db.Database.SqlQuery<Guid?>($"""
            SELECT id AS "Value" FROM journal_entries
            WHERE source_type = 'SALE' AND source_id = {request.SaleId} AND status = 'POSTED'
            ORDER BY posted_at DESC LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);

        // What this invoice still has on the customer's account, not what it first put there. Every correction
        // leaves its own rows against the same document, so summing the SALE rows alone counted the original
        // charge and the corrected one together: a second correction gave back more than the customer owed and
        // the credit-limit check then read a balance that was not there.
        var oldCharge = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(debit - credit), 0)::numeric AS "Value" FROM customer_ledger
            WHERE document_type IN ('SALE', 'SALE_CORRECTION') AND document_id = {request.SaleId}
            """).SingleAsync(cancellationToken);

        // 1. The stock the sale took goes back on the shelf, as a reversal: the ledger is append-only, so the
        //    correction is a movement of its own and the sale's own rows stay where they were written.
        foreach (var slice in oldSlices)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances
                SET on_hand = on_hand + {slice.Quantity}, row_version = row_version + 1, updated_at = NOW(),
                    updated_by = {request.UserId}
                WHERE batch_id = {slice.BatchId} AND branch_id = {request.BranchId}
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                             reference_type, reference_id, reason, created_by)
                VALUES ({request.BranchId}, {slice.BatchId}, 'REVERSAL', {slice.Quantity}, {slice.UnitCost},
                        'SALE', {request.SaleId}, {"Correction of " + sale.InvoiceNumber}, {request.UserId})
                """, cancellationToken);
        }

        // 2. The charge this sale put on a customer's account comes back before the corrected one is worked out,
        //    or a correction that keeps the same credit would be refused for credit it is about to give back.
        if (oldCharge > 0m && sale.CustomerId is { } oldCustomer)
        {
            var balanceNow = await LedgerBalanceAsync(oldCustomer, cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO customer_ledger (customer_id, branch_id, document_type, document_id, debit, credit,
                                             balance_after)
                VALUES ({oldCustomer}, {request.BranchId}, 'SALE_CORRECTION', {request.SaleId}, 0, {oldCharge},
                        {balanceNow - oldCharge})
                """, cancellationToken);
        }

        // 3. The corrected basket, priced by the same rules the till posts by - except for the money, which
        //    for a line the invoice already carried comes from the invoice itself.
        var carriedLines = await db.Database.SqlQuery<CarriedLineMoney>($"""
            SELECT i.medicine_id AS "MedicineId", i.quantity AS "BaseQuantity", i.unit_price AS "UnitPrice",
                   i.tax_rate AS "TaxRate", i.tax_rate_id AS "TaxRateId", i.tax_amount AS "TaxAmount",
                   i.line_total AS "LineTotal", i.display_unit_id AS "DisplayUnitId",
                   coalesce(i.display_quantity, i.quantity) AS "DisplayQuantity"
            FROM sale_items i WHERE i.sale_id = {request.SaleId} ORDER BY i.id
            """).ToListAsync(cancellationToken);

        var pricingRequest = new SaleWriteRequest(sale.ShiftId, request.BranchId, request.UserId, request.Lines,
            request.Payments, PrescriptionId: null, DiscountPercent: request.DiscountPercent,
            CustomerId: request.CustomerId);
        var (priced, refusal) = await PriceAsync(pricingRequest, cancellationToken, carriedLines);
        if (priced is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return refusal ?? SaleWriteResult.Fail("INVALID_REQUEST", "The corrected sale could not be priced.");
        }

        // 4. The books: the entry the sale posted is reversed line for line as an entry of its own, so the trial
        //    balance carries both the entry and its correction rather than a deleted row. The original is left
        //    exactly as it was posted - the grants revoke UPDATE on the journal for the application role, which
        //    is the schema saying an entry is never edited - so the pair is found by its source, not by a flag.
        var journal = new JournalWriter(db);
        if (oldEntryId is { } oldEntry && oldEntry != Guid.Empty)
        {
            var posted = await db.Database.SqlQuery<JournalReversalLine>($"""
                SELECT a.account_code AS "AccountCode", l.debit AS "Debit", l.credit AS "Credit"
                FROM journal_lines l JOIN accounts a ON a.id = l.account_id
                WHERE l.journal_entry_id = {oldEntry}
                """).ToListAsync(cancellationToken);

            if (posted.Count > 0)
            {
                var reversed = posted
                    .Select(line => new JournalLine(line.AccountCode, line.Credit, line.Debit,
                        "Correction of " + sale.InvoiceNumber))
                    .ToList();
                await journal.PostAsync(request.BranchId, request.UserId, "SALE_CORRECTION", request.SaleId,
                    "Reversal of invoice " + sale.InvoiceNumber, reversed, cancellationToken);
            }
        }

        // 5. The document itself. Its lines and tenders are the invoice, not a ledger: they are replaced.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM sale_item_batches
            WHERE sale_item_id IN (SELECT id FROM sale_items WHERE sale_id = {request.SaleId})
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM sale_items WHERE sale_id = {request.SaleId}
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM sale_payments WHERE sale_id = {request.SaleId}
            """, cancellationToken);

        var lineResults = new List<SaleWriteLineResult>();
        foreach (var line in priced.Lines)
        {
            var itemId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sale_items (id, sale_id, medicine_id, unit_id, display_unit_id, display_quantity,
                                        quantity, unit_price, tax_rate_id, tax_rate, tax_amount, line_total)
                VALUES ({itemId}, {request.SaleId}, {line.ProductId}, {line.UnitId}, {line.DisplayUnitId},
                        {line.DisplayQuantity}, {line.Quantity}, {line.UnitPrice}, {line.TaxRateId}, {line.TaxRate},
                        {line.TaxBeforeDiscount}, {line.LineTotal})
                """, cancellationToken);

            foreach (var slice in line.Slices)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO sale_item_batches (sale_item_id, batch_id, quantity, unit_cost)
                    VALUES ({itemId}, {slice.BatchId}, {slice.Quantity}, {slice.UnitCost})
                    """, cancellationToken);

                var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE stock_balances
                    SET on_hand = on_hand - {slice.Quantity}, row_version = row_version + 1, updated_at = NOW(),
                        updated_by = {request.UserId}
                    WHERE batch_id = {slice.BatchId} AND branch_id = {request.BranchId} AND on_hand >= {slice.Quantity}
                    """, cancellationToken);

                if (affected == 0)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return SaleWriteResult.Fail("OUT_OF_STOCK", "The stock changed while the correction was being saved.");
                }

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                                 reference_type, reference_id, created_by)
                    VALUES ({request.BranchId}, {slice.BatchId}, 'SALE', {-slice.Quantity}, {slice.UnitCost}, 'SALE',
                            {request.SaleId}, {request.UserId})
                    """, cancellationToken);
            }

            lineResults.Add(new SaleWriteLineResult(itemId, line.ProductId, line.NameAr, line.NameEn,
                line.DisplayQuantity, line.UnitPrice, line.LineTotal));
        }

        foreach (var payment in priced.Payments)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sale_payments (sale_id, cash_session_id, payment_method, amount, tendered_amount,
                                           change_amount, received_by)
                VALUES ({request.SaleId}, {sale.ShiftId}, {payment.Method}, {payment.Applied}, {payment.Tendered},
                        {payment.Change}, {request.UserId})
                """, cancellationToken);
        }

        // 6. The corrected charge on the customer's account, and the header the customer's copy was printed from.
        if (priced.CreditAmount > 0m && request.CustomerId is { } customerId)
        {
            var lockedLimit = await db.Database.SqlQuery<decimal>($"""
                SELECT c.credit_limit AS "Value" FROM customers c WHERE c.id = {customerId} FOR UPDATE
                """).SingleAsync(cancellationToken);
            var balanceNow = await LedgerBalanceAsync(customerId, cancellationToken);
            var remainingNow = CreditPolicy.Available(lockedLimit, balanceNow);
            if (CreditPolicy.Refuse(priced.CreditAmount, true, false, remainingNow) is { } overLimitNow)
            {
                await transaction.RollbackAsync(cancellationToken);
                return SaleWriteResult.Fail(overLimitNow,
                    $"The customer has {remainingNow:0.00} of credit left and {priced.CreditAmount:0.00} was put on account.");
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO customer_ledger (customer_id, branch_id, document_type, document_id, debit, credit,
                                             balance_after)
                VALUES ({customerId}, {request.BranchId}, 'SALE', {request.SaleId}, {priced.CreditAmount}, 0,
                        {balanceNow + priced.CreditAmount})
                """, cancellationToken);
        }

        var headerUpdated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE sales
            SET customer_id = {request.CustomerId}, subtotal = {priced.Subtotal},
                discount_amount = {priced.DiscountAmount}, discount_percent = {priced.DiscountPercent},
                tax_amount = {priced.TaxTotal}, rounding_amount = {priced.RoundingAmount},
                total_amount = {priced.Total}, amount_due = {priced.AmountDue},
                payment_status = {priced.PaymentStatus}, row_version = row_version + 1
            WHERE id = {request.SaleId} AND row_version = {request.ExpectedRowVersion}
            """, cancellationToken);

        if (headerUpdated == 0)
        {
            // The lock above already holds the row, so this is the belt to that braces: a caller whose version
            // did not match is refused rather than allowed to write the last step of somebody else's correction.
            await transaction.RollbackAsync(cancellationToken);
            return SaleWriteResult.Fail("SALE_CHANGED",
                "This invoice was corrected after it was opened here. Nothing was changed; open it again to see "
                + "what it says now.");
        }

        var cost = priced.Lines.Sum(line => line.Slices.Sum(slice => slice.UnitCost * slice.Quantity));
        var correctedLines = SaleJournalLines(priced, sale.InvoiceNumber, cost);
        if (correctedLines.Any(line => line.Debit != 0m || line.Credit != 0m))
        {
            await journal.PostAsync(request.BranchId, request.UserId, "SALE", request.SaleId,
                "Sale " + sale.InvoiceNumber + " (corrected)", correctedLines, cancellationToken);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audit_logs (branch_id, user_id, action, entity_name, entity_id, new_values, result)
            VALUES ({request.BranchId}, {request.UserId}, 'SALE_CORRECTED', 'SALE', {request.SaleId},
                    jsonb_build_object('invoiceNumber', {sale.InvoiceNumber}, 'totalAmount', {priced.Total},
                                       'paymentStatus', {priced.PaymentStatus}, 'amountDue', {priced.AmountDue}),
                    'SUCCESS')
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return new SaleWriteResult(true, sale.SaleId, sale.InvoiceNumber, priced.Subtotal, priced.DiscountAmount,
            priced.TaxTotal, priced.Total, lineResults);
    }

    /// <summary>
    /// The entry a sale posts: each tender's account against the revenue, the VAT and the rounding, with the cost
    /// of what left the shelf. Posting a sale and correcting one both come through here, so the two cannot post
    /// the same invoice differently.
    /// </summary>
    private static List<JournalLine> SaleJournalLines(PricedSale priced, string invoiceNumber, decimal cost)
    {
        var lines = new List<JournalLine>();
        foreach (var payment in priced.Payments.Where(payment => payment.Applied > 0m))
        {
            lines.Add(new JournalLine(TenderAccount(payment.Method), payment.Applied, 0m, "Sale " + invoiceNumber));
        }

        lines.Add(new JournalLine(JournalWriter.SalesRevenue, 0m, priced.Subtotal - priced.DiscountAmount,
            "Sale " + invoiceNumber));
        lines.Add(new JournalLine(JournalWriter.OutputVat, 0m, priced.TaxTotal, "VAT on " + invoiceNumber));

        var rounding = Math.Round(priced.Total - (priced.Subtotal - priced.DiscountAmount + priced.TaxTotal), 2,
            MidpointRounding.AwayFromZero);
        if (rounding > 0m)
        {
            lines.Add(new JournalLine(JournalWriter.RoundingIncome, 0m, rounding, "Rounding on " + invoiceNumber));
        }
        else if (rounding < 0m)
        {
            lines.Add(new JournalLine(JournalWriter.RoundingExpense, -rounding, 0m, "Rounding on " + invoiceNumber));
        }

        if (cost > 0m)
        {
            lines.Add(new JournalLine(JournalWriter.CostOfGoodsSold, cost, 0m, "Cost of " + invoiceNumber));
            lines.Add(new JournalLine(JournalWriter.Inventory, 0m, cost, "Cost of " + invoiceNumber));
        }

        return lines;
    }

    /// <summary>One line of the invoice being corrected, as it was posted: its quantity and the money it charged.</summary>
    private sealed record CarriedLineMoney(Guid MedicineId, decimal BaseQuantity, decimal UnitPrice, decimal TaxRate,
        Guid TaxRateId, decimal TaxAmount, decimal LineTotal, Guid? DisplayUnitId, decimal? DisplayQuantity);

    private sealed record SaleEditHeader(Guid SaleId, string InvoiceNumber, Guid ShiftId, string ShiftStatus,
        Guid? CustomerId, decimal DiscountPercent, int RowVersion, int ReturnedItems, int Prescriptions);

    private sealed record OldSaleSlice(Guid BatchId, decimal Quantity, decimal UnitCost);

    private sealed record JournalReversalLine(string AccountCode, decimal Debit, decimal Credit);
}
