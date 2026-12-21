namespace Pharmacy.Domain.Rules;

public sealed record SaleLineInput(
    decimal QuantityBase,
    decimal UnitPriceBaseTaxIncl,
    decimal TaxRate,
    decimal RequestedDiscountAmount);

public sealed record ComputedSaleLine(
    decimal GrossInclTax,
    decimal DiscountInclTax,
    decimal NetInclTax,
    decimal GrossExclTax,
    decimal DiscountExclTax,
    decimal TaxAmount);

public sealed record ComputedInvoiceTotals(
    decimal Subtotal,
    decimal DiscountAmount,
    decimal TaxAmount,
    decimal RoundingAmount,
    decimal TotalAmount,
    decimal CashRoundedTotal);

public sealed record ReturnProrationResult(
    decimal RefundAmount,
    decimal TaxReversed,
    decimal DiscountReversed);

/// <summary>
/// Pure exact-decimal arithmetic rules for Egyptian tax-inclusive retail pricing,
/// pack+unit conversion, purchase bonus quantity costing, and sales return proration.
/// </summary>
public static class PricingRules
{
    public static decimal RoundMoney(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    public static decimal RoundCost4(decimal value) =>
        decimal.Round(value, 4, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Converts pack + loose sub-unit entry into base units safely (conversion_to_base must be &gt; 0).
    /// </summary>
    public static decimal ToBaseQuantity(decimal packs, decimal subUnits, decimal conversionToBase)
    {
        if (conversionToBase <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(conversionToBase), "Unit conversion factor must be greater than zero.");
        }

        if (packs < 0m || subUnits < 0m)
        {
            throw new ArgumentOutOfRangeException(packs < 0m ? nameof(packs) : nameof(subUnits), "Quantities cannot be negative.");
        }

        return decimal.Round(subUnits + (packs * conversionToBase), 3, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Computes unit base price at 6dp precision from a tax-inclusive pack price.
    /// </summary>
    public static decimal ComputeUnitPriceBase(decimal packPrice, decimal conversionToBase)
    {
        if (conversionToBase <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(conversionToBase), "Unit conversion factor must be greater than zero.");
        }

        if (packPrice < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(packPrice), "Price cannot be negative.");
        }

        return decimal.Round(packPrice / conversionToBase, 6, MidpointRounding.AwayFromZero);
    }

    public static ComputedSaleLine ComputeSaleLine(SaleLineInput line)
    {
        if (line.QuantityBase <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(line), "Line quantity must be greater than zero.");
        }

        if (line.TaxRate < 0m || line.TaxRate > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(line), "Tax rate must be between 0 and 1.");
        }

        var grossInclTax = RoundMoney(line.QuantityBase * line.UnitPriceBaseTaxIncl);
        var discountInclTax = Math.Clamp(RoundMoney(line.RequestedDiscountAmount), 0m, grossInclTax);
        var netInclTax = grossInclTax - discountInclTax;

        var divisor = 1m + line.TaxRate;
        var taxAmount = line.TaxRate == 0m ? 0m : RoundMoney(netInclTax - (netInclTax / divisor));
        var grossExclTax = line.TaxRate == 0m ? grossInclTax : RoundMoney(grossInclTax / divisor);
        var discountExclTax = line.TaxRate == 0m ? discountInclTax : RoundMoney(discountInclTax / divisor);

        return new ComputedSaleLine(
            grossInclTax,
            discountInclTax,
            netInclTax,
            grossExclTax,
            discountExclTax,
            taxAmount);
    }

    /// <summary>
    /// Guarantees DB invariant: total_amount = subtotal - discount_amount + tax_amount + rounding_amount.
    /// </summary>
    public static ComputedInvoiceTotals ComputeInvoiceTotals(
        IReadOnlyList<ComputedSaleLine> lines,
        decimal invoiceDiscountInclTax = 0m,
        decimal cashRoundingIncrement = 0m)
    {
        var subtotal = lines.Sum(l => l.GrossExclTax);
        var lineDiscountExcl = lines.Sum(l => l.DiscountExclTax);
        var taxAmount = lines.Sum(l => l.TaxAmount);
        var lineNetInclSum = lines.Sum(l => l.NetInclTax);

        var clampedInvoiceDiscount = Math.Clamp(RoundMoney(invoiceDiscountInclTax), 0m, lineNetInclSum);
        var discountAmount = lineDiscountExcl + clampedInvoiceDiscount;

        var expectedTotalIncl = lineNetInclSum - clampedInvoiceDiscount;
        var roundingAmount = expectedTotalIncl - (subtotal - discountAmount + taxAmount);
        var totalAmount = subtotal - discountAmount + taxAmount + roundingAmount;

        var cashRoundedTotal = ApplyCashRounding(totalAmount, cashRoundingIncrement);

        return new ComputedInvoiceTotals(
            subtotal,
            discountAmount,
            taxAmount,
            roundingAmount,
            totalAmount,
            cashRoundedTotal);
    }

    public static decimal ApplyCashRounding(decimal totalAmount, decimal increment)
    {
        if (increment <= 0m)
        {
            return RoundMoney(totalAmount);
        }

        return RoundMoney(decimal.Round(totalAmount / increment, 0, MidpointRounding.AwayFromZero) * increment);
    }

    /// <summary>
    /// Spreads net paid line cost across paid + bonus units (PUR-002).
    /// Example: 30 paid @ 100 + 10 bonus, 300 discount => 2700 / 40 = 67.5000.
    /// </summary>
    public static decimal ComputeEffectiveUnitCost(
        decimal paidQuantityBase,
        decimal bonusQuantityBase,
        decimal unitCost,
        decimal lineDiscountAmount)
    {
        var totalReceived = paidQuantityBase + bonusQuantityBase;
        if (totalReceived <= 0m)
        {
            throw new ArgumentException("Total received quantity (paid + bonus) must be greater than zero.");
        }

        if (paidQuantityBase < 0m || bonusQuantityBase < 0m || unitCost < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(paidQuantityBase), "Costing inputs cannot be negative.");
        }

        var netCost = (paidQuantityBase * unitCost) - lineDiscountAmount;
        if (netCost < 0m)
        {
            netCost = 0m;
        }

        return RoundCost4(netCost / totalReceived);
    }

    /// <summary>
    /// Prorates a sales return with cumulative cap check and exact residual handling on the final unit (RET-002).
    /// </summary>
    public static ReturnProrationResult ComputeReturnProration(
        decimal soldQty,
        decimal alreadyReturnedQty,
        decimal returningQty,
        decimal lineTotal,
        decimal alreadyRefunded,
        decimal lineTax,
        decimal alreadyTaxReversed,
        decimal lineDiscount,
        decimal alreadyDiscountReversed)
    {
        if (returningQty <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(returningQty), "Return quantity must be greater than zero.");
        }

        if (alreadyReturnedQty + returningQty > soldQty)
        {
            throw new InvalidOperationException(
                $"Return quantity {returningQty} exceeds remaining returnable quantity {soldQty - alreadyReturnedQty}.");
        }

        if (alreadyReturnedQty + returningQty == soldQty)
        {
            return new ReturnProrationResult(
                RoundMoney(lineTotal - alreadyRefunded),
                RoundMoney(lineTax - alreadyTaxReversed),
                RoundMoney(lineDiscount - alreadyDiscountReversed));
        }

        var ratio = returningQty / soldQty;
        return new ReturnProrationResult(
            RoundMoney(lineTotal * ratio),
            RoundMoney(lineTax * ratio),
            RoundMoney(lineDiscount * ratio));
    }
}
