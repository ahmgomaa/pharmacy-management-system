using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Suppliers;

namespace Pharmacy.UnitTests;

/// <summary>
/// Supplier balances and payments: what was bought, what was paid, what is still owed, and the rules
/// a payment has to meet before it is recorded.
/// </summary>
public sealed class SupplierPaymentsViewModelTests
{
    private static Loc Loc(bool arabic = false)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        return loc;
    }

    private static SupplierPaymentsViewModel Create() => new(new DemoApiClient(), Loc());

    [Fact]
    public async Task The_balances_show_what_was_bought_paid_and_still_owed()
    {
        var viewModel = Create();

        await viewModel.LoadAsync();

        Assert.Equal(3, viewModel.Suppliers.Count);
        Assert.Equal("Ibn Sina Pharma", viewModel.Suppliers[0].Name);
        Assert.Equal("27250.75", viewModel.Suppliers[0].OwedLabel.Replace("EGP ", string.Empty));
        Assert.Equal("21000.00", viewModel.Suppliers[0].PaidLabel.Replace("EGP ", string.Empty));
        Assert.Equal("74250.75", viewModel.PurchasedLabel.Replace("EGP ", string.Empty));
        Assert.Equal("29350.75", viewModel.TotalOwedLabel.Replace("EGP ", string.Empty));
    }

    [Fact]
    public async Task Selecting_a_supplier_lists_the_payments_made_to_them()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.Selected = viewModel.Suppliers.First(row => row.Name == "Al Dawaa Medical Supply");
        await viewModel.LoadPaymentsAsync();

        Assert.Single(viewModel.Payments);
        Assert.Equal("InstaPay", viewModel.Payments[0].Method);
        Assert.Equal("TRX-90210", viewModel.Payments[0].Reference);
        Assert.Equal("Mona Adel", viewModel.Payments[0].CreatedByName);
    }

    [Fact]
    public async Task A_payment_needs_a_supplier_and_a_positive_amount()
    {
        var viewModel = Create();

        Assert.False(await viewModel.PayAsync());
        Assert.Equal("Choose a supplier first.", viewModel.StatusMessage);

        await viewModel.LoadAsync();
        viewModel.Amount = 0m;

        Assert.False(await viewModel.PayAsync());
        Assert.Equal("The amount must be greater than zero.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task A_card_is_not_a_method_a_supplier_is_paid_with()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        viewModel.Amount = 500m;
        viewModel.Method = "VISA";

        Assert.False(await viewModel.PayAsync());
        Assert.Equal("A payment is cash, InstaPay or wallet.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task A_cash_payment_is_recorded_against_the_supplier_and_lowers_the_balance()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        var owedBefore = viewModel.Selected!.Owed;

        viewModel.Amount = 1000m;
        viewModel.Method = "CASH";
        viewModel.Reference = "CHQ-9001";

        Assert.True(await viewModel.PayAsync());

        Assert.Equal(1000m, viewModel.Payments[0].Amount);
        Assert.Equal("CHQ-9001", viewModel.Payments[0].Reference);
        Assert.Equal("Cash", viewModel.Payments[0].Method);
        Assert.Equal("Main Till Drawer", viewModel.Payments[0].Source);
        Assert.Equal(owedBefore - 1000m, viewModel.Selected!.Owed);
        Assert.Equal(0m, viewModel.Amount);
    }

    [Fact]
    public async Task An_instapay_payment_names_its_account_as_the_source()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.Amount = 250m;
        viewModel.Method = "INSTAPAY";
        viewModel.Reference = "TRX-55221";

        Assert.True(await viewModel.PayAsync());
        Assert.Equal("InstaPay", viewModel.Payments[0].Method);
        Assert.Equal("InstaPay", viewModel.Payments[0].Source);
        Assert.Null(viewModel.Payments[0].Reference is null ? "missing" : null);
    }

    [Fact]
    public async Task The_search_filters_the_supplier_list()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.SearchText = "Nahdet";
        await viewModel.LoadAsync();

        Assert.Single(viewModel.Suppliers);
        Assert.Equal("SUP-002", viewModel.Suppliers[0].SupplierCode);
    }
}
