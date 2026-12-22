using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Labels;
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

    private static BarcodeLabel Sample(string name = "Panadol Extra 24 tabs", string company = "Al Nour Pharmacy",
        string expire = "2027-08-31", string phone = "010 1234 5678") =>
        new(Guid.NewGuid(), "MED-0001", name, 12.5m, "5901234123457", "EGP 12.50", company, expire, phone, "1");

    [Fact]
    public void The_label_is_the_reference_layout()
    {
        var boxes = BarcodeLabelLayout.ReferenceBoxes;

        Assert.Equal(
            new[]
            {
                LabelField.CompanyName, LabelField.Phone, LabelField.Barcode, LabelField.ItemCode,
                LabelField.ExpireDate, LabelField.Price, LabelField.ItemName
            },
            boxes.Select(box => box.Field));

        Assert.Equal(new LabelFieldBox(LabelField.CompanyName, 60, 10, 2600, 260), boxes[0]);
        Assert.Equal(new LabelFieldBox(LabelField.Phone, 2700, 40, 1040, 200), boxes[1]);
        Assert.Equal(new LabelFieldBox(LabelField.Barcode, 60, 290, 3680, 300), boxes[2]);
        Assert.Equal(new LabelFieldBox(LabelField.ItemCode, 60, 610, 1300, 240), boxes[3]);
        Assert.Equal(new LabelFieldBox(LabelField.ExpireDate, 1420, 610, 900, 240), boxes[4]);
        Assert.Equal(new LabelFieldBox(LabelField.Price, 2400, 610, 1340, 240), boxes[5]);
        Assert.Equal(new LabelFieldBox(LabelField.ItemName, 60, 850, 3680, 190), boxes[6]);
    }

    [Theory]
    [InlineData(50, 30)]
    [InlineData(76, 22)]
    [InlineData(40, 30)]
    [InlineData(100, 50)]
    [InlineData(38, 25)]
    public void No_two_fields_overlap_and_none_leaves_the_label(double widthMm, double heightMm)
    {
        var layout = BarcodeLabelLayout.Build(Sample(), new LabelSpec(widthMm, heightMm));

        foreach (var box in layout.Boxes)
        {
            Assert.True(box.X >= 0 && box.Y >= 0, $"{box.Field} starts outside the label");
            Assert.True(box.X + box.Width <= widthMm + 0.0001, $"{box.Field} runs off the right edge");
            Assert.True(box.Y + box.Height <= heightMm + 0.0001, $"{box.Field} runs off the bottom edge");
        }

        for (var first = 0; first < layout.Boxes.Count; first++)
        {
            for (var second = first + 1; second < layout.Boxes.Count; second++)
            {
                var a = layout.Boxes[first];
                var b = layout.Boxes[second];
                var overlaps = a.X < b.X + b.Width && b.X < a.X + a.Width &&
                               a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
                Assert.False(overlaps, $"{a.Field} overlaps {b.Field} at {widthMm} x {heightMm} mm");
            }
        }
    }

    [Theory]
    [InlineData(50, 30)]
    [InlineData(76, 22)]
    public void The_bars_and_the_digits_stay_inside_the_barcode_box(double widthMm, double heightMm)
    {
        var layout = BarcodeLabelLayout.Build(Sample(), new LabelSpec(widthMm, heightMm));
        var box = layout.Boxes.Single(candidate => candidate.Field == LabelField.Barcode);

        Assert.NotEmpty(layout.Bars);
        Assert.All(layout.Bars, bar => Assert.True(bar.XMm >= box.X - 0.0001));
        Assert.All(layout.Bars, bar => Assert.True(bar.XMm + bar.WidthMm <= box.X + box.Width + 0.0001));
        Assert.True(layout.BarTopMm >= box.Y - 0.0001);
        Assert.True(layout.BarTopMm + layout.BarHeightMm <= box.Y + box.Height + 0.0001);

        // No human-readable digits under the bars: the barcode box carries the symbol only.
        Assert.DoesNotContain(layout.Texts, text => text.Text == "5901234123457");
        Assert.Equal(box.Y, layout.BarTopMm, 6);
        Assert.Equal(box.Height, layout.BarHeightMm, 6);
    }

    [Fact]
    public void A_long_name_is_shrunk_into_its_box_instead_of_running_into_the_next_field()
    {
        var label = Sample(
            name: "Augmentin 1g film coated tablets twenty one tablets per pack extra strength",
            company: "Al Nour Pharmacy and Medical Supplies, Giza branch, second floor");

        var layout = BarcodeLabelLayout.Build(label, new LabelSpec());

        foreach (var text in layout.Texts)
        {
            Assert.True(text.FontSizeMm > 0);
            Assert.True(BarcodeLabelLayout.EstimatedWidth(text.Text, text.FontSizeMm) <= text.WidthMm + 0.001,
                $"{text.Text} is wider than its box");
            Assert.True(text.FontSizeMm <= text.HeightMm, $"{text.Text} is taller than its box");
        }
    }

    [Fact]
    public void A_long_item_name_stays_on_one_line_and_ends_in_an_ellipsis()
    {
        var longName = Sample(name: "Augmentin 1g film coated tablets twenty one tablets per pack");
        var layout = BarcodeLabelLayout.Build(longName, new LabelSpec());
        var nameBox = layout.Boxes.Single(box => box.Field == LabelField.ItemName);

        var nameLines = layout.Texts.Where(text => text.YMm >= nameBox.Y - 0.0001).ToList();

        Assert.Single(nameLines);
        Assert.EndsWith("…", nameLines[0].Text);
        Assert.True(BarcodeLabelLayout.EstimatedWidth(nameLines[0].Text, nameLines[0].FontSizeMm) <= nameBox.Width + 0.001);
        Assert.True(nameLines[0].FontSizeMm >= BarcodeLabelLayout.MinimumTextMm);
    }

    [Fact]
    public void A_short_name_is_printed_whole_and_larger_than_a_long_one()
    {
        var spec = new LabelSpec();
        var shortName = BarcodeLabelLayout.Build(Sample(name: "Congestal 20 tabs"), spec);
        var longName = BarcodeLabelLayout.Build(
            Sample(name: "Augmentin 1g film coated tablets twenty one tablets per pack"), spec);

        string NameOf(BarcodeLabelLayout layout)
        {
            var box = layout.Boxes.Single(candidate => candidate.Field == LabelField.ItemName);
            return layout.Texts.Single(text => text.YMm >= box.Y - 0.0001).Text;
        }

        double FontOf(BarcodeLabelLayout layout)
        {
            var box = layout.Boxes.Single(candidate => candidate.Field == LabelField.ItemName);
            return layout.Texts.Single(text => text.YMm >= box.Y - 0.0001).FontSizeMm;
        }

        Assert.Equal("Congestal 20 tabs", NameOf(shortName));
        Assert.DoesNotContain("…", NameOf(shortName));
        Assert.True(FontOf(shortName) > FontOf(longName), "a short name must not be set at the long name's size");
        Assert.True(FontOf(shortName) > 2.5, $"a short name came out at {FontOf(shortName):0.00} mm");
    }

    [Fact]
    public void The_item_name_leads_the_pharmacy_name_until_it_has_to_be_cut()
    {
        var spec = new LabelSpec();

        // A name that fits is the larger of the two.
        var shortLayout = BarcodeLabelLayout.Build(Sample(name: "Congestal 20 tabs"), spec);
        var shortCompany = shortLayout.Texts.Single(text => text.Text == "Al Nour Pharmacy");
        var shortBand = shortLayout.Boxes.Single(box => box.Field == LabelField.ItemName);
        var shortName = shortLayout.Texts.Single(text => text.YMm >= shortBand.Y - 0.0001);
        Assert.True(shortName.FontSizeMm > shortCompany.FontSizeMm);

        // A name that has to be cut stops the pharmacy name shrinking any further than its floor.
        var longLayout = BarcodeLabelLayout.Build(
            Sample(name: "Augmentin 1g film coated tablets twenty one tablets per pack"), spec);
        var longCompany = longLayout.Texts.Single(text => text.Text == "Al Nour Pharmacy");
        var longBand = longLayout.Boxes.Single(box => box.Field == LabelField.ItemName);
        var longName = longLayout.Texts.Single(text => text.YMm >= longBand.Y - 0.0001);

        Assert.EndsWith("…", longName.Text);
        Assert.True(longName.FontSizeMm >= BarcodeLabelLayout.MinimumTextMm);
        Assert.Equal(BarcodeLabelLayout.MinimumCompanyNameMm, longCompany.FontSizeMm, 3);
    }

    [Fact]
    public void Every_field_prints_what_it_is_named_for()
    {
        var layout = BarcodeLabelLayout.Build(Sample(), new LabelSpec());

        Assert.Contains(layout.Texts, text => text.Text == "Al Nour Pharmacy" && text.Bold);
        Assert.Contains(layout.Texts, text => text.Text == "010 1234 5678");
        // The item's own code is what the label carries; the supplier's SKU never appears on it.
        Assert.Contains(layout.Texts, text => text.Text == "PH-000001" && text.Bold);
        Assert.DoesNotContain(layout.Texts, text => text.Text == "MED-0001");
        Assert.Contains(layout.Texts, text => text.Text == "08/2027");
        Assert.Contains(layout.Texts, text => text.Text == "EGP 12.50" && text.Bold);
        Assert.Contains(layout.Texts, text => text.Text == "Panadol Extra 24 tabs" && text.Bold);

        // The item name is the largest line on the label after the barcode, and the pharmacy name is
        // back to the size it had before the item name took the prominence.
        var nameBand = layout.Boxes.Single(box => box.Field == LabelField.ItemName);
        var itemName = layout.Texts.Where(text => text.Bold && text.YMm >= nameBand.Y - 0.0001)
            .OrderByDescending(text => text.FontSizeMm).First();
        var company = layout.Texts.Single(text => text.Text == "Al Nour Pharmacy");
        var code = layout.Texts.Single(text => text.Text == "PH-000001");
        Assert.True(itemName.FontSizeMm > company.FontSizeMm, "the item name should be the larger line");
        Assert.True(itemName.FontSizeMm > code.FontSizeMm, "the item name should be larger than the code");
    }

    // The reference encoding of "ABC-123" as Code 128 subset B, symbol by symbol.
    private const string Code128Reference =
        "1101001000010100011000100010110001000100011010011011100100111001101100111001011001011100101100001001100011101011";

    [Fact]
    public void A_code128_item_prints_bars_with_its_characters_under_them()
    {
        var label = new BarcodeLabel(Guid.NewGuid(), "MED-0007", "Betadine solution 15ml", 18m, "ABC-123",
            "EGP 18.00", "Al Nour Pharmacy", "2028-01-31", "010 1234 5678", "ABC-123");

        Assert.True(BarcodeSymbol.TryEncodeCode128("ABC-123", out var modules));
        Assert.Equal(Code128Reference, modules);

        var layout = BarcodeLabelLayout.Build(label, new LabelSpec());

        Assert.True(layout.IsScannable);
        Assert.Equal(string.Empty, layout.Problem);
        Assert.NotEmpty(layout.Bars);
        Assert.Contains(layout.Texts, text => text.Text == "ABC-123");

        var box = layout.Boxes.Single(candidate => candidate.Field == LabelField.Barcode);
        Assert.All(layout.Bars, bar => Assert.True(bar.XMm >= box.X - 0.0001));
        Assert.All(layout.Bars, bar => Assert.True(bar.XMm + bar.WidthMm <= box.X + box.Width + 0.0001));
    }

    [Fact]
    public void An_item_with_an_international_barcode_and_one_without_print_the_same_label()
    {
        var withEan = new BarcodeLabel(Guid.NewGuid(), "MED-0001", "Panadol Extra 24 tabs", 12.5m,
            "5901234123457", "EGP 12.50", "Al Nour Pharmacy", "2027-08-31", "010 1234 5678", "38728");
        var withoutEan = new BarcodeLabel(Guid.NewGuid(), "MED-0002", "Panadol Extra 24 tabs", 12.5m,
            string.Empty, "EGP 12.50", "Al Nour Pharmacy", "2027-08-31", "010 1234 5678", "38728");

        var spec = new LabelSpec();
        var first = BarcodeLabelLayout.Build(withEan, spec);
        var second = BarcodeLabelLayout.Build(withoutEan, spec);

        Assert.Equal("PH-038728", withEan.PrintedCode);
        Assert.Equal("PH-038728", withoutEan.PrintedCode);

        // Identical bars, module for module, and identical text: the supplier's code changes nothing.
        Assert.Equal(first.Bars.Select(bar => (Math.Round(bar.XMm, 4), Math.Round(bar.WidthMm, 4))),
            second.Bars.Select(bar => (Math.Round(bar.XMm, 4), Math.Round(bar.WidthMm, 4))));
        Assert.Equal(first.Texts.Select(text => text.Text), second.Texts.Select(text => text.Text));
        Assert.DoesNotContain(first.Texts, text => text.Text.Contains("5901234123457", StringComparison.Ordinal));
        Assert.True(first.IsScannable && second.IsScannable);
    }

    [Theory]
    [InlineData("1", "PH-000001")]
    [InlineData("38728", "PH-038728")]
    [InlineData("00038728", "PH-038728")]
    [InlineData("5901234123457", "5901234123457")]
    [InlineData("ABC-123", "ABC-123")]
    [InlineData("", "")]
    public void An_internal_code_prints_with_its_prefix_and_six_digits(string stored, string printed)
    {
        Assert.Equal(printed, BarcodeFormats.ForPrint(stored));
    }

    [Theory]
    [InlineData("PH-000001", "1")]
    [InlineData("PH-038728", "38728")]
    [InlineData("ph-000042", "42")]
    [InlineData("5901234123457", null)]
    [InlineData("PH-", null)]
    [InlineData("PH-1234567", null)]
    [InlineData("ABC-123", null)]
    public void A_printed_internal_code_resolves_back_to_what_is_stored(string printed, string? stored)
    {
        Assert.Equal(stored, BarcodeFormats.ForLookup(printed));
    }

    [Fact]
    public void Both_ends_of_the_internal_range_print_as_nine_characters()
    {
        var first = new BarcodeLabel(Guid.NewGuid(), "MED-0001", "Panadol Extra 24 tabs", 12.5m, "1",
            "EGP 12.50", "Al Nour Pharmacy", "2027-08-31");
        var last = new BarcodeLabel(Guid.NewGuid(), "MED-0002", "Panadol Extra 24 tabs", 12.5m, "38728",
            "EGP 12.50", "Al Nour Pharmacy", "2027-08-31");

        Assert.Equal("PH-000001", first.PrintedCode);
        Assert.Equal("PH-038728", last.PrintedCode);
        Assert.Equal(9, first.PrintedCode.Length);
        Assert.Equal(9, last.PrintedCode.Length);

        var layout = BarcodeLabelLayout.Build(first, new LabelSpec());
        Assert.True(layout.IsScannable, layout.Problem);
        Assert.NotEmpty(layout.Bars);
        Assert.Contains(layout.Texts, text => text.Text == "PH-000001");
    }

    [Theory]
    [InlineData("1")]
    [InlineData("38728")]
    [InlineData("42")]
    public void No_bar_ever_crosses_the_barcode_box(string internalCode)
    {
        var label = new BarcodeLabel(Guid.NewGuid(), "MED-0009", "Panadol Extra 24 tabs", 12.5m, "5901234123457",
            "EGP 12.50", "Al Nour Pharmacy", "2027-08-31", "010 1234 5678", internalCode);

        var layout = BarcodeLabelLayout.Build(label, new LabelSpec());
        var box = layout.Boxes.Single(candidate => candidate.Field == LabelField.Barcode);

        Assert.True(layout.IsScannable, layout.Problem);
        Assert.NotEmpty(layout.Bars);
        Assert.All(layout.Bars, bar => Assert.True(bar.XMm >= box.X - 0.0001,
            $"{internalCode}: a bar starts left of the box"));
        Assert.All(layout.Bars, bar => Assert.True(bar.XMm + bar.WidthMm <= box.X + box.Width + 0.0001,
            $"{internalCode}: a bar runs past the box"));
        Assert.True(layout.ModuleWidthMm >= BarcodeLabelLayout.MinimumModuleWidthMm,
            $"{internalCode}: modules are {layout.ModuleWidthMm:0.000} mm wide");
    }

    [Fact]
    public void A_twenty_character_code_is_refused_rather_than_printed_where_it_cannot_be_read()
    {
        var label = new BarcodeLabel(Guid.NewGuid(), "MED-0010", "Augmentin 1g tablets", 64.75m,
            "5901234123457", "EGP 64.75", "Al Nour Pharmacy", "2027-08-31", "", "SUPPLIER-CODE-123456");

        var layout = BarcodeLabelLayout.Build(label, new LabelSpec());

        Assert.False(layout.IsScannable);
        Assert.Empty(layout.Bars);
        Assert.StartsWith("Augmentin 1g tablets", layout.Problem);
        Assert.Contains("too long for a 50 × 30 mm label", layout.Problem);
        Assert.Contains("a scanner needs 250 µm", layout.Problem);

        var loc = new Loc();
        loc.SetLanguage(false);
        var queue = new LabelPrintViewModel([label], new LabelSpec(), loc);
        Assert.False(queue.CanPrint);
        Assert.Contains("Augmentin 1g tablets", queue.LayoutMessage);
    }

    [Fact]
    public void An_ean13_item_prints_bars_and_no_characters_under_them()
    {
        var layout = BarcodeLabelLayout.Build(Sample(), new LabelSpec());

        Assert.True(layout.IsScannable);
        Assert.NotEmpty(layout.Bars);
        Assert.DoesNotContain(layout.Texts, text => text.Text == "5901234123457");
    }

    [Fact]
    public void A_code_that_neither_symbology_can_carry_is_refused_and_names_the_item()
    {
        var label = new BarcodeLabel(Guid.NewGuid(), "MED-0008", "Zinc 50mg", 9m, "ZINC\u00C4-01", "EGP 9.00",
            "Al Nour Pharmacy", "2028-01-31");

        var layout = BarcodeLabelLayout.Build(label, new LabelSpec());

        Assert.False(layout.IsScannable);
        Assert.Empty(layout.Bars);
        Assert.StartsWith("Zinc 50mg", layout.Problem);
        Assert.Contains("cannot be printed as a barcode", layout.Problem);

        var loc = new Loc();
        loc.SetLanguage(false);
        var queue = new LabelPrintViewModel([label], new LabelSpec(), loc);
        Assert.False(queue.CanPrint);
        Assert.Contains("Zinc 50mg", queue.LayoutMessage);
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
        Assert.Equal("Al Nour Pharmacy", BarcodeLabelFactory.From(product, loc).CompanyName);
        Assert.Equal("08/2027", BarcodeLabelFactory.From(product, loc, "2027-08-31").ExpireDate);

        loc.SetLanguage(true);
        Assert.Equal("بنادول إكسترا", BarcodeLabelFactory.From(product, loc).Name);
    }
}
