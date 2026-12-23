using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Purchasing;

namespace Pharmacy.UnitTests;

public sealed class OrdersViewModelTests
{
    private static OrdersViewModel Create()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        return new OrdersViewModel(new DemoPurchasingGateway(), new DemoApiClient(), loc);
    }

    private static async Task<OrdersViewModel> LoadedAsync()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        return viewModel;
    }

    [Fact]
    public async Task Loading_fills_the_orders_suppliers_returns_and_balances()
    {
        var viewModel = await LoadedAsync();

        Assert.NotEmpty(viewModel.Orders);
        Assert.NotEmpty(viewModel.Suppliers);
        Assert.NotEmpty(viewModel.Returns);
        Assert.Equal(viewModel.Suppliers.Count, viewModel.Balances.Count);
        Assert.Contains(viewModel.Orders, order => order.Status == "PARTIALLY_RECEIVED");
        Assert.True(viewModel.SelectedOrder is not null);
        Assert.Contains("EGP", viewModel.BalanceLabel);
    }

    [Fact]
    public async Task The_status_segments_filter_the_list()
    {
        var viewModel = await LoadedAsync();
        var total = viewModel.Orders.Count;

        viewModel.IsStatusApproved = true;
        await Task.Delay(30);

        Assert.True(viewModel.IsStatusApproved);
        Assert.False(viewModel.IsStatusAll);
        Assert.All(viewModel.Orders, order => Assert.Equal("APPROVED", order.Status));
        Assert.True(viewModel.Orders.Count < total);

        viewModel.IsStatusAll = true;
        await Task.Delay(30);

        Assert.Equal(total, viewModel.Orders.Count);
    }

    [Fact]
    public async Task The_supplier_filter_narrows_orders_and_the_balance_total()
    {
        var viewModel = await LoadedAsync();
        var supplier = viewModel.Suppliers[0];

        viewModel.SelectedSupplierFilter = viewModel.SupplierFilterOptions.Single(option => option.Id == supplier.Id);
        await Task.Delay(30);

        Assert.All(viewModel.Orders, order => Assert.Equal(supplier.Id, order.SupplierId));
        Assert.Equal(supplier.Balance, viewModel.SelectedSupplierBalance);
    }

    [Fact]
    public async Task A_draft_order_is_posted_with_its_lines_and_clears()
    {
        var viewModel = await LoadedAsync();
        var before = viewModel.Orders.Count;

        viewModel.ProductSearchText = "panadol";
        await viewModel.SearchProductsAsync();
        Assert.NotEmpty(viewModel.ProductResults);

        viewModel.AddProduct(viewModel.ProductResults[0]);
        viewModel.NewOrderLines[0].Quantity = 12m;
        viewModel.NewOrderLines[0].UnitCost = 31m;
        viewModel.Notes = "Monthly restock";

        Assert.Equal(372m, viewModel.NewOrderTotal);

        var posted = await viewModel.PostOrderAsync();

        Assert.True(posted);
        Assert.Empty(viewModel.NewOrderLines);
        Assert.Equal(before + 1, viewModel.Orders.Count);
        Assert.StartsWith("PO-", viewModel.Orders[0].Number);
        Assert.Equal(372m, viewModel.Orders[0].Total);
        Assert.Equal(1, viewModel.SelectedTab);
        Assert.Contains("Purchase order saved", viewModel.StatusMessage);
    }

    [Fact]
    public async Task An_empty_draft_is_refused_inline()
    {
        var viewModel = await LoadedAsync();

        var posted = await viewModel.PostOrderAsync();

        Assert.False(posted);
        Assert.Equal("The order needs at least one line.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task A_bad_expected_date_is_refused_before_the_server_sees_it()
    {
        var viewModel = await LoadedAsync();
        viewModel.ProductSearchText = "augmentin";
        await viewModel.SearchProductsAsync();
        viewModel.AddProduct(viewModel.ProductResults[0]);
        viewModel.ExpectedDateText = "next tuesday";

        var posted = await viewModel.PostOrderAsync();

        Assert.False(posted);
        Assert.Equal("The expected date is not valid (yyyy-MM-dd).", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Selecting_an_order_loads_its_lines_and_the_open_ones_to_receive()
    {
        var viewModel = await LoadedAsync();

        viewModel.SelectedOrder = viewModel.Orders.Single(order => order.Status == "PARTIALLY_RECEIVED");
        await viewModel.LoadSelectedOrderAsync();

        Assert.NotEmpty(viewModel.SelectedLines);
        Assert.Contains(viewModel.SelectedLines, line => line.ReceivedQuantity > 0);
        Assert.Equal(viewModel.SelectedLines.Count(line => line.Remaining > 0), viewModel.ReceiveLines.Count);
        Assert.Contains("Partly received", viewModel.SelectedOrderTitle);
    }

    [Fact]
    public async Task Receiving_the_outstanding_quantity_closes_the_order()
    {
        var viewModel = await LoadedAsync();
        viewModel.SelectedOrder = viewModel.Orders.Single(order => order.Status == "PARTIALLY_RECEIVED");
        await viewModel.LoadSelectedOrderAsync();
        viewModel.SelectedTab = 1;

        var received = await viewModel.ReceiveAsync();

        Assert.True(received);
        Assert.Contains("Receipt posted", viewModel.StatusMessage);
        var order = viewModel.Orders.Single(row => row.Id == viewModel.SelectedOrder!.Id);
        Assert.Equal("RECEIVED", order.Status);
        Assert.All(order.Lines, line => Assert.Equal(0m, line.Remaining));
    }

    [Fact]
    public async Task Receiving_collects_the_batch_bonus_shelf_and_supplier_invoice()
    {
        var viewModel = await LoadedAsync();
        viewModel.SelectedOrder = viewModel.Orders.Single(order => order.Status == "PARTIALLY_RECEIVED");
        await viewModel.LoadSelectedOrderAsync();

        viewModel.ReceiveLines[0].BatchNumber = "B2612";
        viewModel.ReceiveLines[0].BonusQuantity = 2;
        viewModel.ReceiveLines[0].ShelfLocation = "A-03";
        viewModel.SupplierInvoiceNumber = "INV-8891";
        viewModel.SupplierInvoiceDateText = "2026-12-21";

        var received = await viewModel.ReceiveAsync();

        Assert.True(received);
        Assert.Contains("Receipt posted", viewModel.StatusMessage);
        Assert.Equal(string.Empty, viewModel.SupplierInvoiceNumber);
    }

    [Fact]
    public async Task A_bad_supplier_invoice_date_is_refused_before_the_server_sees_it()
    {
        var viewModel = await LoadedAsync();
        viewModel.SelectedOrder = viewModel.Orders.Single(order => order.Status == "PARTIALLY_RECEIVED");
        await viewModel.LoadSelectedOrderAsync();
        viewModel.SupplierInvoiceNumber = "INV-8891";
        viewModel.SupplierInvoiceDateText = "not a date";

        var received = await viewModel.ReceiveAsync();

        Assert.False(received);
        Assert.Equal("The expected date is not valid (yyyy-MM-dd).", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Receiving_more_than_is_outstanding_is_refused_inline()
    {
        var viewModel = await LoadedAsync();
        viewModel.SelectedOrder = viewModel.Orders.Single(order => order.Status == "PARTIALLY_RECEIVED");
        await viewModel.LoadSelectedOrderAsync();

        viewModel.ReceiveLines[0].Quantity = viewModel.ReceiveLines[0].Remaining + 5;

        var received = await viewModel.ReceiveAsync();

        Assert.False(received);
        Assert.Equal("The quantity is above what the line has outstanding.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task An_expiry_in_the_past_is_refused_inline()
    {
        var viewModel = await LoadedAsync();
        viewModel.SelectedOrder = viewModel.Orders.Single(order => order.Status == "PARTIALLY_RECEIVED");
        await viewModel.LoadSelectedOrderAsync();

        viewModel.ReceiveLines[0].ExpiryDate = Pharmacy.Domain.Rules.CairoTime.Today.AddDays(-1).ToDateTime(TimeOnly.MinValue);

        var received = await viewModel.ReceiveAsync();

        Assert.False(received);
        Assert.Equal("The expiry date cannot be in the past.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task A_line_without_a_batch_is_refused_inline()
    {
        var viewModel = await LoadedAsync();
        viewModel.SelectedOrder = viewModel.Orders.Single(order => order.Status == "PARTIALLY_RECEIVED");
        await viewModel.LoadSelectedOrderAsync();

        viewModel.ReceiveLines[0].BatchNumber = " ";

        var received = await viewModel.ReceiveAsync();

        Assert.False(received);
        Assert.Equal("Every line needs a batch number.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task A_supplier_return_needs_a_reason()
    {
        var viewModel = await LoadedAsync();
        viewModel.ReturnSearchText = "nexium";
        await viewModel.SearchReturnProductsAsync();
        await viewModel.AddReturnProductAsync(viewModel.ReturnProductResults[0]);

        Assert.Single(viewModel.ReturnLines);
        Assert.True(viewModel.ReturnLines[0].OnHand > 0);

        var posted = await viewModel.PostReturnAsync();

        Assert.False(posted);
        Assert.Equal("A return reason is required.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task A_supplier_return_posts_its_batch_lines_and_credit()
    {
        var viewModel = await LoadedAsync();
        var before = viewModel.Returns.Count;

        viewModel.ReturnSearchText = "nexium";
        await viewModel.SearchReturnProductsAsync();
        await viewModel.AddReturnProductAsync(viewModel.ReturnProductResults[0]);
        viewModel.ReturnLines[0].Quantity = 2;
        viewModel.ReturnReason = "Short expiry";
        viewModel.IsExpiryReturn = true;

        var expectedCredit = viewModel.ReturnCredit;
        var posted = await viewModel.PostReturnAsync();

        Assert.True(posted);
        Assert.Equal(before + 1, viewModel.Returns.Count);
        Assert.Equal("EXPIRY", viewModel.Returns[0].ReturnType);
        Assert.Equal(expectedCredit, viewModel.Returns[0].TotalCredit);
        Assert.Empty(viewModel.ReturnLines);
        Assert.Contains("Supplier return posted", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Returning_more_than_the_batch_holds_is_refused_inline()
    {
        var viewModel = await LoadedAsync();
        viewModel.ReturnSearchText = "nexium";
        await viewModel.SearchReturnProductsAsync();
        await viewModel.AddReturnProductAsync(viewModel.ReturnProductResults[0]);
        viewModel.ReturnReason = "Damaged";
        viewModel.ReturnLines[0].Quantity = viewModel.ReturnLines[0].OnHand + 1;

        var posted = await viewModel.PostReturnAsync();

        Assert.False(posted);
        Assert.StartsWith("The quantity is above the batch on hand:", viewModel.StatusMessage);
    }

    [Fact]
    public async Task The_primary_action_follows_the_open_tab()
    {
        var viewModel = await LoadedAsync();

        Assert.Equal("Post order F9", viewModel.PrimaryActionLabel);

        viewModel.SelectedTab = 1;
        Assert.Equal("Receive F9", viewModel.PrimaryActionLabel);

        viewModel.SelectedTab = 2;
        Assert.Equal("Post return F9", viewModel.PrimaryActionLabel);

        viewModel.SelectedTab = 1;
        var received = await viewModel.PrimaryActionAsync();
        Assert.True(received);
        Assert.Contains("Receipt posted", viewModel.StatusMessage);

        viewModel.SelectedTab = 0;
        var posted = await viewModel.PrimaryActionAsync();
        Assert.False(posted);
        Assert.Equal("The order needs at least one line.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task The_date_window_is_applied_and_a_bad_date_is_refused()
    {
        var viewModel = await LoadedAsync();

        viewModel.FromDateText = "2026-12-19";
        await viewModel.ApplyFiltersAsync();

        Assert.All(viewModel.Orders, order => Assert.True(order.OrderDate >= new DateOnly(2026, 12, 19)));

        viewModel.FromDateText = "19/12/2026";
        await viewModel.ApplyFiltersAsync();

        Assert.Equal("The expected date is not valid (yyyy-MM-dd).", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Clearing_the_draft_empties_the_lines_and_the_notes()
    {
        var viewModel = await LoadedAsync();
        viewModel.ProductSearchText = "zyrtec";
        await viewModel.SearchProductsAsync();
        viewModel.AddProduct(viewModel.ProductResults[0]);
        viewModel.Notes = "hold";

        viewModel.ClearCommand.Execute(null);

        Assert.Empty(viewModel.NewOrderLines);
        Assert.Equal(string.Empty, viewModel.Notes);
        Assert.Equal(0m, viewModel.NewOrderTotal);
    }

    [Fact]
    public async Task A_product_added_twice_only_gains_a_quantity()
    {
        var viewModel = await LoadedAsync();
        viewModel.ProductSearchText = "congestal";
        await viewModel.SearchProductsAsync();
        var product = viewModel.ProductResults[0];

        viewModel.AddProduct(product);
        viewModel.ProductSearchText = "congestal";
        await viewModel.SearchProductsAsync();
        viewModel.AddProduct(viewModel.ProductResults[0]);

        Assert.Single(viewModel.NewOrderLines);
        Assert.Equal(2m, viewModel.NewOrderLines[0].Quantity);
    }
}
