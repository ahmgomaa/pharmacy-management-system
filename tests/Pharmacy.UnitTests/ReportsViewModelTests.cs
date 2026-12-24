using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Reports;

namespace Pharmacy.UnitTests;

public sealed class ReportsViewModelTests
{
    private static readonly DateOnly Today = Pharmacy.Domain.Rules.CairoTime.Today;

    private static ReportsViewModel Create(DateOnly today)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var api = new DemoApiClient();
        return new ReportsViewModel(api, loc, () => today,
            new Pharmacy.Desktop.Core.Data.ReportsGateway(() => new DemoReportsStore(api)));
    }

    [Fact]
    public async Task The_stock_report_separates_what_is_on_the_shelf_from_what_can_be_sold()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();

        Assert.NotEmpty(viewModel.StockRows);
        Assert.All(viewModel.StockRows, row => Assert.True(row.Available <= row.OnHand));
        Assert.Contains(viewModel.StockRows, row => row.Quarantined > 0);
        Assert.Contains(viewModel.StockRows, row => row.Expired > 0);

        // Short of the minimum is judged on what can be sold, so a quarantined or expired batch cannot hide it.
        var expected = viewModel.StockRows.Count(row => row.Available <= row.MinimumStock && row.MinimumStock > 0);
        Assert.Equal(expected.ToString(CultureInfo.InvariantCulture), viewModel.StockBelowMinimumLabel);
    }

    [Fact]
    public void The_default_range_covers_the_last_thirty_days()
    {
        var viewModel = Create(Today);

        Assert.Equal(Today.AddDays(-30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), viewModel.FromText);
        Assert.Equal(Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), viewModel.ToText);
    }

    [Fact]
    public async Task All_three_reports_load_their_rows()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();

        Assert.Null(viewModel.StatusMessage);
        Assert.NotEmpty(viewModel.SalesRows);
        Assert.NotEmpty(viewModel.StockRows);
        Assert.NotEmpty(viewModel.ProfitRows);
    }

    [Fact]
    public async Task The_profit_totals_are_revenue_minus_cost_minus_refunds()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();

        var revenue = viewModel.ProfitRows.Sum(row => row.Revenue);
        var cost = viewModel.ProfitRows.Sum(row => row.Cost);
        var refunds = viewModel.ProfitRows.Sum(row => row.Refunds);
        Assert.Equal(revenue, cost + refunds + viewModel.ProfitRows.Sum(row => row.Profit));
        Assert.All(viewModel.ProfitRows,
            row => Assert.Equal(row.Revenue - row.Cost - row.Refunds, row.Profit));
        Assert.Equal("EGP " + revenue.ToString("0.00", CultureInfo.InvariantCulture), viewModel.ProfitRevenueLabel);
    }

    [Fact]
    public async Task The_sales_and_stock_totals_add_up_across_the_rows()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();

        var receipts = viewModel.SalesRows.Sum(row => row.Receipts);
        Assert.Equal(receipts.ToString(CultureInfo.InvariantCulture), viewModel.SalesReceiptsLabel);
        Assert.Equal(viewModel.StockRows.Count.ToString(CultureInfo.InvariantCulture), viewModel.StockItemCountLabel);
    }

    [Fact]
    public async Task A_date_that_is_not_a_date_is_refused_with_a_message()
    {
        var viewModel = Create(Today);

        viewModel.FromText = "22-12-2026";
        await viewModel.LoadAsync();

        Assert.Equal("Dates must be written as yyyy-MM-dd.", viewModel.StatusMessage);
        Assert.True(viewModel.HasStatus);
        Assert.Empty(viewModel.SalesRows);
    }
}
