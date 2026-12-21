using Pharmacy.Domain.Rules;

namespace Pharmacy.UnitTests;

public sealed class DomainRulesTests
{
    [Fact]
    public void Arabic_normalizer_folds_alef_ya_ta_marbuta_hamza_and_tashkeel()
    {
        var input = "أُوغْمَنْتِينْ إِكْسْتْرَا آلَمٌ ٱختِبار مُسْتَشْفَى مَدْرَسَةٌ مسؤول فِئَة";
        var normalized = ArabicNormalizer.Normalize(input);

        Assert.Equal("اوغمنتين اكسترا الم اختبار مستشفي مدرسه مسوول فيه", normalized);
    }

    [Fact]
    public void Expiry_month_precision_is_sellable_through_last_day_of_month()
    {
        var exp = new DateOnly(2027, 2, 1);

        Assert.Equal(new DateOnly(2027, 2, 28), ExpiryDatePolicy.GetEffectiveLastSellableDay(exp, ExpiryPrecision.Month));
        Assert.False(ExpiryDatePolicy.IsExpired(exp, ExpiryPrecision.Month, new DateOnly(2027, 2, 28)));
        Assert.True(ExpiryDatePolicy.IsExpired(exp, ExpiryPrecision.Month, new DateOnly(2027, 3, 1)));
    }

    [Fact]
    public void Expiry_day_precision_uses_exact_date()
    {
        var exp = new DateOnly(2027, 2, 15);

        Assert.False(ExpiryDatePolicy.IsExpired(exp, ExpiryPrecision.Day, new DateOnly(2027, 2, 15)));
        Assert.True(ExpiryDatePolicy.IsExpired(exp, ExpiryPrecision.Day, new DateOnly(2027, 2, 16)));
    }

    [Fact]
    public void Pack_and_unit_conversion_guards_against_zero_conversion()
    {
        Assert.Equal(5m, PricingRules.ToBaseQuantity(packs: 1m, subUnits: 2m, conversionToBase: 3m));
        Assert.Equal(28.666667m, PricingRules.ComputeUnitPriceBase(packPrice: 86m, conversionToBase: 3m));

        Assert.Throws<ArgumentOutOfRangeException>(() => PricingRules.ToBaseQuantity(1m, 0m, 0m));
        Assert.Throws<ArgumentOutOfRangeException>(() => PricingRules.ComputeUnitPriceBase(100m, 0m));
    }

    [Fact]
    public void Bonus_quantity_spreads_net_cost_across_paid_plus_bonus_units()
    {
        // Design doc §3.3 example: 30 paid @ 100 + 10 bonus, 10% discount (300) => 2700 / 40 = 67.5000
        var effectiveCost = PricingRules.ComputeEffectiveUnitCost(
            paidQuantityBase: 30m,
            bonusQuantityBase: 10m,
            unitCost: 100m,
            lineDiscountAmount: 300m);

        Assert.Equal(67.5000m, effectiveCost);
    }

    [Fact]
    public void Tax_inclusive_invoice_rounding_preserves_db_invariant_and_separates_cash_rounding()
    {
        var lines = Enumerable.Range(0, 10)
            .Select(_ => PricingRules.ComputeSaleLine(new SaleLineInput(1m, 33.33m, 0.14m, 0m)))
            .ToList();

        var totals = PricingRules.ComputeInvoiceTotals(lines, invoiceDiscountInclTax: 0m, cashRoundingIncrement: 0.05m);

        Assert.Equal(totals.TotalAmount, totals.Subtotal - totals.DiscountAmount + totals.TaxAmount + totals.RoundingAmount);
        Assert.Equal(333.30m, totals.TotalAmount);
        Assert.Equal(333.30m, totals.CashRoundedTotal);

        var roundedDown = PricingRules.ApplyCashRounding(100.02m, 0.05m);
        var roundedUp = PricingRules.ApplyCashRounding(100.03m, 0.05m);
        Assert.Equal(100.00m, roundedDown);
        Assert.Equal(100.05m, roundedUp);
    }

    [Fact]
    public void Partial_and_final_sales_returns_sum_with_exact_zero_drift_and_enforce_cap()
    {
        var first = PricingRules.ComputeReturnProration(
            soldQty: 3m, alreadyReturnedQty: 0m, returningQty: 1m,
            lineTotal: 100.00m, alreadyRefunded: 0m,
            lineTax: 12.28m, alreadyTaxReversed: 0m,
            lineDiscount: 0m, alreadyDiscountReversed: 0m);

        var second = PricingRules.ComputeReturnProration(
            soldQty: 3m, alreadyReturnedQty: 1m, returningQty: 1m,
            lineTotal: 100.00m, alreadyRefunded: first.RefundAmount,
            lineTax: 12.28m, alreadyTaxReversed: first.TaxReversed,
            lineDiscount: 0m, alreadyDiscountReversed: first.DiscountReversed);

        var final = PricingRules.ComputeReturnProration(
            soldQty: 3m, alreadyReturnedQty: 2m, returningQty: 1m,
            lineTotal: 100.00m, alreadyRefunded: first.RefundAmount + second.RefundAmount,
            lineTax: 12.28m, alreadyTaxReversed: first.TaxReversed + second.TaxReversed,
            lineDiscount: 0m, alreadyDiscountReversed: first.DiscountReversed + second.DiscountReversed);

        Assert.Equal(100.00m, first.RefundAmount + second.RefundAmount + final.RefundAmount);
        Assert.Equal(12.28m, first.TaxReversed + second.TaxReversed + final.TaxReversed);

        Assert.Throws<InvalidOperationException>(() =>
            PricingRules.ComputeReturnProration(3m, 2m, 2m, 100m, 66.66m, 12.28m, 8.18m, 0m, 0m));
    }

    [Fact]
    public void Fefo_allocator_skips_expired_picks_earliest_and_flags_manual_override()
    {
        var today = new DateOnly(2026, 12, 21);
        var expired = new FefoCandidateBatch(Guid.NewGuid(), "EXP", new DateOnly(2026, 11, 1), ExpiryPrecision.Month, 10m, 50m, DateTimeOffset.UtcNow.AddDays(-90));
        var oldest = new FefoCandidateBatch(Guid.NewGuid(), "OLD", new DateOnly(2027, 1, 1), ExpiryPrecision.Month, 3m, 55m, DateTimeOffset.UtcNow.AddDays(-60));
        var newer = new FefoCandidateBatch(Guid.NewGuid(), "NEW", new DateOnly(2027, 8, 1), ExpiryPrecision.Month, 10m, 60m, DateTimeOffset.UtcNow.AddDays(-10));

        var auto = FefoAllocator.Allocate([newer, expired, oldest], 5m, today);
        Assert.False(auto.HasOlderBatchWarning);
        Assert.Equal(2, auto.Allocations.Count);
        Assert.Equal("OLD", auto.Allocations[0].BatchNumber);
        Assert.Equal(3m, auto.Allocations[0].Quantity);
        Assert.Equal("NEW", auto.Allocations[1].BatchNumber);
        Assert.Equal(2m, auto.Allocations[1].Quantity);

        var manual = FefoAllocator.Allocate([newer, expired, oldest], 2m, today, manualBatchId: newer.BatchId);
        Assert.True(manual.HasOlderBatchWarning);
        Assert.True(manual.Allocations.Single().IsFefoOverride);
        Assert.Equal("NEW", manual.Allocations.Single().BatchNumber);
    }

    [Fact]
    public void Gs1_parser_extracts_gtin_ean13_month_expiry_batch_and_serial()
    {
        const string sample = "]d201062230012345671727030010B2409A\u001D21SER987654";

        var ok = Gs1Parser.TryParse(sample, out var parsed);

        Assert.True(ok);
        Assert.NotNull(parsed);
        Assert.Equal("06223001234567", parsed!.Gtin14);
        Assert.Equal("6223001234567", parsed.Ean13);
        Assert.Equal(new DateOnly(2027, 3, 1), parsed.ExpirationDate);
        Assert.Equal(ExpiryPrecision.Month, parsed.ExpiryPrecision);
        Assert.Equal("B2409A", parsed.BatchNumber);
        Assert.Equal("SER987654", parsed.SerialNumber);
    }
}
