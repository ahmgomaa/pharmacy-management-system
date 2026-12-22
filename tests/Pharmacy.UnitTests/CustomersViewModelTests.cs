using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Customers;

namespace Pharmacy.UnitTests;

public sealed class CustomersViewModelTests
{
    private static CustomersViewModel Create(bool arabic = false)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        return new CustomersViewModel(new DemoApiClient(), loc);
    }

    private static CustomerEditViewModel CreateEditor(CustomerDto? customer = null)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        return new CustomerEditViewModel(new DemoApiClient(), loc, customer);
    }

    [Fact]
    public async Task The_list_loads_customers_and_counts_them()
    {
        var viewModel = Create();

        await viewModel.LoadAsync();

        Assert.Equal(3, viewModel.Customers.Count);
        Assert.Contains("3", viewModel.CountLabel);
    }

    [Fact]
    public async Task Searching_narrows_the_list_by_name()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.SearchText = "Mona";
        await viewModel.LoadAsync();

        var customer = Assert.Single(viewModel.Customers);
        Assert.Equal("Mona Salah", customer.FullName);
    }

    [Fact]
    public async Task Edit_is_only_available_once_a_customer_is_selected()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        Assert.False(viewModel.EditCommand.CanExecute(null));

        viewModel.Selected = viewModel.Customers[0];
        Assert.True(viewModel.EditCommand.CanExecute(null));
    }

    [Fact]
    public async Task Opening_the_editor_for_a_customer_fills_the_form()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();
        CustomerEditViewModel? editor = null;
        viewModel.EditRequested += requested => editor = requested;

        viewModel.Selected = viewModel.Customers[0];
        viewModel.EditSelected();

        Assert.NotNull(editor);
        Assert.Equal(viewModel.Customers[0].FullName, editor!.Name);
        Assert.Equal(viewModel.Customers[0].CustomerCode, editor.Code);
    }

    [Fact]
    public async Task A_new_customer_needs_a_name()
    {
        var editor = CreateEditor();

        Assert.False(await editor.SaveAsync());
        Assert.Equal("A customer name is required.", editor.StatusMessage);
        Assert.Equal("general", editor.SelectedTab);
    }

    [Fact]
    public async Task Saving_a_new_customer_returns_the_generated_code()
    {
        var editor = CreateEditor();
        editor.Name = "New Person";
        editor.Phone = "01000000001";

        Assert.True(await editor.SaveAsync());
        Assert.False(string.IsNullOrWhiteSpace(editor.Code));
        Assert.Equal("The customer was saved.", editor.StatusMessage);
    }

    [Fact]
    public async Task Saving_an_existing_customer_keeps_its_code_and_raises_the_row_version()
    {
        var client = new DemoApiClient();
        var loc = new Loc();
        loc.SetLanguage(false);
        var existing = (await client.GetCustomersAsync(null, CancellationToken.None)).Value![0];
        var editor = new CustomerEditViewModel(client, loc, existing)
        {
            Name = "New Name",
            CreditLimit = 900m
        };

        Assert.True(await editor.SaveAsync());
        Assert.Equal(existing.CustomerCode, editor.Code);
        Assert.Equal("New Name", editor.Name);
        Assert.Equal(existing.RowVersion + 1, editor.RowVersion);
    }

    [Fact]
    public void A_negative_credit_limit_is_clamped_to_zero()
    {
        var editor = CreateEditor();
        editor.CreditLimit = -50m;

        Assert.Equal(0m, editor.CreditLimit);
    }
}
