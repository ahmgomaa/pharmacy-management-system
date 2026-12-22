using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Printing;
using Pharmacy.Domain.Rules;

namespace Pharmacy.UnitTests;

public sealed class BarcodeLabelTests
{
    // The reference encodings of these two EAN-13s, module by module: guard, the six left digits in the
    // parity of the first digit, the centre guard, the six right digits and the end guard.
    [Theory]
    [InlineData("4006381333931",
        "10100011010100111010111101111010001001011001101010100001010000101000010111010010000101100110101")]
    [InlineData("5901234123457",
        "10100010110100111011001100100110111101001110101010110011011011001000010101110010011101000100101")]
    public void An_ean13_is_encoded_the_way_a_scanner_reads_it(string code, string expected)
    {
        Assert.True(BarcodeSymbol.TryEncodeEan13(code, out var modules));
        Assert.Equal(expected, modules);
        Assert.Equal(BarcodeSymbol.ModuleCount, modules.Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("123")]
    [InlineData("4006381333932")]
    [InlineData("400638133393X")]
    [InlineData("CODE128")]
    public void Anything_that_is_not_an_ean13_is_refused(string code)
    {
        Assert.False(BarcodeSymbol.TryEncodeEan13(code, out var modules));
        Assert.Equal(string.Empty, modules);
    }

    [Fact]
    public void An_internal_barcode_is_a_valid_ean13_in_the_store_range()
    {
        var productId = Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff");

        var code = InternalBarcode.Create(productId);

        Assert.Equal(13, code.Length);
        Assert.StartsWith("2", code);
        Assert.True(InternalBarcode.IsEan13(code), code);
        Assert.True(BarcodeSymbol.TryEncodeEan13(code, out _));
    }

    [Fact]
    public void The_same_item_always_gets_the_same_internal_barcode()
    {
        var productId = Guid.NewGuid();

        Assert.Equal(InternalBarcode.Create(productId), InternalBarcode.Create(productId));
        Assert.NotEqual(InternalBarcode.Create(productId), InternalBarcode.Create(Guid.NewGuid()));
        Assert.NotEqual(InternalBarcode.Create(productId), InternalBarcode.Create(productId, attempt: 1));
    }

    [Fact]
    public void The_check_digit_is_the_ean13_one()
    {
        Assert.Equal(7, InternalBarcode.CheckDigit("590123412345"));
        Assert.Equal(1, InternalBarcode.CheckDigit("400638133393"));
        Assert.Throws<ArgumentException>(() => InternalBarcode.CheckDigit("123"));
    }

    [Fact]
    public void A_label_carries_the_name_the_price_and_the_bars()
    {
        var label = new BarcodeLabel(Guid.NewGuid(), "MED-0001", "Panadol Extra 24 tabs", 12.5m,
            "5901234123457", "EGP 12.50");

        var layout = BarcodeLabelLayout.Build(label, new LabelSpec());

        Assert.Equal("Panadol Extra 24 tabs", layout.Texts[0].Text);
        Assert.Contains(layout.Texts, text => text.Text == "EGP 12.50" && text.Bold);
        Assert.Contains(layout.Texts, text => text.Text == "5901234123457");
        Assert.NotEmpty(layout.Bars);
        Assert.All(layout.Bars, bar => Assert.True(bar.XMm >= BarcodeLabelLayout.QuietZoneMm));
        Assert.All(layout.Bars, bar => Assert.True(bar.WidthMm > 0));
        Assert.True(layout.Bars[^1].XMm + layout.Bars[^1].WidthMm <= 50 - BarcodeLabelLayout.QuietZoneMm + 0.0001);
    }

    [Fact]
    public void A_long_name_is_wrapped_and_then_cut_with_an_ellipsis()
    {
        var label = new BarcodeLabel(Guid.NewGuid(), "MED-0002",
            "Augmentin 1g film coated tablets twenty one tablets per pack extra strength", 64.75m,
            "4006381333931", "EGP 64.75");

        var layout = BarcodeLabelLayout.Build(label, new LabelSpec());

        var nameLines = layout.Texts.Where(text => text.FontSizeMm == layout.Texts[0].FontSizeMm).ToList();
        Assert.Equal(2, nameLines.Count);
        Assert.EndsWith("…", nameLines[1].Text);
        Assert.All(nameLines, line => Assert.True(line.Text.Length <= 50));
    }

    [Fact]
    public void The_bars_sit_inside_the_label_and_scale_with_its_width()
    {
        var label = new BarcodeLabel(Guid.NewGuid(), "MED-0003", "Congestal", 1.8m, "9780306406157", "EGP 1.80");

        var narrow = BarcodeLabelLayout.Build(label, new LabelSpec(40, 25));
        var wide = BarcodeLabelLayout.Build(label, new LabelSpec(60, 40));

        Assert.True(narrow.ModuleWidthMm < wide.ModuleWidthMm);
        Assert.Equal((40 - (BarcodeLabelLayout.QuietZoneMm * 2)) / BarcodeSymbol.ModuleCount, narrow.ModuleWidthMm, 6);
        Assert.True(narrow.BarTopMm + narrow.BarHeightMm < 25);
        Assert.True(wide.BarTopMm + wide.BarHeightMm < 40);
    }

    [Fact]
    public void A_label_for_an_item_without_a_barcode_still_prints_its_code()
    {
        var label = new BarcodeLabel(Guid.NewGuid(), "MED-0004", "Zinc 50mg", 9m, "CODE128-ABC", "EGP 9.00");

        var layout = BarcodeLabelLayout.Build(label, new LabelSpec());

        Assert.Empty(layout.Bars);
        Assert.Contains(layout.Texts, text => text.Text == "CODE128-ABC");
    }

    [Fact]
    public void The_label_takes_the_name_of_the_language_it_is_printed_in()
    {
        var loc = new Loc();
        var product = new LabelProductDto(Guid.NewGuid(), "MED-0005", "Panadol Extra", "بنادول إكسترا", 12.5m,
            "5901234123457", "INTERNAL", true);

        loc.SetLanguage(false);
        Assert.Equal("Panadol Extra", BarcodeLabelFactory.From(product, loc).Name);
        Assert.Equal("EGP 12.50", BarcodeLabelFactory.From(product, loc).PriceText);

        loc.SetLanguage(true);
        Assert.Equal("بنادول إكسترا", BarcodeLabelFactory.From(product, loc).Name);
    }
}
