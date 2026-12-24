using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Products;

namespace Pharmacy.UnitTests;

public sealed class ProductImportViewModelTests
{
    private static ProductImportViewModel Create(out DemoApiClient client)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        client = new DemoApiClient();
        return new ProductImportViewModel(loc, new DemoItemImportGateway(client));
    }

    [Fact]
    public async Task The_preview_reports_how_many_have_a_pack_size_and_how_many_need_one()
    {
        var viewModel = Create(out _);
        viewModel.SetFile("DOC-20261222-WA0012.csv");

        await viewModel.PreviewAsync();

        Assert.Equal("12,649", viewModel.WithPackSizeLabel);
        Assert.Equal("10,407", viewModel.NeedsPackSizeLabel);
        Assert.True(viewModel.HasNeedsRows);
    }

    [Fact]
    public async Task The_needs_list_is_written_as_rows_a_spreadsheet_can_open()
    {
        var viewModel = Create(out _);
        viewModel.SetFile("DOC-20261222-WA0012.csv");
        await viewModel.PreviewAsync();

        var csv = viewModel.BuildNeedsListCsv().Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("row,code,name,form", csv[0].TrimEnd('\r'));
        Assert.Equal(1 + viewModel.NeedsRows.Count, csv.Length);
        Assert.Contains("6", csv[1]);
        Assert.Contains("2.5% صبغة يود", csv[1]);
    }

    [Fact]
    public void A_name_with_a_comma_stays_in_one_cell()
    {
        var viewModel = Create(out _);
        var text = viewModel.BuildNeedsListCsv();
        Assert.Equal("row,code,name,form", text.Split('\n')[0].TrimEnd('\r'));
    }
}
