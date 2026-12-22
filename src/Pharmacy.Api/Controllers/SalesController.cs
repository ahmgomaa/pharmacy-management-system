using System.Text.Json;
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
public sealed class SalesController(PmsDbContext db, ICurrentRequestContext requestContext) : ControllerBase
{
    [HttpPost("/sales")]
    [RequirePermission("sales.create")]
    public async Task<IActionResult> Create([FromBody] SaleRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        if (request.Lines.Count == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A sale needs at least one line.");
        }

        var branchId = requestContext.BranchId.Value;
        var shift = await db.Database.SqlQuery<ShiftState>($"""
            SELECT s.id AS "Id", s.register_id AS "RegisterId", s.status AS "Status"
            FROM cash_sessions s
            WHERE s.id = {request.ShiftId} AND s.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (shift is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No shift exists with this identifier for this branch.");
        }

        if (shift.Status != "OPEN")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "SHIFT_CLOSED", "The shift is not open.");
        }

        var pricing = await PriceAsync(branchId, request.Lines, request.Payments, request.DiscountPercent ?? 0m,
            request.CustomerId, request.PrescriptionId, null, 0m, cancellationToken);

        if (pricing.Failure is { } failure)
        {
            return this.ProblemWithCode(failure.Status, failure.Code, failure.Detail);
        }

        var cart = pricing.Cart!;
        var lines = cart.Lines;
        var subtotal = cart.Subtotal;
        var taxTotal = cart.TaxTotal;
        var discountAmount = cart.DiscountAmount;
        var discountPercent = cart.DiscountPercent;
        var total = cart.Total;
        var creditAmount = request.Payments
            .Where(x => string.Equals(x.Method, "CREDIT", StringComparison.OrdinalIgnoreCase))
            .Sum(x => x.Amount);

        var paid = request.Payments.Sum(x => x.Amount);
        if (paid < total)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                $"The payments cover {paid:0.00} of the {total:0.00} total.");
        }

        var saleId = request.SaleId ?? Guid.NewGuid();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var periodKey = DateTime.UtcNow.Year.ToString();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO number_sequences (document_type, branch_id, period_key, prefix, last_value)
            VALUES ('SALE', {branchId}, {periodKey}, 'INV-', 1)
            ON CONFLICT (document_type, branch_id, period_key)
            DO UPDATE SET last_value = number_sequences.last_value + 1
            """, cancellationToken);

        var sequence = await db.Database.SqlQuery<long>($"""
            SELECT last_value AS "Value"
            FROM number_sequences
            WHERE document_type = 'SALE' AND branch_id = {branchId} AND period_key = {periodKey}
            """).SingleAsync(cancellationToken);

        var invoiceNumber = $"INV-{DateTime.UtcNow.Year}-{sequence:D6}";

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sales (id, invoice_number, branch_id, register_id, cash_session_id, cashier_id, customer_id,
                               subtotal, discount_amount, discount_percent, tax_amount, rounding_amount, total_amount,
                               amount_due, payment_status, status, posted_at)
            VALUES ({saleId}, {invoiceNumber}, {branchId}, {shift.RegisterId}, {shift.Id}, {requestContext.UserId.Value}, {request.CustomerId},
                    {subtotal}, {discountAmount}, {discountPercent}, {taxTotal}, 0, {total}, 0, 'PAID', 'COMPLETED', NOW())
            """, cancellationToken);

        foreach (var line in lines)
        {
            var itemId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sale_items (id, sale_id, medicine_id, unit_id, display_unit_id, display_quantity, quantity,
                                        unit_price, tax_rate_id, tax_rate, tax_amount, line_total)
                VALUES ({itemId}, {saleId}, {line.ProductId}, {line.UnitId}, {line.DisplayUnitId}, {line.DisplayQuantity},
                        {line.Quantity}, {line.UnitPrice}, {line.TaxRateId}, {line.TaxRate}, {line.TaxAmount}, {line.LineTotal})
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sale_item_batches (sale_item_id, batch_id, quantity, unit_cost)
                VALUES ({itemId}, {line.BatchId}, {line.Quantity}, {line.UnitCost})
                """, cancellationToken);

            var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances
                SET on_hand = on_hand - {line.Quantity}, row_version = row_version + 1
                WHERE batch_id = {line.BatchId} AND branch_id = {branchId} AND on_hand >= {line.Quantity}
                """, cancellationToken);

            if (affected == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return this.ProblemWithCode(StatusCodes.Status409Conflict, "OUT_OF_STOCK", "The stock changed while the sale was being saved.");
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                             reference_type, reference_id, created_by)
                VALUES ({branchId}, {line.BatchId}, 'SALE', {-line.Quantity}, {line.UnitCost}, 'SALE', {saleId},
                        {requestContext.UserId.Value})
                """, cancellationToken);
        }

        foreach (var payment in request.Payments)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sale_payments (sale_id, cash_session_id, payment_method, amount, received_by)
                VALUES ({saleId}, {shift.Id}, {payment.Method.ToUpperInvariant()}, {payment.Amount}, {requestContext.UserId.Value})
                """, cancellationToken);
        }

        if (creditAmount > 0m && request.CustomerId is not null)
        {
            // Lock the customer row so two tills cannot both spend the same remaining credit, then re-read
            // the balance inside the lock before writing the receivable.
            await db.Database.SqlQuery<Guid>($"""
                SELECT c.id AS "Value" FROM customers c WHERE c.id = {request.CustomerId.Value} FOR UPDATE
                """).SingleAsync(cancellationToken);

            var balanceNow = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(debit - credit), 0)::numeric AS "Value"
                FROM customer_ledger WHERE customer_id = {request.CustomerId.Value}
                """).SingleAsync(cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO customer_ledger (customer_id, branch_id, document_type, document_id, debit, credit, balance_after)
                VALUES ({request.CustomerId.Value}, {branchId}, 'SALE', {saleId}, {creditAmount}, 0, {balanceNow + creditAmount})
                """, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return CreatedAtAction(nameof(Get), new { id = saleId }, await LoadAsync(saleId, cancellationToken));
    }

    /// <summary>
    /// Edits a posted invoice in place. The lines are re-priced through the same rule as a new sale, the stock
    /// the invoice held is released before the new lines are taken, and the before and after totals go to the
    /// audit log. An invoice that has a return against it, or that is not completed, is refused rather than
    /// quietly rewritten.
    /// </summary>
    [HttpPut("/sales/{id:guid}")]
    [RequirePermission("sales.create")]
    public async Task<IActionResult> Update(Guid id, [FromBody] SaleEditRequest request, CancellationToken cancellationToken)
    {
        if (requestContext.UserId is null || requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A signed-in user and a branch are required.");
        }

        if (request.Lines.Count == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A sale needs at least one line.");
        }

        var branchId = requestContext.BranchId.Value;
        var sale = await db.Database.SqlQuery<SaleEditState>($"""
            SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber", s.status AS "Status",
                   s.customer_id AS "CustomerId", s.subtotal AS "Subtotal",
                   s.discount_percent AS "DiscountPercent", s.discount_amount AS "DiscountAmount",
                   s.total_amount AS "TotalAmount"
            FROM sales s
            WHERE s.id = {id} AND s.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

        if (sale is null)
        {
            return this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No sale exists with this identifier.");
        }

        if (sale.Status != "COMPLETED")
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "SALE_NOT_EDITABLE",
                $"Invoice {sale.InvoiceNumber} is {sale.Status.ToLowerInvariant()} and cannot be edited.");
        }

        var returns = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM sales_returns
            WHERE original_sale_id = {id} AND status <> 'CANCELLED'
            """).SingleAsync(cancellationToken);

        if (returns > 0)
        {
            return this.ProblemWithCode(StatusCodes.Status409Conflict, "SALE_HAS_RETURNS",
                $"Invoice {sale.InvoiceNumber} has a return against it, so its lines can no longer be changed.");
        }

        // What the invoice holds today, so its own units can go back on the shelf before the new lines are priced.
        var held = await db.Database.SqlQuery<HeldBatch>($"""
            SELECT sib.batch_id AS "BatchId", sum(sib.quantity)::numeric AS "Units"
            FROM sale_item_batches sib
            JOIN sale_items si ON si.id = sib.sale_item_id
            WHERE si.sale_id = {id}
            GROUP BY sib.batch_id
            """).ToListAsync(cancellationToken);

        var restock = held.ToDictionary(row => row.BatchId, row => row.Units);
        var oldCredit = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(amount), 0)::numeric AS "Value"
            FROM sale_payments
            WHERE sale_id = {id} AND payment_method = 'CREDIT'
            """).SingleAsync(cancellationToken);

        var customerId = request.CustomerId ?? sale.CustomerId;
        var pricing = await PriceAsync(branchId, request.Lines, request.Payments, request.DiscountPercent ?? sale.DiscountPercent,
            customerId, request.PrescriptionId, restock, oldCredit, cancellationToken);

        if (pricing.Failure is { } failure)
        {
            return this.ProblemWithCode(failure.Status, failure.Code, failure.Detail);
        }

        var cart = pricing.Cart!;
        var paid = request.Payments.Sum(x => x.Amount);
        if (paid < cart.Total)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                $"The payments cover {paid:0.00} of the {cart.Total:0.00} total.");
        }

        var newCredit = request.Payments
            .Where(x => string.Equals(x.Method, "CREDIT", StringComparison.OrdinalIgnoreCase))
            .Sum(x => x.Amount);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        foreach (var (batchId, units) in restock)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances
                SET on_hand = on_hand + {units}, row_version = row_version + 1
                WHERE batch_id = {batchId} AND branch_id = {branchId}
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                             reference_id, reason, created_by)
                VALUES ({branchId}, {batchId}, 'REVERSAL', {units}, 'SALE', {id},
                        'Invoice edited: the previous lines were released', {requestContext.UserId.Value})
                """, cancellationToken);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM sale_payments WHERE sale_id = {id}
            """, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM sale_item_batches
            WHERE sale_item_id IN (SELECT id FROM sale_items WHERE sale_id = {id})
            """, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM sale_items WHERE sale_id = {id}
            """, cancellationToken);

        foreach (var line in cart.Lines)
        {
            var itemId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sale_items (id, sale_id, medicine_id, unit_id, display_unit_id, display_quantity, quantity,
                                        unit_price, tax_rate_id, tax_rate, tax_amount, line_total)
                VALUES ({itemId}, {id}, {line.ProductId}, {line.UnitId}, {line.DisplayUnitId}, {line.DisplayQuantity},
                        {line.Quantity}, {line.UnitPrice}, {line.TaxRateId}, {line.TaxRate}, {line.TaxAmount}, {line.LineTotal})
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sale_item_batches (sale_item_id, batch_id, quantity, unit_cost)
                VALUES ({itemId}, {line.BatchId}, {line.Quantity}, {line.UnitCost})
                """, cancellationToken);

            var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stock_balances
                SET on_hand = on_hand - {line.Quantity}, row_version = row_version + 1
                WHERE batch_id = {line.BatchId} AND branch_id = {branchId} AND on_hand >= {line.Quantity}
                """, cancellationToken);

            if (affected == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return this.ProblemWithCode(StatusCodes.Status409Conflict, "OUT_OF_STOCK",
                    "The stock changed while the invoice was being saved.");
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                             reference_type, reference_id, reason, created_by)
                VALUES ({branchId}, {line.BatchId}, 'SALE', {-line.Quantity}, {line.UnitCost}, 'SALE', {id},
                        'Invoice edited', {requestContext.UserId.Value})
                """, cancellationToken);
        }

        foreach (var payment in request.Payments)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO sale_payments (sale_id, cash_session_id, payment_method, amount, received_by)
                SELECT {id}, s.cash_session_id, {payment.Method.ToUpperInvariant()}, {payment.Amount}, {requestContext.UserId.Value}
                FROM sales s WHERE s.id = {id}
                """, cancellationToken);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE sales
            SET subtotal = {cart.Subtotal}, discount_percent = {cart.DiscountPercent},
                discount_amount = {cart.DiscountAmount}, tax_amount = {cart.TaxTotal},
                total_amount = {cart.Total}, amount_due = 0, payment_status = 'PAID',
                customer_id = {customerId}, row_version = row_version + 1
            WHERE id = {id}
            """, cancellationToken);

        var creditDelta = newCredit - oldCredit;
        if (creditDelta != 0m && customerId is not null)
        {
            await db.Database.SqlQuery<Guid>($"""
                SELECT c.id AS "Value" FROM customers c WHERE c.id = {customerId.Value} FOR UPDATE
                """).SingleAsync(cancellationToken);

            var balanceNow = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(debit - credit), 0)::numeric AS "Value"
                FROM customer_ledger WHERE customer_id = {customerId.Value}
                """).SingleAsync(cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO customer_ledger (customer_id, branch_id, document_type, document_id, debit, credit, balance_after)
                VALUES ({customerId.Value}, {branchId}, 'SALE', {id},
                        {Math.Max(creditDelta, 0m)}, {Math.Max(-creditDelta, 0m)}, {balanceNow + creditDelta})
                """, cancellationToken);
        }

        var oldValues = JsonSerializer.Serialize(new
        {
            invoiceNumber = sale.InvoiceNumber,
            subtotal = sale.Subtotal,
            discountPercent = sale.DiscountPercent,
            discountAmount = sale.DiscountAmount,
            totalAmount = sale.TotalAmount,
            credit = oldCredit,
            lines = held.Select(row => new { batchId = row.BatchId, units = row.Units })
        });
        var newValues = JsonSerializer.Serialize(new
        {
            invoiceNumber = sale.InvoiceNumber,
            subtotal = cart.Subtotal,
            discountPercent = cart.DiscountPercent,
            discountAmount = cart.DiscountAmount,
            totalAmount = cart.Total,
            credit = newCredit,
            lines = cart.Lines.Select(line => new { batchId = line.BatchId, units = line.DisplayQuantity, unitPrice = line.UnitPrice })
        });

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audit_logs (branch_id, user_id, action, entity_name, entity_id, old_values, new_values, result)
            VALUES ({branchId}, {requestContext.UserId.Value}, 'SALE_EDIT', 'sales', {id},
                    {oldValues}::jsonb, {newValues}::jsonb, 'SUCCESS')
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return Ok(await LoadAsync(id, cancellationToken));
    }

    /// <summary>
    /// Prices a cart the way the till posts it. A new sale and an edited invoice go through the same rule; the
    /// edit passes back the units the invoice already holds, so its own stock can be reused, and the credit
    /// already on the invoice, so the customer's remaining limit is not counted twice.
    /// </summary>
    private async Task<(PricedCart? Cart, PricingFailure? Failure)> PriceAsync(
        Guid branchId,
        IReadOnlyList<SaleLineRequest> requestLines,
        IReadOnlyList<SalePaymentRequest> payments,
        decimal discountPercent,
        Guid? customerId,
        Guid? prescriptionId,
        IReadOnlyDictionary<Guid, decimal>? restock,
        decimal creditOnThisInvoice,
        CancellationToken cancellationToken)
    {
        var lines = new List<PricedLine>();
        foreach (var line in requestLines)
        {
            if (line.Units <= 0)
            {
                return Refuse(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Every line needs a positive unit count.");
            }

            var batch = await db.Database.SqlQuery<BatchState>($"""
                SELECT b.id AS "Id", b.medicine_id AS "ProductId", b.expiration_date AS "ExpiryDate",
                       b.expiry_precision AS "ExpiryPrecision", b.status AS "Status", b.effective_unit_cost AS "UnitCost"
                FROM batches b
                WHERE b.id = {line.BatchId}
                """).FirstOrDefaultAsync(cancellationToken);

            if (batch is null)
            {
                return Refuse(StatusCodes.Status404NotFound, "NOT_FOUND", "A line points at a batch that does not exist.");
            }

            if (batch.Status is not ("ACTIVE"))
            {
                return Refuse(StatusCodes.Status409Conflict, "BATCH_EXPIRED", "The batch is not sellable.");
            }

            var sellableUntil = batch.ExpiryPrecision == "MONTH"
                ? new DateOnly(batch.ExpiryDate.Year, batch.ExpiryDate.Month, DateTime.DaysInMonth(batch.ExpiryDate.Year, batch.ExpiryDate.Month))
                : batch.ExpiryDate;
            if (sellableUntil < DateOnly.FromDateTime(DateTime.UtcNow))
            {
                return Refuse(StatusCodes.Status409Conflict, "BATCH_EXPIRED", "The batch is past its expiry date.");
            }

            var product = await db.Database.SqlQuery<ProductState>($"""
                SELECT m.id AS "Id", m.name_ar AS "NameAr", m.selling_price AS "SellingPrice",
                       m.units_per_pack::int AS "UnitsPerPack", m.prescription_required AS "RequiresRx",
                       m.controlled_class AS "ControlledClass",
                       t.rate AS "TaxRate", t.id AS "TaxRateId"
                FROM medicines m
                JOIN tax_rates t ON t.id = m.tax_rate_id
                WHERE m.id = {batch.ProductId}
                """).FirstOrDefaultAsync(cancellationToken);

            if (product is null)
            {
                return Refuse(StatusCodes.Status404NotFound, "NOT_FOUND", "The batch points at a product that does not exist.");
            }

            // A controlled substance never leaves the counter without a prescription on the sale: that is the
            // condition the controlled register depends on, so it is refused here rather than at dispense time.
            if ((product.RequiresRx || product.ControlledClass != "NONE") && prescriptionId is null)
            {
                return Refuse(StatusCodes.Status409Conflict, "PRESCRIPTION_REQUIRED",
                    product.ControlledClass != "NONE"
                        ? "This is a controlled medicine and needs a prescription before it can be sold."
                        : "This product needs a prescription before it can be sold.");
            }

            // The line is sold in the unit the cashier picked: a box, a strip or a piece. Stock and the
            // movement stay in base units, and the sale keeps the display unit and its quantity.
            var saleUnit = line.UnitId is null
                ? await db.Database.SqlQuery<SaleUnit>($"""
                    SELECT id AS "Id", unit_name_en AS "Name", conversion_to_base AS "Conversion", is_base_unit AS "IsBase"
                    FROM medicine_units WHERE medicine_id = {product.Id} AND is_base_unit LIMIT 1
                    """).FirstOrDefaultAsync(cancellationToken)
                : await db.Database.SqlQuery<SaleUnit>($"""
                    SELECT id AS "Id", unit_name_en AS "Name", conversion_to_base AS "Conversion", is_base_unit AS "IsBase"
                    FROM medicine_units WHERE medicine_id = {product.Id} AND id = {line.UnitId.Value} LIMIT 1
                    """).FirstOrDefaultAsync(cancellationToken);

            if (saleUnit is null)
            {
                return Refuse(StatusCodes.Status404NotFound, "NOT_FOUND", "A line asks for a unit this product does not have.");
            }

            var baseQuantity = Math.Round(line.Units * saleUnit.Conversion, 3, MidpointRounding.AwayFromZero);

            var onHand = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(on_hand), 0)::numeric AS "Value"
                FROM stock_balances
                WHERE batch_id = {batch.Id} AND branch_id = {branchId}
                """).SingleAsync(cancellationToken);

            var available = onHand + (restock is null ? 0m : restock.GetValueOrDefault(batch.Id));
            if (available < baseQuantity)
            {
                return Refuse(StatusCodes.Status409Conflict, "OUT_OF_STOCK",
                    $"The batch holds {available:0.###} base units and the line needs {baseQuantity:0.###}.");
            }

            var packSize = product.UnitsPerPack is > 0 ? product.UnitsPerPack.Value : 1;
            var baseUnitPrice = Math.Round(product.SellingPrice / packSize, 2, MidpointRounding.AwayFromZero);
            var unitPrice = Math.Round(baseUnitPrice * saleUnit.Conversion, 2, MidpointRounding.AwayFromZero);
            var lineTotal = Math.Round(unitPrice * line.Units, 2, MidpointRounding.AwayFromZero);
            var taxAmount = Math.Round(lineTotal - (lineTotal / (1 + product.TaxRate)), 2, MidpointRounding.AwayFromZero);

            lines.Add(new PricedLine(batch.Id, product.Id, saleUnit.Id, baseQuantity, unitPrice, product.TaxRateId,
                product.TaxRate, lineTotal - taxAmount, taxAmount, lineTotal, batch.UnitCost,
                saleUnit.IsBase ? null : saleUnit.Id, line.Units, saleUnit.Name));
        }

        var subtotal = lines.Sum(x => x.NetAmount);
        var taxTotal = lines.Sum(x => x.TaxAmount);

        // The invoice-level discount is stored, and the total is recomputed from it here so the
        // receipt, the drawer and the printed invoice always agree.
        if (discountPercent < 0m || discountPercent > 100m)
        {
            return Refuse(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The discount percent must be between 0 and 100.");
        }

        var discountAmount = Math.Round(subtotal * discountPercent / 100m, 2, MidpointRounding.AwayFromZero);
        if (discountAmount > subtotal)
        {
            return Refuse(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The discount cannot exceed the subtotal.");
        }

        var total = subtotal - discountAmount + taxTotal;

        // The till accepts four tenders: cash, InstaPay and wallet are label-only and post like cash,
        // credit goes on the customer's account. Anything else is refused rather than stored.
        var allowedTenders = new[] { "CASH", "INSTAPAY", "WALLET", "CREDIT" };
        foreach (var payment in payments)
        {
            var method = payment.Method?.Trim().ToUpperInvariant() ?? string.Empty;
            if (!allowedTenders.Contains(method))
            {
                return Refuse(StatusCodes.Status400BadRequest, "INVALID_TENDER",
                    $"{payment.Method} is not a tender this till accepts. Use cash, InstaPay, wallet or credit.");
            }

            if (payment.Amount < 0)
            {
                return Refuse(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A payment cannot be negative.");
            }
        }

        var creditAmount = payments
            .Where(x => string.Equals(x.Method, "CREDIT", StringComparison.OrdinalIgnoreCase))
            .Sum(x => x.Amount);

        if (creditAmount > 0m)
        {
            if (customerId is null)
            {
                return Refuse(StatusCodes.Status400BadRequest, "CUSTOMER_REQUIRED",
                    "A credit sale needs a customer on the invoice.");
            }

            var creditCustomer = await db.Database.SqlQuery<CustomerCreditState>($"""
                SELECT c.id AS "Id", c.credit_limit AS "CreditLimit", c.is_blacklisted AS "IsBlacklisted"
                FROM customers c WHERE c.id = {customerId.Value}
                """).FirstOrDefaultAsync(cancellationToken);

            if (creditCustomer is null)
            {
                return Refuse(StatusCodes.Status404NotFound, "NOT_FOUND", "The customer does not exist.");
            }

            if (creditCustomer.IsBlacklisted)
            {
                return Refuse(StatusCodes.Status409Conflict, "CUSTOMER_BLACKLISTED",
                    "This customer is blacklisted and cannot buy on credit.");
            }

            var creditBalanceBefore = await db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(debit - credit), 0)::numeric AS "Value"
                FROM customer_ledger WHERE customer_id = {customerId.Value}
                """).SingleAsync(cancellationToken);

            var remainingCredit = creditCustomer.CreditLimit - creditBalanceBefore + creditOnThisInvoice;
            if (creditAmount > remainingCredit)
            {
                return Refuse(StatusCodes.Status409Conflict, "CREDIT_LIMIT_EXCEEDED",
                    $"The customer has {remainingCredit:0.00} of credit left and {creditAmount:0.00} was put on account.");
            }
        }

        return (new PricedCart(lines, subtotal, taxTotal, discountAmount, discountPercent, total), null);
    }

    private static (PricedCart? Cart, PricingFailure? Failure) Refuse(int status, string code, string detail) =>
        (null, new PricingFailure(status, code, detail));

    [HttpGet("/sales")]
    [RequirePermission("sales.view")]
    public async Task<IActionResult> List(
        [FromQuery] string? receiptNo = null,
        [FromQuery] Guid? posId = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        if (requestContext.BranchId is null)
        {
            return this.ProblemWithCode(StatusCodes.Status401Unauthorized, "NOT_ALLOWED", "A branch is required.");
        }

        pageSize = Math.Clamp(pageSize, 1, 200);
        var offset = (Math.Max(page, 1) - 1) * pageSize;
        var branchId = requestContext.BranchId.Value;

        var items = await db.Database.SqlQuery<SaleRow>($"""
            SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber", s.sale_date AS "SaleDate",
                   s.subtotal AS "Subtotal", s.discount_percent AS "DiscountPercent",
                   s.discount_amount AS "DiscountAmount",
                   s.total_amount AS "TotalAmount", s.payment_status AS "PaymentStatus", s.status AS "Status",
                   s.cash_session_id AS "ShiftId", s.register_id AS "RegisterId"
            FROM sales s
            WHERE s.branch_id = {branchId}
              AND ({receiptNo} = '' OR s.invoice_number = {receiptNo})
              AND (CAST({posId} AS uuid) IS NULL OR s.register_id = CAST({posId} AS uuid))
            ORDER BY s.sale_date DESC
            LIMIT {pageSize} OFFSET {offset}
            """).ToListAsync(cancellationToken);

        return Ok(new { items, page, pageSize, totalCount = items.Count });
    }

    [HttpGet("/sales/{id:guid}")]
    [RequirePermission("sales.view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var sale = await LoadAsync(id, cancellationToken);
        return sale is null
            ? this.ProblemWithCode(StatusCodes.Status404NotFound, "NOT_FOUND", "No sale exists with this identifier.")
            : Ok(sale);
    }

    private async Task<SaleDetail?> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var sale = await db.Database.SqlQuery<SaleRow>($"""
            SELECT s.id AS "Id", s.invoice_number AS "InvoiceNumber", s.sale_date AS "SaleDate",
                   s.subtotal AS "Subtotal", s.discount_percent AS "DiscountPercent",
                   s.discount_amount AS "DiscountAmount",
                   s.total_amount AS "TotalAmount", s.payment_status AS "PaymentStatus", s.status AS "Status",
                   s.cash_session_id AS "ShiftId", s.register_id AS "RegisterId"
            FROM sales s WHERE s.id = {id}
            """).FirstOrDefaultAsync(cancellationToken);

        if (sale is null)
        {
            return null;
        }

        var lines = await db.Database.SqlQuery<SaleLineRow>($"""
            SELECT si.id AS "Id", si.medicine_id AS "ProductId", m.name_ar AS "NameAr", m.name_en AS "NameEn",
                   sib.quantity AS "Units", si.unit_price AS "UnitPrice", si.tax_amount AS "TaxAmount",
                   si.line_total AS "LineTotal", sib.batch_id AS "BatchId", b.batch_number AS "BatchNumber",
                   b.expiration_date AS "ExpiryDate", coalesce(m.units_per_pack, 1)::int AS "UnitsPerPack",
                   si.display_unit_id AS "UnitId",
                   case when si.display_quantity > 0 then si.display_quantity else sib.quantity end AS "SoldUnits"
            FROM sale_items si
            JOIN sale_item_batches sib ON sib.sale_item_id = si.id
            JOIN medicines m ON m.id = si.medicine_id
            JOIN batches b ON b.id = sib.batch_id
            WHERE si.sale_id = {id}
            ORDER BY si.line_total DESC
            """).ToListAsync(cancellationToken);

        return new SaleDetail(sale.Id, sale.InvoiceNumber, sale.SaleDate, sale.Subtotal, sale.DiscountPercent,
            sale.DiscountAmount, sale.TotalAmount, sale.PaymentStatus, sale.Status, sale.ShiftId, sale.RegisterId, lines);
    }

}

public sealed record SaleRequest(
    Guid? SaleId,
    Guid ShiftId,
    IReadOnlyList<SaleLineRequest> Lines,
    IReadOnlyList<SalePaymentRequest> Payments,
    Guid? PrescriptionId = null,
    decimal? DiscountPercent = null,
    Guid? CustomerId = null);

public sealed record SaleLineRequest(Guid BatchId, decimal Units, string? Gtin = null, string? Serial = null,
    Guid? UnitId = null);

public sealed record SalePaymentRequest(string Method, decimal Amount);

public sealed record SaleEditRequest(
    IReadOnlyList<SaleLineRequest> Lines,
    IReadOnlyList<SalePaymentRequest> Payments,
    Guid? PrescriptionId = null,
    decimal? DiscountPercent = null,
    Guid? CustomerId = null);

internal sealed record SaleEditState(Guid Id, string InvoiceNumber, string Status, Guid? CustomerId, decimal Subtotal,
    decimal DiscountPercent, decimal DiscountAmount, decimal TotalAmount);

internal sealed record PricedLine(Guid BatchId, Guid ProductId, Guid UnitId, decimal Quantity, decimal UnitPrice,
    Guid TaxRateId, decimal TaxRate, decimal NetAmount, decimal TaxAmount, decimal LineTotal, decimal UnitCost,
    Guid? DisplayUnitId = null, decimal DisplayQuantity = 0m, string DisplayUnitName = "");

internal sealed record SaleUnit(Guid Id, string Name, decimal Conversion, bool IsBase);

internal sealed record HeldBatch(Guid BatchId, decimal Units);

internal sealed record PricedCart(IReadOnlyList<PricedLine> Lines, decimal Subtotal, decimal TaxTotal,
    decimal DiscountAmount, decimal DiscountPercent, decimal Total);

internal sealed record PricingFailure(int Status, string Code, string Detail);

public sealed record SaleRow(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal Subtotal,
    decimal DiscountPercent, decimal DiscountAmount, decimal TotalAmount,
    string PaymentStatus, string Status, Guid ShiftId, Guid RegisterId);

public sealed record SaleLineRow(Guid Id, Guid ProductId, string NameAr, string NameEn, decimal Units,
    decimal UnitPrice, decimal TaxAmount, decimal LineTotal, Guid BatchId, string BatchNumber, DateOnly ExpiryDate,
    int UnitsPerPack, Guid? UnitId, decimal SoldUnits);

public sealed record SaleDetail(Guid Id, string InvoiceNumber, DateTimeOffset SaleDate, decimal Subtotal,
    decimal DiscountPercent, decimal DiscountAmount, decimal TotalAmount,
    string PaymentStatus, string Status, Guid ShiftId, Guid RegisterId, IReadOnlyList<SaleLineRow> Lines);

internal sealed record SaleUnit(Guid Id, string Name, decimal Conversion, bool IsBase);

internal sealed record CustomerCreditState(Guid Id, decimal CreditLimit, bool IsBlacklisted);

internal sealed record ShiftState(Guid Id, Guid RegisterId, string Status);

internal sealed record BatchState(Guid Id, Guid ProductId, DateOnly ExpiryDate, string ExpiryPrecision, string Status, decimal UnitCost);

internal sealed record ProductState(Guid Id, string NameAr, decimal SellingPrice, int? UnitsPerPack, bool RequiresRx,
    string ControlledClass, decimal TaxRate, Guid TaxRateId);
