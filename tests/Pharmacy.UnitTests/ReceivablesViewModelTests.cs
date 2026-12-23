using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Receivables;

namespace Pharmacy.UnitTests;

public sealed class ReceivablesViewModelTests
{
    private static ReceivablesViewModel Create(bool arabic = false, FakeCustomers? store = null)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        var client = new DemoApiClient();
        var gateway = new Pharmacy.Desktop.Core.Data.CustomerGateway(client, () => store ?? new FakeCustomers(),
            new Pharmacy.Desktop.Core.Data.SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() });
        return new ReceivablesViewModel(client, loc, null, gateway);
    }

    [Fact]
    public async Task The_list_loads_the_customers_who_owe_money_and_totals_it()
    {
        var viewModel = Create();

        await viewModel.LoadAsync();

        Assert.Equal(2, viewModel.Customers.Count);
        Assert.Equal("2", viewModel.CountLabel);
        Assert.Equal("EGP 1820.00", viewModel.TotalOwedLabel);
        Assert.False(viewModel.IsEmpty);
    }

    [Fact]
    public async Task A_row_shows_its_buckets_and_its_age()
    {
        var viewModel = Create();

        await viewModel.LoadAsync();

        var first = viewModel.Customers[0];
        Assert.Equal("EGP 320.00", first.BalanceLabel);
        Assert.Equal(string.Empty, first.CurrentLabel);
        Assert.Equal("EGP 320.00", first.Days61To90Label);
        Assert.Equal("42", first.DaysLabel);
    }

    [Fact]
    public async Task Searching_narrows_the_list_by_name()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.SearchText = "Mostafa";

        var row = Assert.Single(viewModel.Customers);
        Assert.Equal("Mostafa Kamel", row.Name);
    }

    [Fact]
    public async Task Take_payment_is_only_available_once_a_customer_is_selected()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        Assert.False(viewModel.PayCommand.CanExecute(null));

        viewModel.Selected = viewModel.Customers[0];
        Assert.True(viewModel.PayCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_payment_dialog_starts_at_the_full_balance_and_refuses_a_larger_amount()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        CustomerPaymentViewModel? editor = null;
        viewModel.PaymentRequested += requested => editor = requested;

        viewModel.Selected = viewModel.Customers[0];
        viewModel.OpenPayment();

        Assert.NotNull(editor);
        Assert.Equal(320m, editor!.Amount);
        Assert.Equal("Ahmed Gamal", editor.CustomerName);

        editor.Amount = 500m;
        Assert.False(await editor.SaveAsync());
        Assert.Equal("The amount is larger than the balance.", editor.StatusMessage);
    }

    [Fact]
    public async Task A_payment_of_zero_is_refused()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        CustomerPaymentViewModel? editor = null;
        viewModel.PaymentRequested += requested => editor = requested;

        viewModel.Selected = viewModel.Customers[0];
        viewModel.OpenPayment();
        editor!.Amount = 0m;

        Assert.False(await editor.SaveAsync());
        Assert.Equal("The amount must be greater than zero.", editor.StatusMessage);
    }

    [Fact]
    public async Task Taking_a_payment_reports_it_and_keeps_the_method()
    {
        var store = new FakeCustomers();
        var viewModel = Create(store: store);
        await viewModel.LoadAsync();

        // The terminal holds the account the screen is showing, owing what the screen says it owes.
        var shown = viewModel.Customers[0];
        store.Seed(shown.Code, shown.Name, owes: shown.Balance, id: shown.CustomerId);

        CustomerPaymentViewModel? editor = null;
        viewModel.PaymentRequested += requested => editor = requested;

        viewModel.Selected = viewModel.Customers[0];
        viewModel.OpenPayment();
        editor!.Amount = 100m;
        editor.IsInstaPay = true;

        Assert.Equal("INSTAPAY", editor.Method);
        Assert.True(await editor.SaveAsync());
        Assert.Null(editor.StatusMessage);
    }

    [Fact]
    public void The_tender_choice_posts_one_of_the_three_accepted_methods()
    {
        var row = new ReceivableRowDto(Guid.NewGuid(), "CUS-1", "Someone", null, 50m, 0m, 0m, false,
            DateTimeOffset.Now, 3, 50m, 0m, 0m, 0m);
        var loc = new Loc();
        loc.SetLanguage(false);
        var editor = new CustomerPaymentViewModel(new DemoApiClient(), loc, new ReceivableRow(row, loc));

        Assert.Equal("CASH", editor.Method);
        editor.IsWallet = true;
        Assert.Equal("WALLET", editor.Method);
        editor.IsInstaPay = true;
        Assert.Equal("INSTAPAY", editor.Method);
        Assert.False(editor.IsWallet);
    }

    [Fact]
    public void A_negative_amount_is_clamped_to_zero()
    {
        var viewModel = Create();
        var row = new ReceivableRowDto(Guid.NewGuid(), "CUS-1", "Someone", null, 50m, 0m, 0m, false,
            DateTimeOffset.Now, 3, 50m, 0m, 0m, 0m);
        var editor = new CustomerPaymentViewModel(new DemoApiClient(), new Loc(), new ReceivableRow(row, new Loc()))
        {
            Amount = -10m
        };

        Assert.Equal(0m, editor.Amount);
    }
}
