using Pharmacy.Application.Abstractions;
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

    /// <summary>
    /// An editor wired the way the screen is: its save goes to the terminal's own store, not to a server.
    /// </summary>
    private static CustomerEditViewModel CreateEditor(CustomerDto? customer = null, FakeCustomers? store = null)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var client = new DemoApiClient();
        var gateway = new Pharmacy.Desktop.Core.Data.CustomerGateway(client, () => store ?? new FakeCustomers(),
            new Pharmacy.Desktop.Core.Data.SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() });
        return new CustomerEditViewModel(client, loc, customer, null, gateway);
    }

    /// <summary>A client that always fails, so a test can see what a failed load does to the screen.</summary>
    private sealed class FailingClient : DemoApiClient
    {
        public override Task<ApiResult<IReadOnlyList<CustomerDto>>> GetCustomersAsync(string? query, CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<IReadOnlyList<CustomerDto>>.Fail(
                new ApiErrorBody("SERVER_ERROR", "The server could not be reached.", null), 500));
    }

    [Fact]
    public async Task A_failed_load_shows_the_error_and_not_the_no_match_message()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var viewModel = new CustomersViewModel(new FailingClient(), loc);

        await viewModel.LoadAsync();

        Assert.False(viewModel.IsEmpty);
        Assert.NotNull(viewModel.StatusMessage);
    }

    /// <summary>A client whose save only finishes when the test says so, so a save can be in flight.</summary>
    private sealed class SlowSaveClient : DemoApiClient
    {
        public TaskCompletionSource<ApiResult<CustomerDto>> Pending { get; } = new();

        public override Task<ApiResult<CustomerDto>> SaveCustomerAsync(CustomerWrite customer, CancellationToken cancellationToken) =>
            Pending.Task;
    }

    [Fact]
    public async Task A_second_save_while_the_first_is_in_flight_is_ignored()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var client = new DemoApiClient();
        var store = new SlowCustomerStore();
        var gateway = new Pharmacy.Desktop.Core.Data.CustomerGateway(client, () => store,
            new Pharmacy.Desktop.Core.Data.SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() });
        var editor = new CustomerEditViewModel(client, loc, null, null, gateway);
        editor.Name = "Mona Salah";

        var first = editor.SaveAsync();
        var second = await editor.SaveAsync();

        Assert.False(second);

        store.Pending.SetResult(CustomerSaveResult.Ok(
            new CustomerSaved(Guid.NewGuid(), "CUS-001", "Mona Salah", "01000000000", null, 0m, true, 1, false)));
        Assert.True(await first, editor.StatusMessage);
    }

    /// <summary>A store whose save does not come back until the test says so.</summary>
    private sealed class SlowCustomerStore : ICustomerWriteRepository
    {
        public TaskCompletionSource<CustomerSaveResult> Pending { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<CustomerSaveResult> SaveAsync(CustomerSaveRequest request, Guid userId,
            CancellationToken cancellationToken = default) => Pending.Task;

        public Task<CustomerReceiptResult> TakePaymentAsync(CustomerReceiptRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(CustomerReceiptResult.Fail("NOT_USED", "Not used by this test.", 400));
    }

    [Fact]
    public async Task Switching_language_relabels_the_rows_and_the_empty_message()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var viewModel = new CustomersViewModel(new DemoApiClient(), loc);
        await viewModel.LoadAsync();
        Assert.Equal("Yes", viewModel.Customers[0].ActiveLabel);

        loc.SetLanguage(true);

        Assert.Equal("لا يوجد عملاء على هذا الفرع بعد.", viewModel.EmptyMessage);
        Assert.Equal("نعم", viewModel.Customers[0].ActiveLabel);

        // Typing a term switches the message back to the one about the search, not the directory.
        viewModel.SearchText = "nobody";
        Assert.Equal("لا يوجد عملاء مطابقون لهذا البحث.", viewModel.EmptyMessage);
    }

    [Fact]
    public async Task The_list_loads_customers_and_counts_them()
    {
        var viewModel = Create();

        await viewModel.LoadAsync();

        Assert.Equal(3, viewModel.Customers.Count);
        Assert.Equal("3", viewModel.CountLabel);
        Assert.False(viewModel.IsEmpty);
    }

    [Fact]
    public async Task The_totals_strip_adds_up_the_active_customers_and_their_credit_limits()
    {
        var viewModel = Create();

        await viewModel.LoadAsync();

        Assert.Equal(3, viewModel.ActiveCount);
        Assert.Equal("3", viewModel.ActiveLabel);
        Assert.Equal(2000m, viewModel.CreditTotal);
        Assert.Equal("EGP 2000.00", viewModel.CreditTotalLabel);
    }

    [Fact]
    public async Task A_customer_row_shows_its_credit_limit_as_money_and_its_state_as_yes_or_no()
    {
        var viewModel = Create();

        await viewModel.LoadAsync();

        var row = viewModel.Customers[0];
        Assert.Equal("Ahmed Gamal", row.Name);
        Assert.Equal("CUS-00001", row.Code);
        Assert.Equal("01001234567", row.Mobile);
        Assert.Equal("EGP 500.00", row.CreditLabel);
        Assert.Equal("Yes", row.ActiveLabel);
    }

    [Fact]
    public async Task Searching_narrows_the_list_by_name()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.SearchText = "Mona";
        await viewModel.LoadAsync();

        var customer = Assert.Single(viewModel.Customers);
        Assert.Equal("Mona Salah", customer.Name);
        Assert.Equal("1", viewModel.CountLabel);
        Assert.Equal("EGP 0.00", viewModel.CreditTotalLabel);
    }

    [Fact]
    public async Task A_search_with_no_matches_reports_the_empty_state()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        viewModel.SearchText = "nobody";
        await viewModel.LoadAsync();

        Assert.True(viewModel.IsEmpty);
        Assert.Equal("0", viewModel.CountLabel);
        Assert.Equal("No customers match this search.", viewModel.EmptyMessage);
        Assert.Null(viewModel.StatusMessage);
    }

    [Fact]
    public async Task Edit_is_only_available_once_a_customer_is_selected()
    {
        var viewModel = Create();
        await viewModel.LoadAsync();

        Assert.False(viewModel.EditCommand.CanExecute(null));

        viewModel.Selected = viewModel.Customers[0];
        Assert.True(viewModel.EditCommand.CanExecute(null));
        Assert.True(viewModel.HasSelection);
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
        Assert.Equal(viewModel.Customers[0].Name, editor!.Name);
        Assert.Equal(viewModel.Customers[0].Code, editor.Code);
    }

    [Fact]
    public void Opening_the_editor_for_a_new_customer_starts_empty_on_the_first_tab()
    {
        var viewModel = Create();
        CustomerEditViewModel? editor = null;
        viewModel.EditRequested += requested => editor = requested;

        viewModel.NewCustomer();

        Assert.NotNull(editor);
        Assert.Equal(string.Empty, editor!.Name);
        Assert.Equal(0, editor.TabIndex);
        Assert.Equal("New customer", editor.Title);
    }

    [Fact]
    public async Task A_new_customer_needs_a_name()
    {
        var editor = CreateEditor();

        Assert.False(await editor.SaveAsync());
        Assert.Equal("A customer name is required.", editor.StatusMessage);
        Assert.Equal("A customer name is required.", editor.NameError);
        Assert.True(editor.HasNameError);
        Assert.Equal("general", editor.SelectedTab);
        Assert.Equal(0, editor.TabIndex);
    }

    [Fact]
    public async Task Typing_a_name_clears_the_field_error()
    {
        var editor = CreateEditor();

        Assert.False(await editor.SaveAsync());
        Assert.True(editor.HasNameError);

        editor.Name = "Nour";
        Assert.False(editor.HasNameError);
    }

    [Fact]
    public void The_tab_strip_and_the_selected_tab_name_stay_in_step()
    {
        var editor = CreateEditor();

        editor.TabIndex = 2;
        Assert.Equal("contracts", editor.SelectedTab);

        editor.SelectedTab = "discounts";
        Assert.Equal(1, editor.TabIndex);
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
        Assert.False(editor.HasNameError);
    }

    [Fact]
    public async Task Saving_an_existing_customer_keeps_its_code_and_raises_the_row_version()
    {
        var client = new DemoApiClient();
        var loc = new Loc();
        loc.SetLanguage(false);
        var existing = (await client.GetCustomersAsync(null, CancellationToken.None)).Value![0];
        // The terminal holds the row the editor loaded, so the save lands on the version it was given.
        var store = new FakeCustomers();
        var row = store.Seed(existing.CustomerCode, existing.FullName);
        var loaded = new CustomerDto(row.Id, row.CustomerCode, row.FullName, null, null, 0m, true, row.RowVersion);
        var gateway = new Pharmacy.Desktop.Core.Data.CustomerGateway(client, () => store,
            new Pharmacy.Desktop.Core.Data.SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() });
        var editor = new CustomerEditViewModel(client, loc, loaded, null, gateway)
        {
            Name = "New Name",
            CreditLimit = 900m
        };

        Assert.True(await editor.SaveAsync());
        Assert.Equal(loaded.CustomerCode, editor.Code);
        Assert.Equal("New Name", editor.Name);
        Assert.Equal(loaded.RowVersion + 1, editor.RowVersion);
    }

    [Fact]
    public void A_negative_credit_limit_is_clamped_to_zero()
    {
        var editor = CreateEditor();
        editor.CreditLimit = -50m;

        Assert.Equal(0m, editor.CreditLimit);
    }

    [Fact]
    public async Task The_arabic_list_says_yes_in_arabic_and_carries_the_arabic_empty_message()
    {
        var viewModel = Create(arabic: true);

        await viewModel.LoadAsync();

        Assert.Equal("نعم", viewModel.Customers[0].ActiveLabel);
        Assert.Equal("لا يوجد عملاء على هذا الفرع بعد.", viewModel.EmptyMessage);
    }

    [Fact]
    public async Task An_empty_directory_says_nobody_is_on_file_rather_than_nothing_matched_a_search()
    {
        var viewModel = Create();

        await viewModel.LoadAsync();
        viewModel.SearchText = "nobody";
        await viewModel.LoadAsync();
        Assert.Equal("No customers match this search.", viewModel.EmptyMessage);

        viewModel.SearchText = string.Empty;
        Assert.Equal("No customers on file yet.", viewModel.EmptyMessage);
    }
}
