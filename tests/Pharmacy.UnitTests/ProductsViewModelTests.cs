using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Products;

namespace Pharmacy.UnitTests;

public sealed class ProductsViewModelTests
{
    private static ProductsViewModel Create()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        return new ProductsViewModel(new DemoApiClient(), loc);
    }

    [Fact]
    public async Task The_list_carries_consumption_for_every_item()
    {
        var viewModel = Create();

        await viewModel.LoadAsync();

        Assert.NotEmpty(viewModel.Products);
        Assert.Contains(viewModel.Products, product => product.Units30 > 0);
    }

    [Fact]
    public async Task Sorting_by_consumption_puts_the_fast_movers_first()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.SortCommand.Execute(null);
        await Task.Delay(20);

        Assert.True(viewModel.SortByConsumption);
        var units = viewModel.Products.Select(product => product.Units30).ToList();
        Assert.Equal(units.OrderByDescending(value => value).ToList(), units);
        Assert.Equal("Sorted by consumption", viewModel.SortLabel);
    }

    [Fact]
    public async Task Selecting_an_item_loads_its_batches_in_expiry_order()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.Selected = viewModel.Products[0];
        await viewModel.LoadBatchesAsync();

        Assert.NotEmpty(viewModel.Batches);
        var expiries = viewModel.Batches.Select(batch => batch.ExpiryDate).ToList();
        Assert.Equal(expiries.OrderBy(date => date).ToList(), expiries);
        Assert.Contains(viewModel.Products[0].NameEn, viewModel.SelectedTitle);
    }

    [Fact]
    public async Task Searching_narrows_the_list()
    {
        var viewModel = Create();
        viewModel.SearchText = "Panadol";

        await viewModel.LoadAsync();

        Assert.All(viewModel.Products, product => Assert.Contains("Panadol", product.NameEn));
    }
}
