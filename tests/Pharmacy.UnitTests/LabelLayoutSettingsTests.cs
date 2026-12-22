using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Labels;
using Pharmacy.Desktop.Core.Printing;

namespace Pharmacy.UnitTests;

/// <summary>
/// A layout can be edited on the Printers tab, so the checks that decide whether it may print have to
/// hold for numbers a person typed, not only for the reference's.
/// </summary>
public sealed class LabelLayoutSettingsTests
{
    private static IReadOnlyList<LabelFieldBox> Move(LabelField field, Func<LabelFieldBox, LabelFieldBox> change) =>
        LabelLayoutSettings.Defaults
            .Select(box => box.Field == field ? change(box) : box)
            .ToList();

    private static LabelPrintViewModel Queue(IReadOnlyList<LabelFieldBox>? fields = null)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var label = new BarcodeLabel(Guid.NewGuid(), "MED-0001", "Panadol Extra", 12.5m, "5901234123457",
            "EGP 12.50", "Al Nour Pharmacy", "2027-08-31");
        return new LabelPrintViewModel([label], new LabelSpec(), loc, fields);
    }

    [Fact]
    public void The_stored_defaults_are_the_reference_layout_and_they_print()
    {
        var check = LabelLayoutSettings.Validate(LabelLayoutSettings.Defaults);

        Assert.True(check.IsValid, check.Message);
        Assert.Equal(string.Empty, check.Message);
        Assert.True(Queue().CanPrint);
    }

    [Fact]
    public void A_layout_that_was_moved_into_another_field_is_refused_by_name()
    {
        var fields = Move(LabelField.ExpireDate, box => box with { X = 60 });

        var check = LabelLayoutSettings.Validate(fields);

        Assert.False(check.IsValid);
        Assert.Contains("Item code overlaps Expire date.", check.Message);
    }

    [Fact]
    public void A_layout_that_leaves_the_label_is_refused()
    {
        var fields = Move(LabelField.ItemName, box => box with { Y = 1000 });

        var check = LabelLayoutSettings.Validate(fields);

        Assert.False(check.IsValid);
        Assert.Contains("Item name runs off the label.", check.Message);
    }

    [Fact]
    public void A_field_with_no_size_is_refused()
    {
        var fields = Move(LabelField.Price, box => box with { Width = 0 });

        var check = LabelLayoutSettings.Validate(fields);

        Assert.False(check.IsValid);
        Assert.Contains("Price has no size.", check.Message);
    }

    [Fact]
    public void A_field_that_is_missing_or_twice_is_refused()
    {
        var missing = LabelLayoutSettings.Defaults.Where(field => field.Field != LabelField.ExpireDate).ToList();
        Assert.Contains("Expire date has no box on the label.", LabelLayoutSettings.Validate(missing).Message);

        var twice = LabelLayoutSettings.Defaults.ToList();
        twice.Add(new LabelFieldBox(LabelField.Price, 60, 900, 300, 100));
        Assert.Contains("Price is on the label twice.", LabelLayoutSettings.Validate(twice).Message);
    }

    [Fact]
    public void An_empty_layout_is_refused()
    {
        Assert.False(LabelLayoutSettings.Validate([]).IsValid);
        Assert.False(LabelLayoutSettings.Validate(null).IsValid);
    }

    [Fact]
    public void A_queue_with_an_overlapping_layout_will_not_print_and_says_why()
    {
        var fields = Move(LabelField.ExpireDate, box => box with { X = 60 });
        var viewModel = Queue(fields);

        Assert.False(viewModel.CanPrint);
        Assert.False(viewModel.LayoutCheck.IsValid);
        Assert.StartsWith("The label cannot print:", viewModel.LayoutMessage);
        Assert.Contains("Item code overlaps Expire date.", viewModel.LayoutMessage);
        Assert.Single(viewModel.Copies());
    }

    [Fact]
    public void An_edited_but_valid_layout_is_what_the_label_is_built_from()
    {
        var fields = Move(LabelField.CompanyName, box => box with { Y = 40 });
        var layout = BarcodeLabelLayout.Build(
            new BarcodeLabel(Guid.NewGuid(), "MED-0001", "Panadol", 12.5m, "5901234123457", "EGP 12.50"),
            new LabelSpec(), fields);

        var company = layout.Boxes.Single(box => box.Field == LabelField.CompanyName);
        Assert.Equal(40 * (30.0 / 1040), company.Y, 6);
    }
}
