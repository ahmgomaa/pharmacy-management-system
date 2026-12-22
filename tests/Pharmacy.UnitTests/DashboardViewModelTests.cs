using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Dashboard;

namespace Pharmacy.UnitTests;

public sealed class DashboardViewModelTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);

    private static DashboardViewModel Create(DateOnly today)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        return new DashboardViewModel(new DemoApiClient(), loc, () => today);
    }

    [Fact]
    public async Task Expiring_batches_come_soonest_first_inside_the_window()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();

        Assert.NotEmpty(viewModel.Expiring);
        var dates = viewModel.Expiring.Select(row => row.ExpiryDate).ToList();
        Assert.Equal(dates.OrderBy(date => date).ToList(), dates);
        Assert.All(viewModel.Expiring, row => Assert.InRange(row.DaysLeft, 0, DashboardViewModel.ExpiryWindowDays));
        Assert.Equal(viewModel.Expiring.Count, viewModel.ExpiringCount);
    }

    [Fact]
    public async Task Low_stock_lists_only_items_at_or_under_their_minimum()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();

        Assert.NotEmpty(viewModel.LowStock);
        Assert.All(viewModel.LowStock, row => Assert.True(row.OnHand <= row.MinimumStock));
        var shortfalls = viewModel.LowStock.Select(row => row.Shortfall).ToList();
        Assert.Equal(shortfalls.OrderByDescending(value => value).ToList(), shortfalls);
        Assert.Equal(viewModel.LowStock.Count, viewModel.LowStockCount);
    }

    [Fact]
    public async Task Todays_figures_come_from_the_row_for_today()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();

        var todayRow = viewModel.SalesDays.Single(row => row.Day == Today);
        Assert.Equal(todayRow.Receipts.ToString(CultureInfo.InvariantCulture), viewModel.TodayReceiptsLabel);
        Assert.Equal("EGP " + todayRow.Total.ToString("0.00", CultureInfo.InvariantCulture), viewModel.TodayTotalLabel);
        Assert.Equal(7, viewModel.SalesDays.Count);
    }

    [Fact]
    public async Task Failed_messages_are_the_rejected_and_dead_lettered_ones_newest_first()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();

        Assert.NotEmpty(viewModel.FailedMessages);
        Assert.All(viewModel.FailedMessages, message => Assert.Contains(message.Status, new[] { "REJECTED", "DEAD_LETTER" }));
        var created = viewModel.FailedMessages.Select(message => message.CreatedAt).ToList();
        Assert.Equal(created.OrderByDescending(value => value).ToList(), created);
        Assert.Equal(viewModel.FailedMessages.Count, viewModel.FailedCount);
    }

    [Fact]
    public async Task A_second_load_replaces_the_rows_instead_of_appending_them()
    {
        var viewModel = Create(Today);
        await viewModel.LoadAsync();
        var first = viewModel.ExpiringCount;

        await viewModel.LoadAsync();

        Assert.Equal(first, viewModel.ExpiringCount);
    }
}
