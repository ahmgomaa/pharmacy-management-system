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
    public async Task Todays_figures_come_from_the_calendar_month()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();

        var todayRow = viewModel.Calendar.RowFor(Today);
        Assert.NotNull(todayRow);
        Assert.Equal(todayRow!.Receipts.ToString(CultureInfo.InvariantCulture), viewModel.TodayReceiptsLabel);
        Assert.Equal("EGP " + todayRow.Total.ToString("#,##0.00", CultureInfo.InvariantCulture), viewModel.TodayTotalLabel);
    }

    [Fact]
    public async Task The_calendar_is_a_month_of_whole_weeks_and_marks_today()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();

        Assert.Equal(0, viewModel.Calendar.Cells.Count % 7);
        Assert.Contains(viewModel.Calendar.Cells, cell => cell.IsToday && cell.HasSales);
        Assert.All(viewModel.Calendar.Cells.Where(cell => !cell.HasSales),
            cell => Assert.Equal(string.Empty, cell.FiguresLabel));
        Assert.Equal(Today.ToString("yyyy-MM", CultureInfo.InvariantCulture), viewModel.Calendar.MonthLabel);
    }

    [Fact]
    public async Task Picking_a_day_loads_that_days_receipts()
    {
        var viewModel = Create(Today);
        await viewModel.LoadAsync();
        var cell = viewModel.Calendar.Cells.First(candidate => candidate.IsToday);

        await viewModel.Calendar.SelectDayAsync(cell);

        Assert.True(viewModel.Calendar.HasSelectedDay);
        Assert.True(cell.IsSelected);
        Assert.NotEmpty(viewModel.Calendar.DayReceipts);
        Assert.Contains(Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), viewModel.Calendar.SelectedDayLabel);
    }

    [Fact]
    public async Task The_cash_panel_reads_the_shift_the_server_reports()
    {
        var viewModel = Create(Today);

        await viewModel.LoadAsync();

        Assert.True(viewModel.HasShift);
        Assert.Equal("OPEN", viewModel.ShiftStatusLabel);
        Assert.Equal("EGP 200.00", viewModel.OpeningFloatLabel);
        Assert.Equal("EGP 65.00", viewModel.MovementsLabel);
        Assert.Equal("EGP 265.00", viewModel.ExpectedCashLabel);
        Assert.Equal("\u2014", viewModel.VarianceLabel);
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
