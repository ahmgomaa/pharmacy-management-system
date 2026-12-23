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

    private static (ProductEditViewModel ViewModel, DemoApiClient Client) CreateEditing()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var client = new DemoApiClient();
        var viewModel = new ProductEditViewModel(client, loc, Product());
        return (viewModel, client);
    }

    [Fact]
    public async Task A_negative_minimum_stock_is_refused_before_the_save()
    {
        var (viewModel, _) = CreateEditing();
        viewModel.MinimumStock = "-5";

        Assert.False(await viewModel.SaveAsync());
        Assert.Equal("The minimum stock has to be zero or more.", viewModel.MinimumStockError);
        Assert.True(viewModel.HasMinimumStockError);
    }

    [Fact]
    public async Task The_minimum_stock_the_pharmacist_typed_goes_with_the_save()
    {
        var (viewModel, client) = CreateEditing();
        viewModel.MinimumStock = "15";

        Assert.True(await viewModel.SaveAsync(), viewModel.StatusMessage);
        Assert.Equal(15m, client.LastMinimumStock);
    }

    [Fact]
    public async Task A_price_change_without_a_reason_is_refused_before_the_save()
    {
        var (viewModel, _) = CreateEditing();
        viewModel.SellingPrice = "99.00";

        Assert.True(viewModel.RequiresPriceReason);
        Assert.False(await viewModel.SaveAsync());
        Assert.Equal("A price change needs a reason.", viewModel.PriceReasonError);
    }

    [Fact]
    public async Task A_price_change_with_a_reason_is_saved_with_it()
    {
        var (viewModel, client) = CreateEditing();
        viewModel.SellingPrice = "99.00";
        viewModel.PriceChangeReason = "Manufacturer increase from 1 January";

        Assert.True(await viewModel.SaveAsync(), viewModel.StatusMessage);
        Assert.Equal("Manufacturer increase from 1 January", client.LastPriceChangeReason);
    }

    [Fact]
    public async Task An_unchanged_price_does_not_ask_for_a_reason()
    {
        var (viewModel, _) = CreateEditing();

        Assert.False(viewModel.RequiresPriceReason);
        Assert.True(await viewModel.SaveAsync(), viewModel.StatusMessage);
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
        editor.PriceChangeReason = "Repricing";

        Assert.False(await editor.SaveAsync());
        Assert.Contains("changed somewhere else", editor.StatusMessage);
    }

    [Fact]
    public async Task A_saved_product_keeps_the_trimmed_fields_and_raises_saved()
    {
        var editor = Create();
        editor.Sku = "  MED-0001 ";
        editor.SellingPrice = "90.25";
        editor.PriceChangeReason = "Repricing";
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

    [Fact]
    public async Task The_default_shelf_is_saved_with_the_product()
    {
        var (viewModel, client) = CreateEditing();
        viewModel.DefaultLocationCode = "Z1-C03-S2-B1";

        Assert.True(await viewModel.SaveAsync(), viewModel.StatusMessage);
        var saved = (await client.GetProductAsync(ProductId, CancellationToken.None)).Value!;
        Assert.Equal("Z1-C03-S2-B1", saved.DefaultLocationCode);
    }

    [Fact]
    public async Task A_new_product_editor_opens_with_the_next_code_and_saves_as_a_create()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var client = new DemoApiClient();

        var editor = ProductEditViewModel.ForNew(client, loc, "MED-0007");
        Assert.True(editor.IsNew);
        Assert.Equal("MED-0007", editor.Sku);
        Assert.Equal("New product", editor.Title);

        var saved = false;
        editor.Saved += _ => saved = true;

        editor.NameEn = "New item";
        editor.NameAr = "\u0635\u0646\u0641 \u062c\u062f\u064a\u062f";
        editor.SellingPrice = "12.50";
        editor.UnitsPerPack = "20";

        Assert.True(await editor.SaveAsync(), editor.StatusMessage);
        Assert.True(saved);
    }

    [Fact]
    public async Task A_new_product_never_asks_why_the_price_moved()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var client = new DemoApiClient();
        var editor = ProductEditViewModel.ForNew(client, loc, "MED-9001");

        editor.SellingPrice = "40.00";

        Assert.False(editor.RequiresPriceReason);

        editor.NameEn = "Another item";
        editor.NameAr = "\u0635\u0646\u0641 \u0622\u062e\u0631";
        editor.UnitsPerPack = "10";

        Assert.True(await editor.SaveAsync(), editor.StatusMessage);
    }

    [Fact]
    public void The_control_schedule_reads_as_words_and_writes_the_constant()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var editor = ProductEditViewModel.ForNew(new DemoApiClient(), loc, "MED-9002");

        Assert.Equal("None", editor.SelectedControlSchedule!.Label);
        Assert.Equal("NONE", editor.ControlSchedule);
        Assert.Equal(5, editor.ControlScheduleOptions.Count);

        editor.SelectedControlSchedule = editor.ControlScheduleOptions.Single(option => option.Value == "SCHEDULE_2");

        Assert.Equal("Schedule 2", editor.SelectedControlSchedule.Label);
        Assert.Equal("SCHEDULE_2", editor.ControlSchedule);
    }

    [Fact]
    public void An_existing_control_schedule_shows_its_words_too()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var product = Product() with { ControlSchedule = "PSYCHOTROPIC" };

        var editor = new ProductEditViewModel(new DemoApiClient(), loc, product);

        Assert.Equal("Psychotropic", editor.SelectedControlSchedule!.Label);
        Assert.Equal("PSYCHOTROPIC", editor.ControlSchedule);
    }
}
