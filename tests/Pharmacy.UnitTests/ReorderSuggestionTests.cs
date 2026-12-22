using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Purchasing;

namespace Pharmacy.UnitTests;

public sealed class ReorderSuggestionTests
{
    private static ReorderItemDto Item(decimal minimum, decimal available, decimal perDay30, decimal perDay90,
        int pack, decimal lastCost = 30m, Guid? supplier = null, string name = "Panadol Extra 24 tabs") =>
        new(Guid.NewGuid(), "MED-0003", "بنادول إكسترا 24 قرص", name, minimum, available, 0m, 0m, perDay30, perDay90,
            pack, lastCost, supplier ?? Guid.Parse("99999999-0000-0000-0000-000000000001"), "Ibnsina Pharma");

    [Fact]
    public void Thirty_days_of_sales_at_the_recent_rate_wins_when_it_is_the_larger_need()
    {
        var item = Item(minimum: 30m, available: 6m, perDay30: 1.4m, perDay90: 1.4m, pack: 20);

        Assert.Equal(1.4m, ReorderCalculator.DailyRate(item));
        Assert.Equal(42m, ReorderCalculator.TargetQuantity(item));
        Assert.Equal(40m, ReorderCalculator.SuggestedQuantity(item));
    }

    [Fact]
    public void The_minimum_plus_a_margin_wins_when_the_item_barely_sells()
    {
        var item = Item(minimum: 36m, available: 12m, perDay30: 1m, perDay90: 1m, pack: 20);

        // 36 * 1.25 = 45, which is above thirty days at one a day
        Assert.Equal(45m, ReorderCalculator.TargetQuantity(item));
        Assert.Equal(40m, ReorderCalculator.SuggestedQuantity(item));
    }

    [Fact]
    public void Nothing_sold_in_thirty_days_falls_back_to_the_ninety_day_rate()
    {
        var item = Item(minimum: 30m, available: 4m, perDay30: 0m, perDay90: 0.333m, pack: 10);

        Assert.Equal(0.333m, ReorderCalculator.DailyRate(item));
        Assert.Equal(38m, ReorderCalculator.TargetQuantity(item));
        Assert.Equal(40m, ReorderCalculator.SuggestedQuantity(item));
    }

    [Fact]
    public void The_suggestion_is_rounded_up_to_whole_packs()
    {
        var item = Item(minimum: 24m, available: 8m, perDay30: 0.6m, perDay90: 0.6m, pack: 14);

        var suggested = ReorderCalculator.SuggestedQuantity(item);

        Assert.Equal(28m, suggested);
        Assert.Equal(0m, suggested % 14m);
    }

    [Fact]
    public void An_item_that_needs_nothing_is_suggested_at_zero()
    {
        var item = Item(minimum: 10m, available: 40m, perDay30: 0.1m, perDay90: 0.1m, pack: 10);

        Assert.Equal(0m, ReorderCalculator.SuggestedQuantity(item));
    }

    [Fact]
    public void Days_of_stock_left_and_days_covered_come_from_the_rate()
    {
        var item = Item(minimum: 30m, available: 6m, perDay30: 1.4m, perDay90: 1.4m, pack: 20);
        var line = new ReorderSuggestion(item);

        Assert.Equal(4.3m, line.DaysLeft);
        Assert.Equal(32.9m, ReorderCalculator.DaysCovered(item, 40m));
        Assert.Contains("1.4/day", line.Reason);
        Assert.Contains("covers", line.Reason);
    }

    [Fact]
    public void An_item_with_no_sales_shows_no_days_left()
    {
        var item = Item(minimum: 20m, available: 2m, perDay30: 0m, perDay90: 0m, pack: 5);
        var line = new ReorderSuggestion(item);

        Assert.Null(line.DaysLeft);
        Assert.Equal("—", line.DaysLeftLabel);
        Assert.Equal(25m, line.Quantity);
    }

    [Fact]
    public async Task The_screen_groups_the_suggestions_by_the_supplier_who_last_supplied_them()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var viewModel = new OrdersViewModel(new DemoPurchasingGateway(), new DemoApiClient(), loc);

        await viewModel.LoadReorderAsync();

        Assert.NotEmpty(viewModel.ReorderGroups);
        Assert.All(viewModel.ReorderGroups, group => Assert.NotEmpty(group.Lines));
        Assert.Equal(viewModel.ReorderGroups.Sum(group => group.LineCount), viewModel.ReorderItemCount);
        var ibnsina = viewModel.ReorderGroups.Single(group => group.SupplierName.Contains("Ibnsina"));
        Assert.Equal(3, ibnsina.LineCount);
        Assert.All(ibnsina.Lines, line => Assert.True(line.Quantity > 0));
        Assert.Same(viewModel.ReorderGroups[0], viewModel.SelectedReorderGroup);
    }

    [Fact]
    public async Task Editing_a_suggested_quantity_changes_the_line_and_the_group_value()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var viewModel = new OrdersViewModel(new DemoPurchasingGateway(), new DemoApiClient(), loc);
        await viewModel.LoadReorderAsync();

        var group = viewModel.ReorderGroups.Single(candidate => candidate.SupplierName.Contains("Ibnsina"));
        var line = group.Lines[0];
        var before = group.Value;

        line.Quantity = line.Quantity + 20;
        group.RefreshTotals();

        Assert.Equal(before + 20 * line.LastCost, group.Value);
        var covered = ReorderCalculator.DaysCovered(line.Item, line.Quantity);
        Assert.True(covered > 30m);
        Assert.Equal(Math.Round((line.Available + line.Quantity) / line.DailyRate, 1, MidpointRounding.AwayFromZero), covered);
    }

    [Fact]
    public async Task A_supplier_group_becomes_a_purchase_order_with_the_edited_quantities()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var viewModel = new OrdersViewModel(new DemoPurchasingGateway(), new DemoApiClient(), loc);
        await viewModel.LoadReorderAsync();
        var before = viewModel.Orders.Count;

        var group = viewModel.ReorderGroups.Single(candidate => candidate.SupplierName.Contains("Ibnsina"));
        viewModel.SelectedReorderGroup = group;
        group.Lines[0].Quantity = 60;

        var created = await viewModel.CreateReorderOrderAsync();

        Assert.True(created);
        Assert.Equal(before + 1, viewModel.Orders.Count);
        Assert.Equal(1, viewModel.SelectedTab);
        Assert.Contains("Purchase order saved", viewModel.StatusMessage);
        var order = viewModel.Orders[0];
        Assert.Contains(order.Lines, line => line.Quantity == 60);
        Assert.Equal(group.LineCount, order.Lines.Count);
    }

    [Fact]
    public async Task The_reorder_section_is_the_primary_action_when_it_is_open()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var viewModel = new OrdersViewModel(new DemoPurchasingGateway(), new DemoApiClient(), loc);
        await viewModel.LoadReorderAsync();

        viewModel.SelectedTab = 4;

        Assert.True(viewModel.IsTabReorder);
        Assert.Equal("Create order F9", viewModel.PrimaryActionLabel);
    }

    [Fact]
    public async Task Refreshing_while_the_reorder_tab_is_open_reads_the_suggestions_again()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var viewModel = new OrdersViewModel(new DemoPurchasingGateway(), new DemoApiClient(), loc);
        await viewModel.LoadAsync();
        viewModel.SelectedTab = 4;
        await viewModel.LoadReorderAsync();

        viewModel.ReorderGroups.Clear();
        await viewModel.LoadAsync();

        Assert.NotEmpty(viewModel.ReorderGroups);
        Assert.NotNull(viewModel.SelectedReorderGroup);
    }
}
