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
/// What FakeExpenses deliberately does not enforce: the finance.manage_expenses permission, the audit line, the
/// expense category's account lookup and the per-branch number the terminal issues. Those live in
/// EfExpenseWriteRepository and are proved against the tables.
/// </summary>
public sealed class ExpenseWithoutServerTests
{
    private static Loc NewLoc()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        return loc;
    }

    private static ExpenseRowDto RowFor(FakeExpenses.Expense expense) =>
        new(expense.Id, expense.Number, expense.ExpenseDate, expense.CategoryId, "Cleaning", "نظافة",
            expense.Description, expense.Amount, expense.Method, "Main drawer", "tester", expense.Status,
            expense.RowVersion, expense.Method == "CASH" ? expense.ContainerId : null);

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

    [Fact]
    public async Task A_correction_posts_the_corrected_books_and_the_drawer_agrees()
    {
        var (editor, store) = Editor();
        Assert.True(await editor.SaveAsync(), editor.StatusMessage);
        var posted = Assert.Single(store.Expenses);

        // The correction opens on the expense it corrects.
        var editor2 = new ExpenseEditViewModel(new DemoApiClient(), NewLoc(),
            new[] { new ExpenseCategoryDto(store.CategoryId, "Cleaning", "نظافة") },
            new[] { new CashContainerDto(store.DrawerId!.Value, "Main drawer", "الدرج", "DRAWER") },
            RowFor(posted), new ExpenseGateway(new DemoApiClient(), () => store,
                new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() }))
        {
            Description = "Packaging bags and tape",
            Amount = 50m
        };
        Assert.True(await editor2.SaveAsync(), editor2.StatusMessage);

        // The drawer and the books end the correction agreeing: 35 out and corrected to 50, so the drawer is
        // 50 short and the cost is 50. Each entry balances on its own, so what proves it is the account's net.
        Assert.Equal(-50m, store.Movements.Sum(movement => movement.Amount));
        Assert.Equal(50m, store.Journal.Where(line => line.AccountCode == "1010")
            .Sum(line => line.Credit - line.Debit));
        Assert.Equal(50m, store.Journal.Where(line => line.AccountCode == "5095")
            .Sum(line => line.Debit - line.Credit));
        Assert.Equal(50m, Assert.Single(store.Expenses).Amount);
    }

    [Fact]
    public async Task A_retried_expense_with_the_same_request_id_is_booked_once()
    {
        var store = new FakeExpenses();
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var gateway = new ExpenseGateway(new DemoApiClient(), () => store, session);
        var requestId = Guid.NewGuid();
        var write = new ExpenseWriteInput(store.CategoryId, "Packaging bags", 35m, null, "CASH",
            store.DrawerId, null, requestId);

        var first = await gateway.SaveAsync(null, write, CancellationToken.None);
        var second = await gateway.SaveAsync(null, write, CancellationToken.None);

        Assert.True(first.IsSuccess, first.Error?.Message);
        Assert.True(second.IsSuccess, second.Error?.Message);
        Assert.Equal(first.Value!.Id, second.Value!.Id);
        Assert.Single(store.Expenses);
        Assert.Single(store.Movements);
        Assert.Equal(2, store.Journal.Count);
    }

    [Fact]
    public async Task Cash_with_no_open_shift_is_refused_the_way_the_receipt_is()
    {
        var store = new FakeExpenses { OpenShiftId = null };
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var gateway = new ExpenseGateway(new DemoApiClient(), () => store, session);

        var result = await gateway.SaveAsync(null,
            new ExpenseWriteInput(store.CategoryId, "Packaging bags", 35m, null, "CASH", store.DrawerId),
            CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("NO_OPEN_SHIFT", result.Error?.Code);
        Assert.Empty(store.Expenses);
        Assert.Empty(store.Movements);
        Assert.Empty(store.Journal);
    }

    [Fact]
    public async Task A_correction_that_sends_no_date_keeps_the_date_the_expense_has()
    {
        var store = new FakeExpenses();
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var gateway = new ExpenseGateway(new DemoApiClient(), () => store, session);
        var opened = new DateOnly(2026, 11, 2);

        var first = await gateway.SaveAsync(null,
            new ExpenseWriteInput(store.CategoryId, "Packaging bags", 35m, opened, "CASH", store.DrawerId),
            CancellationToken.None);
        var corrected = await gateway.SaveAsync(first.Value!.Id,
            new ExpenseWriteInput(store.CategoryId, "Packaging bags", 40m, null, "CASH", store.DrawerId,
                first.Value.RowVersion),
            CancellationToken.None);

        Assert.True(corrected.IsSuccess, corrected.Error?.Message);
        Assert.Equal(opened, Assert.Single(store.Expenses).ExpenseDate);
        Assert.Equal(opened, corrected.Value!.ExpenseDate);
    }

    [Fact]
    public async Task A_correction_of_a_row_that_moved_under_it_is_refused()
    {
        var store = new FakeExpenses();
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        var gateway = new ExpenseGateway(new DemoApiClient(), () => store, session);
        var first = await gateway.SaveAsync(null,
            new ExpenseWriteInput(store.CategoryId, "Packaging bags", 35m, null, "CASH", store.DrawerId),
            CancellationToken.None);
        Assert.True(await gateway.SaveAsync(first.Value!.Id,
            new ExpenseWriteInput(store.CategoryId, "Packaging bags", 36m, null, "CASH", store.DrawerId,
                first.Value.RowVersion), CancellationToken.None) is { IsSuccess: true });

        // The same row version again: someone else's save landed in between.
        var stale = await gateway.SaveAsync(first.Value.Id,
            new ExpenseWriteInput(store.CategoryId, "Packaging bags", 37m, null, "CASH", store.DrawerId,
                first.Value.RowVersion), CancellationToken.None);

        Assert.False(stale.IsSuccess);
        Assert.Equal("STALE_ROW", stale.Error?.Code);
        Assert.Equal(36m, Assert.Single(store.Expenses).Amount);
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
/// expenses written, the movements they posted and the books they posted with them. It refuses what the Ef
/// implementation refuses - a source that is not cash, InstaPay or wallet, a description that is blank, an
/// amount that is not positive, a category that does not exist, cash with no open shift, a correction whose row
/// version has moved, and a retry carrying a request id it already booked.
///
/// What it does not enforce: the finance.manage_expenses permission, the audit line, the category's account
/// lookup and the per-branch number the terminal issues.
/// </summary>
public sealed class FakeExpenses : IExpenseWriteRepository
{
    /// <summary>The account a fake category books against; the real one reads it from expense_categories.</summary>
    private const string ExpenseAccount = "5095";

    private const string CashAccount = "1010";

    private const string BankAccount = "1020";

    public sealed class Expense(Guid id, string number, string description, decimal amount, string method,
        DateOnly expenseDate, Guid categoryId, Guid? containerId, Guid? requestId)
    {
        public Guid Id { get; } = id;
        public string Number { get; } = number;
        public string Description { get; set; } = description;
        public decimal Amount { get; set; } = amount;
        public string Method { get; set; } = method;
        public DateOnly ExpenseDate { get; set; } = expenseDate;
        public Guid CategoryId { get; set; } = categoryId;
        public Guid? ContainerId { get; set; } = containerId;
        public Guid? RequestId { get; } = requestId;
        public int RowVersion { get; set; } = 1;
        public string Status { get; set; } = "POSTED";
    }

    public sealed record Movement(Guid ExpenseId, decimal Amount, Guid ContainerId);

    public sealed record JournalEntry(Guid ExpenseId, string AccountCode, decimal Debit, decimal Credit,
        string Description);

    public Guid CategoryId { get; set; } = Guid.NewGuid();
    public Guid? DrawerId { get; set; } = Guid.NewGuid();
    public Guid? OpenShiftId { get; set; } = Guid.NewGuid();
    public DateOnly Today { get; set; } = new(2026, 12, 23);

    public List<Expense> Expenses { get; } = new();
    public List<Movement> Movements { get; } = new();
    public List<JournalEntry> Journal { get; } = new();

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

        // A retry is the expense already written, not a second one.
        if (request.Id is null && request.RequestId is { } retried
            && Expenses.FirstOrDefault(expense => expense.RequestId == retried) is { } booked)
        {
            return Task.FromResult(ExpenseSaveResult.Ok(Row(booked)));
        }

        // Cash leaves a drawer that belongs to a shift: money that leaves neither cannot be counted at closing.
        if (method == "CASH" && (DrawerId is null || OpenShiftId is null))
        {
            return Task.FromResult(ExpenseSaveResult.Fail("NO_OPEN_SHIFT",
                "No shift is open for this branch.", 409));
        }

        if (request.Id is not { } id)
        {
            var created = new Expense(Guid.NewGuid(), "EXP-2026-" + (Expenses.Count + 1).ToString("D4"),
                request.Description.Trim(), request.Amount, method, request.ExpenseDate ?? Today, request.CategoryId,
                method == "CASH" ? DrawerId : null, request.RequestId);
            Expenses.Add(created);
            Post(created, request.Amount, method, request.Description.Trim());
            return Task.FromResult(ExpenseSaveResult.Ok(Row(created)));
        }

        var existing = Expenses.FirstOrDefault(expense => expense.Id == id);
        if (existing is null)
        {
            return Task.FromResult(ExpenseSaveResult.Fail("NOT_FOUND",
                "No expense exists with this identifier.", 404));
        }

        // The version is the stored row's, not the caller's copy of it.
        if (request.RowVersion is { } version && version != existing.RowVersion)
        {
            return Task.FromResult(ExpenseSaveResult.Fail("STALE_ROW",
                "This expense changed since it was opened. Reload it and try again.", 409));
        }

        var wasCash = existing.Method == "CASH";
        var sameContainer = existing.ContainerId == (method == "CASH" ? DrawerId : null);
        var oldAmount = existing.Amount;
        var oldDescription = existing.Description;
        var oldMethod = existing.Method;

        existing.Description = request.Description.Trim();
        existing.Amount = request.Amount;
        existing.Method = method;
        existing.CategoryId = request.CategoryId;
        existing.ContainerId = method == "CASH" ? DrawerId : null;
        existing.ExpenseDate = request.ExpenseDate ?? existing.ExpenseDate;
        existing.RowVersion += 1;

        // The cash ledger is append-only: a correction posts the difference when the money stays in the same
        // drawer, and reverses the old movement and posts the new one when it moves.
        if (wasCash && sameContainer && method == "CASH")
        {
            var delta = oldAmount - request.Amount;
            if (delta != 0m)
            {
                Movements.Add(new Movement(existing.Id, delta, DrawerId!.Value));
            }
        }
        else
        {
            if (wasCash)
            {
                Movements.Add(new Movement(existing.Id, oldAmount, DrawerId ?? Guid.Empty));
            }

            if (method == "CASH")
            {
                Movements.Add(new Movement(existing.Id, -request.Amount, DrawerId!.Value));
            }
        }

        // The books move with the drawer: the old entry is reversed and the corrected one posted.
        var changed = oldAmount != request.Amount || oldMethod != method;
        if (changed)
        {
            // The reversal of "cost debited, money credited" is "money debited, cost credited".
            Journal.Add(new JournalEntry(existing.Id, wasCash ? CashAccount : BankAccount, oldAmount, 0m,
                "Reversal: " + oldDescription));
            Journal.Add(new JournalEntry(existing.Id, ExpenseAccount, 0m, oldAmount, "Reversal: " + oldDescription));
            Journal.Add(new JournalEntry(existing.Id, ExpenseAccount, request.Amount, 0m, existing.Description));
            Journal.Add(new JournalEntry(existing.Id, method == "CASH" ? CashAccount : BankAccount, 0m,
                request.Amount, existing.Description));
        }

        return Task.FromResult(ExpenseSaveResult.Ok(Row(existing)));
    }

    private void Post(Expense expense, decimal amount, string method, string description)
    {
        if (method == "CASH")
        {
            Movements.Add(new Movement(expense.Id, -amount, DrawerId!.Value));
        }

        Journal.Add(new JournalEntry(expense.Id, ExpenseAccount, amount, 0m, description));
        Journal.Add(new JournalEntry(expense.Id, method == "CASH" ? CashAccount : BankAccount, 0m, amount,
            description));
    }

    private static ExpenseSaved Row(Expense expense) =>
        new(expense.Id, expense.Number, expense.ExpenseDate, expense.CategoryId, "Cleaning", "نظافة",
            expense.Description, expense.Amount, expense.Method,
            expense.Method == "CASH" ? "Main drawer" : null, "tester", expense.Status, expense.RowVersion,
            expense.ContainerId, expense.Method == "CASH" ? Guid.NewGuid() : null);
}
