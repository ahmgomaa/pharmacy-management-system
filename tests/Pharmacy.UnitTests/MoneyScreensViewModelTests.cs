using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Cash;
using Pharmacy.Desktop.Core.Modules.Expenses;
using Pharmacy.Desktop.Core.Modules.Returns;
using Pharmacy.Desktop.Core.Modules.Shifts;

namespace Pharmacy.UnitTests;

/// <summary>
/// The money screens: the returns list, expenses, the cash a shift moves and the shift summary.
/// Each one is exercised against the demo client, which answers the same shapes as the API.
/// </summary>
public sealed class MoneyScreensViewModelTests
{
    private static Pharmacy.Desktop.Core.Data.ShiftGateway NewGateway(DemoApiClient api) =>
        new(() => new DemoShiftRepository(api),
            new Pharmacy.Desktop.Core.Data.SessionContext { BranchId = Guid.NewGuid(), UserId = Guid.NewGuid() });

    private static Loc Loc(bool arabic = false)
    {
        var loc = new Loc();
        loc.SetLanguage(arabic);
        return loc;
    }

    [Fact]
    public async Task The_returns_list_shows_the_invoice_method_and_total_of_each_return()
    {
        var viewModel = new ReturnsListViewModel(new DemoApiClient(), Loc());
        viewModel.FromText = "2000-01-01";
        viewModel.ToText = "2099-12-31";

        await viewModel.LoadAsync();

        Assert.Equal(3, viewModel.Returns.Count);
        Assert.False(viewModel.IsEmpty);
        Assert.Equal("INV-2026-000128", viewModel.Returns[0].InvoiceNumber);
        Assert.Equal("Cash", viewModel.Returns[0].Method);
        Assert.Equal("InstaPay", viewModel.Returns[1].Method);
        Assert.Equal("70.25", viewModel.TotalLabel.Replace("EGP ", string.Empty));
    }

    [Fact]
    public async Task The_returns_list_filters_on_the_invoice_number()
    {
        var viewModel = new ReturnsListViewModel(new DemoApiClient(), Loc())
        {
            FromText = "2000-01-01",
            ToText = "2099-12-31",
            InvoiceFilter = "000121"
        };

        await viewModel.LoadAsync();

        Assert.Single(viewModel.Returns);
        Assert.Equal("RET-2026-000040", viewModel.Returns[0].Number);
    }

    [Fact]
    public async Task A_bad_date_on_the_returns_list_is_refused_before_the_call()
    {
        var viewModel = new ReturnsListViewModel(new DemoApiClient(), Loc()) { FromText = "22/12/2026" };

        await viewModel.LoadAsync();

        Assert.Equal("The date is not valid. Use yyyy-MM-dd.", viewModel.StatusMessage);
        Assert.Empty(viewModel.Returns);
    }

    [Fact]
    public async Task Opening_a_return_reads_its_lines_and_the_refund()
    {
        var viewModel = new ReturnsListViewModel(new DemoApiClient(), Loc())
        {
            FromText = "2000-01-01",
            ToText = "2099-12-31"
        };
        await viewModel.LoadAsync();

        SalesReturnDetailDto? opened = null;
        viewModel.ReturnOpened += (_, detail) => opened = detail;

        var detail = await viewModel.LoadDetailAsync();

        Assert.NotNull(detail);
        Assert.NotNull(opened);
        Assert.Equal(2, detail!.Lines.Count);
        Assert.Equal("Panadol Extra 24 tabs", detail.Lines[0].NameEn);
        Assert.Equal("CASH", detail.RefundMethod);

        var card = new ReturnDetailViewModel(detail, "hint");
        Assert.Equal("Cash", card.MethodLabel);
        Assert.Equal(2, card.Lines.Count);
        Assert.Equal("Yes", card.Lines[0].RestockLabel);
    }

    [Fact]
    public async Task The_expense_list_totals_the_range_and_names_the_source()
    {
        var viewModel = new ExpensesViewModel(new DemoApiClient(), Loc())
        {
            FromText = "2000-01-01",
            ToText = "2099-12-31"
        };

        await viewModel.LoadAsync();

        Assert.Equal(3, viewModel.Expenses.Count);
        Assert.Equal("340.00", viewModel.TotalLabel.Replace("EGP ", string.Empty));
        Assert.Equal("35.00", viewModel.CashLabel.Replace("EGP ", string.Empty));
        Assert.Equal("Main Till Drawer", viewModel.Expenses[0].Source);
        Assert.Equal("InstaPay", viewModel.Expenses[1].Source);
    }

    [Fact]
    public async Task An_expense_needs_a_description_a_category_and_a_positive_amount()
    {
        var client = new DemoApiClient();
        var categories = await client.GetExpenseCategoriesAsync(CancellationToken.None);
        var containers = await client.GetCashContainersAsync(CancellationToken.None);
        var editor = new ExpenseEditViewModel(client, Loc(), categories.Value!, containers.Value!);

        editor.Description = "  ";
        Assert.False(await editor.SaveAsync());
        Assert.Equal("Enter the expense description.", editor.StatusMessage);

        editor.Description = "Cleaning supplies";
        editor.Amount = 0m;
        Assert.False(await editor.SaveAsync());
        Assert.Equal("The amount must be greater than zero.", editor.StatusMessage);
    }

    [Fact]
    public async Task A_card_is_not_a_source_an_expense_can_be_paid_from()
    {
        var client = new DemoApiClient();
        var categories = await client.GetExpenseCategoriesAsync(CancellationToken.None);
        var containers = await client.GetCashContainersAsync(CancellationToken.None);
        var editor = new ExpenseEditViewModel(client, Loc(), categories.Value!, containers.Value!)
        {
            Description = "Cleaning supplies",
            Amount = 12m,
            Method = "VISA"
        };

        Assert.False(await editor.SaveAsync());
        Assert.Equal("An expense is paid in cash, InstaPay or wallet.", editor.StatusMessage);
    }

    [Fact]
    public async Task Saving_an_expense_reports_the_row_the_server_stored()
    {
        var client = new DemoApiClient();
        var categories = await client.GetExpenseCategoriesAsync(CancellationToken.None);
        var containers = await client.GetCashContainersAsync(CancellationToken.None);
        // The expense is written into the terminal's own store, which is where the save goes now; the store is
        // told which category the screen is showing, so the category check is answered by the same id.
        var store = new FakeExpenses { CategoryId = categories.Value![0].Id };
        var gateway = new Pharmacy.Desktop.Core.Data.ExpenseGateway(client, () => store,
            new Pharmacy.Desktop.Core.Data.SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() });
        var editor = new ExpenseEditViewModel(client, Loc(), categories.Value!, containers.Value!, null, gateway)
        {
            Description = "Packaging bags",
            Amount = 35m,
            Method = "CASH"
        };

        ExpenseRowDto? saved = null;
        editor.Saved += (_, row) => saved = row;

        Assert.True(await editor.SaveAsync());
        Assert.NotNull(saved);
        Assert.Equal(35m, saved!.Amount);
        Assert.Equal("CASH", saved.PaymentMethod);
        Assert.StartsWith("EXP-", saved.Number);
    }

    [Fact]
    public async Task Cash_movements_show_who_moved_the_cash_and_its_reason()
    {
        var viewModel = new CashMovementsViewModel(new DemoApiClient(), Loc(), NewGateway(new DemoApiClient()));

        await viewModel.LoadAsync();

        Assert.Equal(3, viewModel.Movements.Count);
        Assert.Equal("100.00", viewModel.InLabel.Replace("EGP ", string.Empty));
        Assert.Equal("85.00", viewModel.OutLabel.Replace("EGP ", string.Empty));
        Assert.Equal("15.00", viewModel.NetLabel.Replace("EGP ", string.Empty));
        Assert.Equal("System Administrator", viewModel.Movements[0].CreatedByName);
        Assert.Equal("Bank drop", viewModel.Movements[0].Reason);
    }

    [Fact]
    public async Task A_cash_movement_needs_a_reason()
    {
        var viewModel = new CashMovementsViewModel(new DemoApiClient(), Loc(), NewGateway(new DemoApiClient()));
        await viewModel.LoadAsync();
        viewModel.Amount = 50m;
        viewModel.Reason = " ";

        Assert.False(await viewModel.AddAsync());
        Assert.Equal("Enter the reason for the movement.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task A_pay_in_is_recorded_against_the_open_shift()
    {
        var viewModel = new CashMovementsViewModel(new DemoApiClient(), Loc(), NewGateway(new DemoApiClient()));
        await viewModel.LoadAsync();

        viewModel.Kind = "in";
        viewModel.Amount = 60m;
        viewModel.Reason = "Change float top-up";

        Assert.True(await viewModel.AddAsync());
        Assert.Equal(4, viewModel.Movements.Count);
        Assert.Equal(60m, viewModel.Movements[0].Amount);
        Assert.Equal("Pay in", viewModel.Movements[0].Kind);
    }

    [Fact]
    public async Task The_shift_summary_breaks_the_takings_down_by_tender()
    {
        var viewModel = new ShiftViewModel(new DemoApiClient(), Loc(), NewGateway(new DemoApiClient()));

        await viewModel.LoadAsync();

        Assert.Equal(4, viewModel.Tenders.Count);
        Assert.Equal("Cash", viewModel.Tenders[0].Label);
        Assert.Equal(1840.50m, viewModel.Tenders[0].Amount);
        Assert.Equal("3256.25", viewModel.SalesLabel.Replace("EGP ", string.Empty));
        Assert.Equal("35.00", viewModel.ExpensesLabel.Replace("EGP ", string.Empty));
        Assert.Equal("100.00", viewModel.CashInLabel.Replace("EGP ", string.Empty));
        Assert.Equal("50.00", viewModel.CashOutLabel.Replace("EGP ", string.Empty));
        Assert.Equal("2055.50", viewModel.ExpectedLabel.Replace("EGP ", string.Empty));
    }

    [Fact]
    public async Task The_shift_screen_names_who_opened_it()
    {
        var viewModel = new ShiftViewModel(new DemoApiClient(), Loc(), NewGateway(new DemoApiClient()));

        await viewModel.LoadAsync();

        Assert.Equal("System Administrator", viewModel.OpenedByLabel);
        Assert.Equal(string.Empty, viewModel.ClosedByLabel);
    }

    [Fact]
    public async Task A_pay_out_on_the_shift_screen_needs_a_reason()
    {
        var viewModel = new ShiftViewModel(new DemoApiClient(), Loc(), NewGateway(new DemoApiClient()));
        await viewModel.LoadAsync();
        viewModel.MovementKind = "out";
        viewModel.MovementAmount = 25m;
        viewModel.MovementReason = string.Empty;

        Assert.False(await viewModel.AddMovementAsync());
        Assert.Equal("Enter the reason for the movement.", viewModel.StatusMessage);
    }

    [Fact]
    public void The_tender_labels_cover_the_four_methods_and_nothing_else()
    {
        var loc = Loc();

        Assert.Equal("Cash", TenderLabels.Label(loc, "cash"));
        Assert.Equal("InstaPay", TenderLabels.Label(loc, "INSTAPAY"));
        Assert.Equal("Wallet", TenderLabels.Label(loc, "WALLET"));
        Assert.Equal("Credit", TenderLabels.Label(loc, "CREDIT"));
        Assert.Equal("VISA", TenderLabels.Label(loc, "VISA"));
        Assert.Equal(4, TenderLabels.Methods.Count);
        Assert.DoesNotContain("CARD", TenderLabels.Methods);
    }
}

/// <summary>
/// A selection that moves while a fetch is in flight. The dialog and the refund have to act on the
/// row the operator picked, so these pin the selection before the call.
/// </summary>
public sealed class MoneyScreensSelectionTests
{
    private static Loc English()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        return loc;
    }

    private sealed class SelectionMovingClient : DemoApiClient
    {
        public Action? BeforeAnswer { get; set; }

        public override async Task<ApiResult<IReadOnlyList<ExpenseRowDto>>> GetExpensesAsync(DateOnly from, DateOnly to,
            Guid? categoryId, CancellationToken cancellationToken)
        {
            BeforeAnswer?.Invoke();
            return await base.GetExpensesAsync(from, to, categoryId, cancellationToken);
        }

        public override async Task<ApiResult<SalesReturnDetailDto>> GetSalesReturnAsync(Guid returnId,
            CancellationToken cancellationToken)
        {
            BeforeAnswer?.Invoke();
            return await base.GetSalesReturnAsync(returnId, cancellationToken);
        }
    }

    [Fact]
    public async Task Moving_the_selection_during_the_fetch_still_opens_the_expense_that_was_picked()
    {
        var client = new SelectionMovingClient();
        var viewModel = new ExpensesViewModel(client, English())
        {
            FromText = "2000-01-01",
            ToText = "2099-12-31"
        };

        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Expenses[0];
        var picked = viewModel.Selected.Id;

        ExpenseRowDto? opened = null;
        viewModel.EditRequested += (_, row) => opened = row;
        client.BeforeAnswer = () => viewModel.Selected = viewModel.Expenses.Last();

        await viewModel.EditSelectedAsync();

        Assert.NotNull(opened);
        Assert.Equal(picked, opened!.Id);
    }

    [Fact]
    public async Task Moving_the_selection_during_the_fetch_still_opens_the_return_that_was_picked()
    {
        var client = new SelectionMovingClient();
        var viewModel = new ReturnsListViewModel(client, English())
        {
            FromText = "2000-01-01",
            ToText = "2099-12-31"
        };

        await viewModel.LoadAsync();
        viewModel.Selected = viewModel.Returns[0];
        var picked = viewModel.Selected.Number;

        SalesReturnDetailDto? opened = null;
        viewModel.ReturnOpened += (_, detail) => opened = detail;
        client.BeforeAnswer = () => viewModel.Selected = viewModel.Returns.Last();

        await viewModel.LoadDetailAsync();

        Assert.NotNull(opened);
        Assert.Equal(picked, opened!.ReturnNumber);
    }
}
