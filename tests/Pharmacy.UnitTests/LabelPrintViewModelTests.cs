using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Labels;
using Pharmacy.Desktop.Core.Printing;

namespace Pharmacy.UnitTests;

public sealed class LabelPrintViewModelTests
{
    private static BarcodeLabel Label(string name, string barcode) =>
        new(Guid.NewGuid(), "MED-0001", name, 12.5m, barcode, "EGP 12.50");

    private static LabelPrintViewModel Create(params BarcodeLabel[] labels)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        return new LabelPrintViewModel(labels, new LabelSpec(), loc);
    }

    [Fact]
    public void Every_item_starts_with_one_copy()
    {
        var viewModel = Create(Label("Panadol", "5901234123457"), Label("Congestal", "4006381333931"));

        Assert.Equal(2, viewModel.Items.Count);
        Assert.Equal(2, viewModel.TotalLabels);
        Assert.Equal("2 labels", viewModel.TotalLabel);
        Assert.True(viewModel.HasItems);
    }

    [Fact]
    public void Copies_follow_the_quantities_in_queue_order()
    {
        var viewModel = Create(Label("Panadol", "5901234123457"), Label("Congestal", "4006381333931"));
        viewModel.Items[0].Quantity = 3;

        var copies = viewModel.Copies();

        Assert.Equal(4, copies.Count);
        Assert.Equal("Panadol", copies[0].Name);
        Assert.Equal("Panadol", copies[2].Name);
        Assert.Equal("Congestal", copies[3].Name);
        Assert.Equal("4 labels", viewModel.TotalLabel);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(7, 7)]
    [InlineData(400, 99)]
    public void A_quantity_stays_between_one_and_ninety_nine(int given, int expected)
    {
        var viewModel = Create(Label("Panadol", "5901234123457"));

        viewModel.Items[0].Quantity = given;

        Assert.Equal(expected, viewModel.Items[0].Quantity);
        Assert.Equal(expected, viewModel.TotalLabels);
    }

    [Fact]
    public void One_each_resets_every_line()
    {
        var viewModel = Create(Label("Panadol", "5901234123457"), Label("Congestal", "4006381333931"));
        viewModel.SetQuantityForAll(6);

        viewModel.SetOneEachCommand.Execute(null);

        Assert.All(viewModel.Items, item => Assert.Equal(1, item.Quantity));
        Assert.Equal(2, viewModel.TotalLabels);
    }

    [Fact]
    public void Removing_an_item_takes_its_copies_with_it()
    {
        var viewModel = Create(Label("Panadol", "5901234123457"), Label("Congestal", "4006381333931"));
        viewModel.Items[1].Quantity = 4;
        var changed = 0;
        viewModel.Changed += () => changed++;

        viewModel.RemoveCommand.Execute(viewModel.Items[1]);

        Assert.Single(viewModel.Items);
        Assert.Equal(1, viewModel.TotalLabels);
        Assert.True(changed > 0);
        Assert.Same(viewModel.Items[0], viewModel.Selected);
    }

    [Fact]
    public void Clearing_the_queue_leaves_nothing_to_print()
    {
        var viewModel = Create(Label("Panadol", "5901234123457"));

        viewModel.ClearCommand.Execute(null);

        Assert.Empty(viewModel.Items);
        Assert.Empty(viewModel.Copies());
        Assert.False(viewModel.HasItems);
        Assert.False(viewModel.HasSelection);
        Assert.Equal("0 labels", viewModel.TotalLabel);
    }
}
