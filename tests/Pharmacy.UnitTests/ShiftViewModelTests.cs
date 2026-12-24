using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Shifts;

namespace Pharmacy.UnitTests;

public sealed class ShiftViewModelTests
{
    private static ShiftViewModel Create(bool arabic = false)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        var api = new DemoApiClient();
        return new ShiftViewModel(api, loc, new Pharmacy.Desktop.Core.Data.ShiftGateway(
            () => new DemoShiftRepository(api),
            new Pharmacy.Desktop.Core.Data.SessionContext { BranchId = Guid.NewGuid(), UserId = Guid.NewGuid() }));
    }

    [Fact]
    public async Task Loading_shows_the_open_shift_and_its_cash_movements()
    {
        var viewModel = Create();

        await viewModel.LoadAsync();

        Assert.True(viewModel.HasShift);
        Assert.True(viewModel.IsOpen);
        Assert.Equal(3, viewModel.Movements.Count);
        Assert.Equal(15m, viewModel.MovementsTotal);
    }

    [Fact]
    public async Task Opening_with_a_negative_float_is_refused()
    {
        var viewModel = Create();
        viewModel.OpeningAmount = -5m;

        Assert.False(await viewModel.OpenAsync());
        Assert.Equal("The amount cannot be negative.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Opening_records_the_counted_float()
    {
        var viewModel = Create();
        viewModel.OpeningAmount = 350m;

        Assert.True(await viewModel.OpenAsync());
        Assert.Equal(350m, viewModel.Shift!.OpeningAmount);
        Assert.Contains("350", viewModel.OpeningLabel);
    }

    [Fact]
    public async Task A_cash_movement_needs_a_positive_amount()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        viewModel.MovementAmount = 0;

        Assert.False(await viewModel.AddMovementAsync());
        Assert.Equal("The amount must be greater than zero.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task A_pay_in_movement_is_added_to_the_top_of_the_list()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        var before = viewModel.Movements.Count;

        viewModel.MovementAmount = 120m;
        viewModel.MovementKind = "in";
        viewModel.MovementReason = "عهدة";

        Assert.True(await viewModel.AddMovementAsync());
        Assert.Equal(before + 1, viewModel.Movements.Count);
        Assert.Equal(120m, viewModel.Movements[0].Amount);
        Assert.Equal(0m, viewModel.MovementAmount);
    }

    [Fact]
    public async Task An_expense_is_stored_as_a_negative_amount()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.MovementAmount = 40m;
        viewModel.MovementKind = "expense";
        viewModel.MovementReason = "Cleaning supplies";
        await viewModel.AddMovementAsync();

        Assert.Equal(-40m, viewModel.Movements[0].Amount);
        Assert.Equal("EXPENSE", viewModel.Movements[0].MovementType);
    }

    [Fact]
    public async Task Closing_shows_the_expected_cash_the_count_and_the_variance()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        viewModel.ClosingAmount = 250m;

        Assert.True(await viewModel.CloseAsync());
        Assert.False(viewModel.IsOpen);
        Assert.True(viewModel.HasClosedAmounts);
        Assert.Equal(2055.50m, viewModel.Shift!.ExpectedClosingAmount);
        Assert.Equal(-1805.50m, viewModel.Shift!.Variance);
        Assert.Contains("1805.50", viewModel.VarianceLabel);
    }
}
