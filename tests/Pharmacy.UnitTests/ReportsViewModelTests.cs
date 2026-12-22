using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Reports;

namespace Pharmacy.UnitTests;

public sealed class ReportsViewModelTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);

    private static ReportsViewModel Create(DateOnly today)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        return new ReportsViewModel(new DemoApiClient(), loc, () => today);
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
        Assert.Equal("EGP " + revenue.ToString("#,##0.00", CultureInfo.InvariantCulture), viewModel.ProfitRevenueLabel);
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

    [Fact]
    public async Task The_calendar_tab_opens_on_the_day_it_is_given()
    {
        var viewModel = Create(Today);
        await viewModel.LoadAsync();

        await viewModel.ShowCalendarAsync(Today.AddDays(-3));

        Assert.Equal(6, viewModel.SelectedTab);
        Assert.Equal(Today.AddDays(-3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), viewModel.Calendar.SelectedDayLabel);
        Assert.NotEmpty(viewModel.Calendar.DayReceipts);
    }

    [Fact]
    public async Task The_quick_range_buttons_set_the_dates_and_reload()
    {
        var viewModel = Create(Today);

        viewModel.SetRangeCommand.Execute("today");
        await viewModel.LoadAsync();

        Assert.Equal(Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), viewModel.FromText);
        Assert.Equal(Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), viewModel.ToText);
        Assert.Null(viewModel.StatusMessage);
        Assert.NotEmpty(viewModel.SalesRows);
    }

    [Fact]
    public async Task The_item_sales_tab_carries_units_value_and_share()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();

        Assert.NotEmpty(viewModel.ItemRows);
        var quantities = viewModel.ItemRows.Select(row => row.Quantity).ToList();
        Assert.Equal(quantities.OrderByDescending(value => value).ToList(), quantities);
        Assert.All(viewModel.ItemRows, row => Assert.EndsWith("%", row.ShareLabel));
    }

    [Fact]
    public async Task A_group_opens_to_its_items_and_closes_again()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();
        viewModel.ItemGroupBy = "category";

        var groups = viewModel.ItemRows.ToList();
        Assert.NotEmpty(groups);
        Assert.All(groups, group => Assert.True(group.IsGroup));
        Assert.All(groups, group => Assert.False(group.IsExpanded));

        var group = groups[0];
        var collapsedCount = viewModel.ItemRows.Count;
        var valueWhileCollapsed = viewModel.ItemValueLabel;

        viewModel.ToggleGroupCommand.Execute(group);

        Assert.True(group.IsExpanded);
        Assert.Equal(collapsedCount + group.Children.Count, viewModel.ItemRows.Count);
        Assert.Equal(group.Children.Sum(child => child.Quantity), group.Quantity);
        // The summary above the grid counts each item once, open or closed.
        Assert.Equal(valueWhileCollapsed, viewModel.ItemValueLabel);

        viewModel.ToggleGroupCommand.Execute(group);

        Assert.False(group.IsExpanded);
        Assert.Equal(collapsedCount, viewModel.ItemRows.Count);
    }

    [Fact]
    public async Task Every_money_figure_uses_the_one_formatter()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var viewModel = Create(Today);

        await viewModel.LoadAsync();

        Assert.Equal("EGP 3,410.00", loc.FormatMoney(3410m));
        Assert.Equal("EGP 41,062.00", loc.FormatMoney(41062m));
        Assert.StartsWith("EGP ", viewModel.ItemValueLabel);
        Assert.StartsWith("EGP ", viewModel.SalesInvoiceTotalLabel);
        Assert.StartsWith("EGP ", viewModel.PurchaseInvoiceTotalLabel);
    }

    [Fact]
    public async Task Edit_on_a_sales_invoice_asks_the_shell_to_open_it_in_the_till()
    {
        var viewModel = Create(Today);
        await viewModel.LoadAsync();
        Guid? asked = null;
        viewModel.EditSalesInvoiceRequested = id => asked = id;

        viewModel.EditSalesInvoiceCommand.Execute(viewModel.SalesInvoiceRows[0]);

        Assert.Equal(viewModel.SalesInvoiceRows[0].Id, asked);
    }

    [Fact]
    public async Task The_movement_tab_lists_movements_and_can_narrow_to_one_item()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();
        Assert.NotEmpty(viewModel.MovementRows);

        viewModel.MovementFilter = viewModel.MovementRows[0].Sku;
        await viewModel.LoadMovementsAsync();

        Assert.NotEmpty(viewModel.MovementRows);
        Assert.All(viewModel.MovementRows, row => Assert.Equal(viewModel.MovementRows[0].Sku, row.Sku));
        Assert.True(viewModel.HasOpeningBalance);
    }

    [Fact]
    public async Task The_invoice_reports_list_what_is_owed()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();

        Assert.NotEmpty(viewModel.SalesInvoiceRows);
        Assert.NotEmpty(viewModel.PurchaseInvoiceRows);
        Assert.All(viewModel.SalesInvoiceRows, row => Assert.Equal(row.Total - row.Paid, row.Remaining));
        Assert.All(viewModel.PurchaseInvoiceRows, row => Assert.Equal(row.Total - row.Paid, row.Remaining));
        Assert.Equal(viewModel.SalesInvoiceRows.Count.ToString(), viewModel.SalesInvoiceCountLabel);
    }
}
