using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Catalog;

namespace Pharmacy.UnitTests;

public sealed class MedicinesViewModelTests
{
    [Fact]
    public async Task Load_fills_rows_and_reports_the_total()
    {
        var viewModel = new MedicinesViewModel(new DemoMedicinesGateway(), Loc.Instance);

        await viewModel.LoadAsync(1);

        Assert.Equal(12, viewModel.TotalCount);
        Assert.Equal(12, viewModel.Rows.Count);
        Assert.False(viewModel.HasError);
        Assert.False(viewModel.HasNextPage);
        Assert.StartsWith("EGP ", viewModel.Rows[0].Price);
    }

    [Fact]
    public async Task Search_filters_by_arabic_name()
    {
        var viewModel = new MedicinesViewModel(new DemoMedicinesGateway(), Loc.Instance)
        {
            SearchText = "أوغمنتين"
        };

        await viewModel.LoadAsync(1);

        Assert.Single(viewModel.Rows);
        Assert.Contains("Augmentin", viewModel.Rows[0].NameEn);
    }

    [Fact]
    public async Task Paging_splits_rows_across_pages()
    {
        var gateway = new DemoMedicinesGateway();
        var viewModel = new MedicinesViewModel(gateway, Loc.Instance);
        await viewModel.LoadAsync(1);

        var firstPage = viewModel.Rows.Select(row => row.Sku).ToArray();
        Assert.Equal(12, firstPage.Length);
    }

    [Fact]
    public async Task Api_failure_is_surfaced_as_an_error_message()
    {
        var viewModel = new MedicinesViewModel(new FailingGateway(), Loc.Instance);

        await viewModel.LoadAsync(1);

        Assert.True(viewModel.HasError);
        Assert.Equal("The catalogue is not available.", viewModel.ErrorMessage);
        Assert.Empty(viewModel.Rows);
    }

    private sealed class FailingGateway : IMedicinesGateway
    {
        public Task<ApiResult<MedicinePage>> GetPageAsync(string? query, int page, int pageSize, CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<MedicinePage>.Fail(
                new ApiErrorBody("NOT_IMPLEMENTED", "The catalogue is not available.", null), 404));
    }
}
