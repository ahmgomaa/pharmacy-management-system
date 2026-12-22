using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Products;

namespace Pharmacy.UnitTests;

public sealed class ProductEditViewModelTests
{
    private static readonly Guid ProductId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static ProductEditDto Product(int rowVersion = 1) => new(
        ProductId, "MED-0001", "Cataflam 50mg 20 tabs", "كاتافلام 50 مجم 20 قرص", "Diclofenac potassium",
        "Tablets", 20, 86.00m, false, "NONE", true, rowVersion);

    private static ProductEditViewModel Create(ProductEditDto? product = null)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        return new ProductEditViewModel(new DemoApiClient(), loc, product ?? Product());
    }

    [Fact]
    public void The_dialog_starts_from_the_product_it_was_given()
    {
        var editor = Create();

        Assert.Equal("MED-0001", editor.Sku);
        Assert.Equal("86.00", editor.SellingPrice);
        Assert.Equal("20", editor.UnitsPerPack);
        Assert.Equal("NONE", editor.ControlSchedule);
        Assert.True(editor.IsActive);
        Assert.False(editor.RequiresRx);
    }

    [Fact]
    public async Task A_blank_code_is_refused_and_marked_on_the_field()
    {
        var editor = Create();
        editor.Sku = "   ";

        Assert.False(await editor.SaveAsync());
        Assert.True(editor.HasSkuError);
        Assert.Equal("The code is required.", editor.SkuError);
    }

    [Fact]
    public async Task A_blank_arabic_name_is_refused()
    {
        var editor = Create();
        editor.NameAr = string.Empty;

        Assert.False(await editor.SaveAsync());
        Assert.Equal("The Arabic name is required.", editor.NameArError);
    }

    [Fact]
    public async Task A_price_that_is_not_a_number_is_refused()
    {
        var editor = Create();
        editor.SellingPrice = "eighty";

        Assert.False(await editor.SaveAsync());
        Assert.True(editor.HasPriceError);
    }

    [Fact]
    public async Task A_negative_price_is_refused()
    {
        var editor = Create();
        editor.SellingPrice = "-1";

        Assert.False(await editor.SaveAsync());
        Assert.True(editor.HasPriceError);
    }

    [Fact]
    public async Task A_pack_of_zero_is_refused()
    {
        var editor = Create();
        editor.UnitsPerPack = "0";

        Assert.False(await editor.SaveAsync());
        Assert.Equal("Units per pack must be greater than zero.", editor.UnitsError);
    }

    [Fact]
    public async Task A_product_changed_somewhere_else_is_refused_with_the_conflict_message()
    {
        var editor = Create(Product(rowVersion: 9));
        editor.SellingPrice = "90.00";

        Assert.False(await editor.SaveAsync());
        Assert.Contains("changed somewhere else", editor.StatusMessage);
    }

    [Fact]
    public async Task A_saved_product_keeps_the_trimmed_fields_and_raises_saved()
    {
        var editor = Create();
        editor.Sku = "  MED-0001 ";
        editor.SellingPrice = "90.25";
        ProductEditDto? saved = null;
        editor.Saved += product => saved = product;

        Assert.True(await editor.SaveAsync());
        Assert.NotNull(saved);
        Assert.Equal("MED-0001", saved!.Sku);
        Assert.Equal(90.25m, saved.SellingPrice);
        Assert.Equal(2, saved.RowVersion);
    }

    [Fact]
    public void Cancelling_raises_cancelled()
    {
        var editor = Create();
        var cancelled = false;
        editor.Cancelled += () => cancelled = true;

        editor.CancelCommand.Execute(null);

        Assert.True(cancelled);
    }
}
