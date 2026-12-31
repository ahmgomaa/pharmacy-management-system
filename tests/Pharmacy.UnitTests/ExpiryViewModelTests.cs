using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Expiry;
using Pharmacy.Desktop.Core.Modules.StockCount;

namespace Pharmacy.UnitTests;

public sealed class ExpiryViewModelTests
{
    private static ExpiryViewModel With(DemoApiClient api, Loc loc, IReadOnlyList<string> permissions)
    {
        var gateway = new Pharmacy.Desktop.Core.Data.ExpiryGateway(() => new DemoExpiryRepository(api),
            new Pharmacy.Desktop.Core.Data.SessionContext { BranchId = Guid.NewGuid(), UserId = Guid.NewGuid() },
            () => new DemoSupplierReturnRepository(api));
        return new ExpiryViewModel(api, loc, null, permissions, gateway);
    }

    private static ExpiryViewModel Create(Action<string>? navigate = null)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var api = new DemoApiClient();
        var gateway = new Pharmacy.Desktop.Core.Data.ExpiryGateway(() => new DemoExpiryRepository(api),
            new Pharmacy.Desktop.Core.Data.SessionContext { BranchId = Guid.NewGuid(), UserId = Guid.NewGuid() },
            () => new DemoSupplierReturnRepository(api));
        return new ExpiryViewModel(api, loc, navigate, ["inventory.adjust", "purchases.create"], gateway);
    }

    private static async Task<ExpiryViewModel> LoadedAsync(Action<string>? navigate = null)
    {
        var viewModel = Create(navigate);
        await viewModel.LoadAsync();
        return viewModel;
    }

    /// <summary>
    /// The cost of what is about to expire is inventory.view_cost's and the list is not: the till keeps the list
    /// it plans the shelf from and loses the figure beside each batch, and the manager who holds the permission
    /// keeps both. Both sentences that carry the total follow the same flag.
    /// </summary>
    [Fact]
    public void The_cost_is_the_permission_s_and_the_list_is_not()
    {
        var api = new DemoApiClient();
        var loc = new Loc();
        loc.SetLanguage(false);

        var till = With(api, loc, ["inventory.view", "inventory.adjust"]);
        Assert.False(till.ShowsValueAtRisk);
        Assert.DoesNotContain("at risk", till.WindowSummary);
        Assert.DoesNotContain("at risk", till.SummaryText(3, 100m));

        var manager = With(api, loc, ["inventory.view", "inventory.view_cost"]);
        Assert.True(manager.ShowsValueAtRisk);
        Assert.Contains("at risk", manager.WindowSummary);
        Assert.Contains("at risk", manager.SummaryText(3, 100m));
    }

    [Fact]
    public async Task Batches_land_in_the_horizon_their_days_left_belongs_to()
    {
        var viewModel = await LoadedAsync();

        Assert.Equal(3, viewModel.Horizons.Count);
        Assert.All(viewModel.Horizons[0].Rows, row => Assert.InRange(row.DaysLeft, int.MinValue, 30));
        Assert.All(viewModel.Horizons[1].Rows, row => Assert.InRange(row.DaysLeft, 31, 60));
        Assert.All(viewModel.Horizons[2].Rows, row => Assert.InRange(row.DaysLeft, 61, 90));
        Assert.Equal(2, viewModel.Horizons[0].Rows.Count);
        Assert.Equal(2, viewModel.Horizons[1].Rows.Count);
        Assert.Equal(2, viewModel.Horizons[2].Rows.Count);
        Assert.Equal(6, viewModel.BatchCount);
    }

    [Fact]
    public async Task Each_horizon_carries_the_cost_of_what_is_inside_it_and_nothing_counts_twice()
    {
        var viewModel = await LoadedAsync();

        Assert.Equal(1552.5m, viewModel.Horizons[0].TotalValue);
        Assert.Equal(3072m, viewModel.Horizons[1].TotalValue);
        Assert.Equal(2036.4m, viewModel.Horizons[2].TotalValue);
        Assert.Equal(6660.9m, viewModel.TotalValue);
        Assert.Equal("EGP 6660.90", viewModel.TotalValueLabel);
    }

    [Fact]
    public async Task Rows_inside_a_horizon_are_sorted_by_days_left_so_the_worst_comes_first()
    {
        var viewModel = await LoadedAsync();
        var days = viewModel.Horizons[2].Rows.Select(row => row.DaysLeft).ToList();

        Assert.Equal(days.OrderBy(value => value), days);
    }

    [Fact]
    public async Task Quarantining_a_row_takes_the_batch_off_the_shelf_and_the_row_says_so_after_the_reload()
    {
        var viewModel = await LoadedAsync();
        var horizon = viewModel.Horizons[0];
        horizon.SelectedRow = horizon.Rows[0];
        var batchNumber = horizon.SelectedRow!.BatchNumber;

        Assert.False(horizon.SelectedRow.IsQuarantined);
        await viewModel.QuarantineAsync(horizon);

        var reloaded = viewModel.Horizons.SelectMany(item => item.Rows).Single(row => row.BatchNumber == batchNumber);
        Assert.True(reloaded.IsQuarantined);
        Assert.Contains(batchNumber, viewModel.StatusMessage);
    }

    [Fact]
    public async Task Releasing_a_quarantined_batch_puts_it_back_on_the_shelf()
    {
        var viewModel = await LoadedAsync();
        var horizon = viewModel.Horizons[0];
        horizon.SelectedRow = horizon.Rows[0];
        var batchNumber = horizon.SelectedRow!.BatchNumber;

        await viewModel.QuarantineAsync(horizon);
        horizon = viewModel.Horizons[0];
        horizon.SelectedRow = horizon.Rows.Single(row => row.BatchNumber == batchNumber);

        await viewModel.ReleaseAsync(horizon);

        var reloaded = viewModel.Horizons.SelectMany(item => item.Rows).Single(row => row.BatchNumber == batchNumber);
        Assert.False(reloaded.IsQuarantined);
    }

    [Fact]
    public async Task A_supplier_return_is_written_as_a_draft_and_the_message_says_no_stock_has_left()
    {
        var viewModel = await LoadedAsync();
        var horizon = viewModel.Horizons[1];
        horizon.SelectedRow = horizon.Rows[0];
        var batchNumber = horizon.SelectedRow!.BatchNumber;

        await viewModel.DraftReturnAsync(horizon);

        Assert.NotNull(viewModel.StatusMessage);
        Assert.Contains("PRET-", viewModel.StatusMessage);
        Assert.Contains(batchNumber, viewModel.StatusMessage);
        Assert.Contains("nothing has left stock yet", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Counting_a_batch_hands_that_one_batch_to_the_count_screen()
    {
        string? opened = null;
        var viewModel = await LoadedAsync(screenId => opened = screenId);
        var horizon = viewModel.Horizons[0];
        horizon.SelectedRow = horizon.Rows[0];
        var batchNumber = horizon.SelectedRow!.BatchNumber;
        var onHand = horizon.SelectedRow.OnHand;

        await viewModel.CountBatchAsync(horizon);

        Assert.Equal("inventory.count", opened);
        var pending = StockCountHandoff.Take();
        Assert.NotNull(pending);
        Assert.Equal(batchNumber, pending!.Batch.BatchNumber);
        Assert.Equal(onHand, pending.Batch.OnHand);
        Assert.Equal(horizon.Rows[0].Sku, pending.Product.Sku);
    }

    [Fact]
    public async Task The_actions_stay_off_until_a_row_is_picked()
    {
        var viewModel = await LoadedAsync();
        var horizon = viewModel.Horizons[0];

        Assert.False(horizon.QuarantineCommand.CanExecute(null));
        Assert.False(horizon.ReturnCommand.CanExecute(null));

        horizon.SelectedRow = horizon.Rows[0];

        Assert.True(horizon.QuarantineCommand.CanExecute(null));
        Assert.False(horizon.ReleaseCommand.CanExecute(null));
        Assert.True(horizon.ReturnCommand.CanExecute(null));
        Assert.True(horizon.CountCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_user_without_the_purchasing_permission_does_not_get_the_supplier_return_action()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var viewModel = With(new DemoApiClient(), loc, ["inventory.adjust"]);
        await viewModel.LoadAsync();
        var horizon = viewModel.Horizons[0];
        horizon.SelectedRow = horizon.Rows[0];

        Assert.True(viewModel.CanAdjust);
        Assert.False(viewModel.CanReturn);
        Assert.True(horizon.QuarantineCommand.CanExecute(null));
        Assert.False(horizon.ReturnCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_user_without_the_stock_permission_does_not_get_quarantine_or_release()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var viewModel = With(new DemoApiClient(), loc, ["purchases.create"]);
        await viewModel.LoadAsync();
        var horizon = viewModel.Horizons[0];
        horizon.SelectedRow = horizon.Rows[0];

        Assert.False(viewModel.CanAdjust);
        Assert.True(viewModel.CanReturn);
        Assert.False(horizon.QuarantineCommand.CanExecute(null));
        Assert.False(horizon.ReleaseCommand.CanExecute(null));
        Assert.True(horizon.ReturnCommand.CanExecute(null));
    }


    [Fact]
    public async Task The_horizon_reports_the_same_permission_flags_the_buttons_hang_their_visibility_on()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var allowed = With(new DemoApiClient(), loc, ["inventory.adjust", "purchases.create"]);
        var refused = With(new DemoApiClient(), loc, []);
        await allowed.LoadAsync();
        await refused.LoadAsync();

        Assert.True(allowed.Horizons[0].CanAdjust);
        Assert.True(allowed.Horizons[0].CanReturn);
        Assert.False(refused.Horizons[0].CanAdjust);
        Assert.False(refused.Horizons[0].CanReturn);
        Assert.All(refused.Horizons, horizon => Assert.False(horizon.CanReturn));
    }
}
