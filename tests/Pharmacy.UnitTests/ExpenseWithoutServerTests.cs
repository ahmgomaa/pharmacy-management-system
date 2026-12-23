using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Expenses;

namespace Pharmacy.UnitTests;

/// <summary>
/// The expenses screen with no server behind it: the dialog's save goes through the terminal's own write path,
/// and a terminal with no database refuses it rather than posting an expense the drawer here cannot account
/// for at closing.
///
/// What FakeExpenses deliberately does not enforce: the finance.manage_expenses permission, the journal entry
/// and the audit line, the expense category's account lookup, and the per-branch number the terminal issues.
/// Those live in EfExpenseWriteRepository and are proved against the tables.
/// </summary>
public sealed class ExpenseWithoutServerTests
{
    private static (ExpenseEditViewModel Editor, FakeExpenses Store) Editor(FakeExpenses? store = null)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var client = new DemoApiClient();
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        store ??= new FakeExpenses();
        var gateway = new ExpenseGateway(client, () => store, session);
        var categories = new[] { new ExpenseCategoryDto(store.CategoryId, "Cleaning", "نظافة") };
        var containers = new[] { new CashContainerDto(store.DrawerId ?? Guid.NewGuid(), "Main drawer", "الدرج", "DRAWER") };
        var editor = new ExpenseEditViewModel(client, loc, categories, containers, null, gateway)
        {
            Description = "Packaging bags",
            Amount = 35m
        };
        return (editor, store);
    }

    [Fact]
    public async Task An_expense_is_posted_into_the_terminal_with_its_drawer_movement()
    {
        var (editor, store) = Editor();

        Assert.True(await editor.SaveAsync(), editor.StatusMessage);

        var posted = Assert.Single(store.Expenses);
        Assert.Equal(35m, posted.Amount);
        Assert.StartsWith("EXP-", posted.Number);
        var movement = Assert.Single(store.Movements);
        Assert.Equal(-35m, movement.Amount);
        Assert.Equal(posted.Id, movement.ExpenseId);
    }

    [Fact]
    public async Task An_expense_of_nothing_is_refused_and_writes_nothing()
    {
        var (editor, store) = Editor();
        editor.Amount = 0m;

        Assert.False(await editor.SaveAsync());

        Assert.Empty(store.Expenses);
        Assert.Empty(store.Movements);
    }

    [Fact]
    public async Task An_expense_with_no_description_is_refused()
    {
        var (editor, store) = Editor();
        editor.Description = "   ";

        Assert.False(await editor.SaveAsync());

        Assert.Empty(store.Expenses);
    }

    [Fact]
    public async Task A_cash_expense_with_no_drawer_behind_the_shift_is_refused()
    {
        var store = new FakeExpenses { DrawerId = null };
        var (editor, _) = Editor(store);

        Assert.False(await editor.SaveAsync());

        Assert.Empty(store.Expenses);
    }

    /// <summary>
    /// The rule the till learned: a terminal with no database does not post to a server instead. The screen
    /// says nothing was written rather than booking the money somewhere this shop cannot read.
    /// </summary>
    [Fact]
    public async Task A_terminal_with_no_database_refuses_the_expense()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var editor = new ExpenseEditViewModel(new DemoApiClient(), loc,
            new[] { new ExpenseCategoryDto(Guid.NewGuid(), "Cleaning", "نظافة") },
            new[] { new CashContainerDto(Guid.NewGuid(), "Main drawer", "الدرج", "DRAWER") })
        {
            Description = "Packaging bags",
            Amount = 35m
        };

        Assert.False(await editor.SaveAsync());
        Assert.Contains("no database", editor.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// One fake for the expenses screen's write: a category, a drawer, the open shift that drawer belongs to, the
/// expenses written and the movements they posted. It refuses what the Ef implementation refuses - a source
/// that is not cash, InstaPay or wallet, a description that is blank, an amount that is not positive, a
/// category that does not exist, and cash with no drawer to leave from.
/// </summary>
public sealed class FakeExpenses : IExpenseWriteRepository
{
    public sealed class Expense(Guid id, string number, string description, decimal amount, string method)
    {
        public Guid Id { get; } = id;
        public string Number { get; } = number;
        public string Description { get; set; } = description;
        public decimal Amount { get; set; } = amount;
        public string Method { get; set; } = method;
        public int RowVersion { get; set; } = 1;
        public string Status { get; set; } = "POSTED";
    }

    public sealed record Movement(Guid ExpenseId, decimal Amount, Guid ContainerId);

    public Guid CategoryId { get; set; } = Guid.NewGuid();
    public Guid? DrawerId { get; set; } = Guid.NewGuid();
    public Guid? OpenShiftId { get; set; } = Guid.NewGuid();

    public List<Expense> Expenses { get; } = new();
    public List<Movement> Movements { get; } = new();

    public Task<ExpenseSaveResult> SaveAsync(ExpenseSaveRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.UserId == Guid.Empty || request.BranchId == Guid.Empty)
        {
            return Task.FromResult(ExpenseSaveResult.Fail("NOT_ALLOWED",
                "A signed-in user and a branch are required.", 401));
        }

        var method = (request.PaymentMethod ?? "CASH").Trim().ToUpperInvariant();
        if (method is not ("CASH" or "INSTAPAY" or "WALLET"))
        {
            return Task.FromResult(ExpenseSaveResult.Fail("INVALID_TENDER",
                $"{request.PaymentMethod} is not a source this pharmacy books expenses against. Use cash, InstaPay or wallet.",
                400));
        }

        if (string.IsNullOrWhiteSpace(request.Description))
        {
            return Task.FromResult(ExpenseSaveResult.Fail("INVALID_REQUEST", "An expense needs a description.", 400));
        }

        if (request.Amount <= 0m)
        {
            return Task.FromResult(ExpenseSaveResult.Fail("INVALID_REQUEST",
                "The amount must be greater than zero.", 400));
        }

        if (request.CategoryId != CategoryId)
        {
            return Task.FromResult(ExpenseSaveResult.Fail("NOT_FOUND",
                "No expense category exists with this identifier.", 404));
        }

        if (method == "CASH" && DrawerId is null)
        {
            return Task.FromResult(ExpenseSaveResult.Fail("INVALID_REQUEST",
                "No drawer is open to book a cash expense against.", 400));
        }

        var id = request.Id ?? Guid.NewGuid();
        var existing = Expenses.FirstOrDefault(expense => expense.Id == id);
        if (existing is null)
        {
            existing = new Expense(id, "EXP-2026-" + (Expenses.Count + 1).ToString("D4"),
                request.Description.Trim(), request.Amount, method);
            Expenses.Add(existing);
        }
        else
        {
            if (request.RowVersion is { } version && version != existing.RowVersion)
            {
                return Task.FromResult(ExpenseSaveResult.Fail("STALE_ROW",
                    "This expense changed since it was opened. Reload it and try again.", 409));
            }

            existing.Description = request.Description.Trim();
            existing.Amount = request.Amount;
            existing.Method = method;
            existing.RowVersion += 1;
        }

        if (method == "CASH")
        {
            Movements.Add(new Movement(existing.Id, -request.Amount, DrawerId.Value));
        }

        return Task.FromResult(ExpenseSaveResult.Ok(new ExpenseSaved(existing.Id, existing.Number,
            request.ExpenseDate, request.CategoryId, "Cleaning", "نظافة", existing.Description, existing.Amount,
            method, "Main drawer", "tester", existing.Status, existing.RowVersion,
            method == "CASH" ? DrawerId : null)));
    }
}
