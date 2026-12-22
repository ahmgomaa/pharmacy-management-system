using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Sales;

namespace Pharmacy.UnitTests;

/// <summary>
/// A USB scanner types the digits and then Enter, so it walks the same path as a cashier typing a code.
/// These cover the part the till had to learn: a code that came off a printed label finds its item.
/// </summary>
public sealed class BarcodeScanTests
{
    private static (SaleViewModel ViewModel, DemoApiClient Client) Create()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var client = new DemoApiClient();
        return (new SaleViewModel(client, loc), client);
    }

    [Fact]
    public async Task A_scanned_barcode_fills_the_row_with_its_item()
    {
        var (viewModel, client) = Create();
        var catalogue = await client.GetPageAsync(null, 1, 50, CancellationToken.None);
        var product = catalogue.Value!.Items.First();
        var barcode = DemoApiClient.DemoBarcode(product.Id);

        var row = new SaleEntryRow { Code = barcode };
        var committed = await viewModel.CommitRowAsync(row);

        Assert.True(committed, viewModel.StatusMessage);
        Assert.Single(viewModel.Cart);
        Assert.Equal(product.Sku, viewModel.Cart[0].Sku);
        Assert.Equal(product.NameEn, viewModel.Cart[0].NameEn);
    }

    [Fact]
    public async Task A_typed_sku_still_fills_the_row()
    {
        var (viewModel, client) = Create();
        var catalogue = await client.GetPageAsync(null, 1, 50, CancellationToken.None);
        var product = catalogue.Value!.Items.First();

        var row = new SaleEntryRow { Code = product.Sku };
        var committed = await viewModel.CommitRowAsync(row);

        Assert.True(committed, viewModel.StatusMessage);
        Assert.Equal(product.Sku, viewModel.Cart[0].Sku);
    }

    [Fact]
    public async Task An_unknown_code_is_reported_on_the_row_and_adds_nothing()
    {
        var viewModel = Create().ViewModel;

        var row = new SaleEntryRow { Code = "0000000000000" };
        var committed = await viewModel.CommitRowAsync(row);

        Assert.False(committed);
        Assert.Empty(viewModel.Cart);
        Assert.True(row.HasError);
        Assert.Equal(viewModel.StatusMessage, row.Error);
    }
}
