using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Delivery;

namespace Pharmacy.UnitTests;

public sealed class DeliveryOrdersViewModelTests
{
    private static DeliveryOrdersViewModel Create(bool arabic = false)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        return new DeliveryOrdersViewModel(new DemoApiClient(), loc);
    }

    [Fact]
    public async Task The_list_loads_the_orders_with_the_three_counts()
    {
        var viewModel = Create();

        await viewModel.LoadAsync();

        Assert.Equal(3, viewModel.Orders.Count);
        Assert.Equal("1", viewModel.PendingLabel);
        Assert.Equal("1", viewModel.OutLabel);
        Assert.Equal("1", viewModel.DeliveredLabel);
        Assert.False(viewModel.IsEmpty);
    }

    [Fact]
    public async Task A_row_shows_its_fee_cod_and_status()
    {
        var viewModel = Create();

        await viewModel.LoadAsync();

        var pending = viewModel.Orders[0];
        Assert.Equal("INV-2026-000101", pending.InvoiceNumber);
        Assert.Equal("EGP 25.00", pending.FeeLabel);
        Assert.Equal("EGP 345.00", pending.CodLabel);
        Assert.Equal("Pending", pending.StatusLabel);
        Assert.Equal("-", pending.CourierLabel);
    }

    [Fact]
    public async Task The_status_switch_narrows_the_list()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.IsOut = true;

        var row = Assert.Single(viewModel.Orders);
        Assert.Equal("INV-2026-000102", row.InvoiceNumber);
        Assert.Equal("Hassan Ali", row.CourierLabel);
    }

    [Fact]
    public async Task Searching_narrows_the_list_by_invoice_or_address()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.SearchText = "Maadi";
        Assert.Single(viewModel.Orders);

        viewModel.SearchText = "000103";
        Assert.Single(viewModel.Orders);
    }

    [Fact]
    public async Task Dispatch_is_offered_on_a_pending_order_and_deliver_on_an_outgoing_one()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.Selected = viewModel.Orders[0];
        Assert.True(viewModel.DispatchCommand.CanExecute(null));
        Assert.False(viewModel.DeliverCommand.CanExecute(null));

        viewModel.Selected = viewModel.Orders[1];
        Assert.False(viewModel.DispatchCommand.CanExecute(null));
        Assert.True(viewModel.DeliverCommand.CanExecute(null));

        viewModel.Selected = viewModel.Orders[2];
        Assert.False(viewModel.DispatchCommand.CanExecute(null));
        Assert.False(viewModel.DeliverCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_dispatch_dialog_lists_the_active_couriers_and_refuses_to_save_without_one()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        DeliveryDispatchViewModel? editor = null;
        viewModel.DispatchRequested += requested => editor = requested;

        viewModel.Selected = viewModel.Orders[0];
        viewModel.OpenDispatch();
        Assert.NotNull(editor);

        await editor!.LoadCouriersAsync();
        Assert.Equal(2, editor.Couriers.Count);

        editor.SelectedCourier = null;
        Assert.False(await editor.SaveAsync());
        Assert.True(editor.HasStatus);
    }

    [Fact]
    public async Task Dispatching_moves_the_order_out_for_delivery_and_moves_the_counts()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        DeliveryDispatchViewModel? editor = null;
        viewModel.DispatchRequested += requested => editor = requested;

        viewModel.Selected = viewModel.Orders[0];
        viewModel.OpenDispatch();
        await editor!.LoadCouriersAsync();
        editor.SelectedCourier = editor.Couriers[0];

        Assert.True(await editor.SaveAsync());

        await viewModel.LoadAsync();
        var dispatched = Assert.Single(viewModel.AllRows.Where(x => x.InvoiceNumber == "INV-2026-000101"));
        Assert.Equal("OUT_FOR_DELIVERY", dispatched.Row.Status);
        Assert.Equal("Hassan Ali", dispatched.CourierLabel);
        Assert.Equal("0", viewModel.PendingLabel);
        Assert.Equal("2", viewModel.OutLabel);
    }

    [Fact]
    public async Task Delivering_records_the_order_and_updates_the_counts()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.Selected = viewModel.Orders[1];
        await viewModel.DeliverAsync();

        var delivered = Assert.Single(viewModel.AllRows.Where(x => x.InvoiceNumber == "INV-2026-000102"));
        Assert.Equal("DELIVERED", delivered.Row.Status);
        Assert.Equal("2", viewModel.DeliveredLabel);
        Assert.Equal("0", viewModel.OutLabel);
        Assert.False(viewModel.HasStatus);
    }
}
