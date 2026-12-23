using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Customers;
using Pharmacy.Desktop.Core.Modules.Receivables;

namespace Pharmacy.UnitTests;

/// <summary>
/// The customers screen with no server behind it: the editor's save and the receipt against one fake that
/// carries the rules the Ef implementation carries - a code issued once, a row version that means what it says,
/// and a payment that cannot exceed what the customer owes.
///
/// It carries the receipt's own guards: a retry carrying the id of an attempt already written answers with that
/// receipt instead of taking the money twice, cash needs an open shift, and the drawer movement is written.
///
/// What this fake deliberately does not enforce: the customers.manage and finance.manage_payments permissions,
/// the receipt number's per-branch sequence, and the database's unique index over a receipt's shape. Those live
/// in EfCustomerWriteRepository and the migration; a fake that pretended to have them would pass while the real
/// guard was gone.
/// </summary>
public sealed class CustomerWithoutServerTests
{
    private static (CustomerEditViewModel Editor, FakeCustomers Store) Editor(string name = "New Customer",
        decimal creditLimit = 0m, CustomerDto? existing = null, FakeCustomers? store = null)
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var client = new DemoApiClient();
        var session = new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() };
        store ??= new FakeCustomers();
        var gateway = new CustomerGateway(client, () => store, session);
        var editor = new CustomerEditViewModel(client, loc, existing, null, gateway) { Name = name, CreditLimit = creditLimit };
        return (editor, store);
    }

    [Fact]
    public async Task A_new_customer_is_saved_into_the_terminal_and_gets_the_next_code()
    {
        var (editor, store) = Editor("Mona Adel");

        Assert.True(await editor.SaveAsync(), editor.StatusMessage);

        var saved = Assert.Single(store.Customers.Values);
        Assert.Equal("Mona Adel", saved.FullName);
        Assert.Equal("CUS-00001", saved.CustomerCode);
        Assert.Equal(1, saved.RowVersion);
    }

    [Fact]
    public async Task A_code_that_is_already_used_is_refused_rather_than_issued_twice()
    {
        var (editor, store) = Editor("Second Mona");
        store.Seed("CUS-00001", "First Mona");
        editor.Code = "CUS-00001";

        Assert.False(await editor.SaveAsync());

        Assert.Single(store.Customers);
        Assert.Contains("already used", editor.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_edit_only_lands_on_the_row_version_it_was_loaded_from()
    {
        var store = new FakeCustomers();
        var seeded = store.Seed("CUS-00001", "Mona Adel");
        var loaded = new CustomerDto(seeded.Id, seeded.CustomerCode, seeded.FullName, null, null, 0m, true,
            seeded.RowVersion);

        // Somebody else saved the row between this screen's load and its save.
        store.SaveDirect(seeded.Id, "Mona Adel Hassan");

        var (editor, _) = Editor(existing: loaded, store: store);
        editor.Name = "Mona A. Hassan";

        Assert.False(await editor.SaveAsync());
        Assert.Equal("Mona Adel Hassan", store.Customers[seeded.Id].FullName);
    }

    [Fact]
    public async Task An_edit_that_matches_the_row_version_is_written_and_bumps_it()
    {
        var store = new FakeCustomers();
        var seeded = store.Seed("CUS-00001", "Mona Adel");
        var loaded = new CustomerDto(seeded.Id, seeded.CustomerCode, seeded.FullName, null, null, 0m, true,
            seeded.RowVersion);

        var (editor, _) = Editor(existing: loaded, store: store);
        editor.Name = "Mona Adel Hassan";
        editor.Phone = "01001234567";

        Assert.True(await editor.SaveAsync(), editor.StatusMessage);

        var written = store.Customers[seeded.Id];
        Assert.Equal("Mona Adel Hassan", written.FullName);
        Assert.Equal("01001234567", written.Phone);
        Assert.Equal(loaded.RowVersion + 1, written.RowVersion);
    }

    [Fact]
    public async Task A_receipt_is_written_into_the_customers_ledger_and_reduces_what_they_owe()
    {
        var (_, store) = Editor();
        var customer = store.Seed("CUS-00001", "Mona Adel", owes: 320m);
        var loc = new Loc();
        loc.SetLanguage(false);
        var gateway = new CustomerGateway(new DemoApiClient(), () => store,
            new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() });
        var row = new ReceivableRow(new ReceivableRowDto(customer.Id, "CUS-00001", "Mona Adel", null, 320m, 500m,
            180m, false, DateTimeOffset.Now.AddDays(-20), 20, 320m, 0m, 0m, 0m), loc);
        var payment = new CustomerPaymentViewModel(new DemoApiClient(), loc, row, gateway) { Amount = 120m };

        Assert.True(await payment.SaveAsync(), payment.StatusMessage);

        Assert.Equal(200m, store.Customers[customer.Id].Owes);
        Assert.Single(store.Ledger);
        Assert.Equal(120m, store.Ledger[0].Credit);
        Assert.StartsWith("RCP-", store.LastReceiptNumber);
    }

    [Fact]
    public async Task A_payment_larger_than_the_debt_is_refused_and_writes_nothing()
    {
        var (_, store) = Editor();
        var customer = store.Seed("CUS-00001", "Mona Adel", owes: 50m);
        var loc = new Loc();
        loc.SetLanguage(false);
        var gateway = new CustomerGateway(new DemoApiClient(), () => store,
            new SessionContext { UserId = Guid.NewGuid(), BranchId = Guid.NewGuid() });
        var row = new ReceivableRow(new ReceivableRowDto(customer.Id, "CUS-00001", "Mona Adel", null, 50m, 500m,
            450m, false, DateTimeOffset.Now.AddDays(-3), 3, 50m, 0m, 0m, 0m), loc);
        var payment = new CustomerPaymentViewModel(new DemoApiClient(), loc, row, gateway) { Amount = 60m };

        Assert.False(await payment.SaveAsync());

        Assert.Empty(store.Ledger);
        Assert.Equal(50m, store.Customers[customer.Id].Owes);
    }

    /// <summary>
    /// A press whose answer was lost is pressed again. The same request id must answer with the receipt already
    /// written, not take the money twice and double the drawer.
    /// </summary>
    [Fact]
    public async Task A_retry_with_the_same_request_id_returns_the_receipt_already_written()
    {
        var store = new FakeCustomers();
        var customer = store.Seed("CUS-00001", "Mona Adel", owes: 320m);
        var requestId = Guid.NewGuid();

        var first = await store.TakePaymentAsync(new CustomerReceiptRequest(customer.Id, 100m, "CASH",
            Guid.NewGuid(), Guid.NewGuid(), RequestId: requestId));
        var retry = await store.TakePaymentAsync(new CustomerReceiptRequest(customer.Id, 100m, "CASH",
            Guid.NewGuid(), Guid.NewGuid(), RequestId: requestId));

        Assert.True(first.Success, first.ErrorMessage);
        Assert.True(retry.Success, retry.ErrorMessage);
        Assert.Equal(first.PaymentId, retry.PaymentId);
        Assert.Equal(first.PaymentNumber, retry.PaymentNumber);
        Assert.Single(store.Ledger);
        Assert.Single(store.Drawer);
        Assert.Equal(220m, store.Customers[customer.Id].Owes);
    }

    /// <summary>
    /// The guard that only fires on a real duplicate. A customer paying the same amount twice in one shift, with
    /// no reference on either, is ordinary - a balance paid in two goes, two partial payments - and both must
    /// post. A unique index over the receipt's shape refused the second one, so it is gone: the request id
    /// carries the retry, and this test keeps the shape guard from coming back as a convenience.
    /// </summary>
    [Fact]
    public async Task Two_identical_payments_with_no_reference_in_one_shift_both_post()
    {
        var store = new FakeCustomers();
        var customer = store.Seed("CUS-00001", "Mona Adel", owes: 400m);

        var first = await store.TakePaymentAsync(new CustomerReceiptRequest(customer.Id, 100m, "CASH",
            Guid.NewGuid(), Guid.NewGuid(), RequestId: Guid.NewGuid()));
        var second = await store.TakePaymentAsync(new CustomerReceiptRequest(customer.Id, 100m, "CASH",
            Guid.NewGuid(), Guid.NewGuid(), RequestId: Guid.NewGuid()));

        Assert.True(first.Success, first.ErrorMessage);
        Assert.True(second.Success, second.ErrorMessage);
        Assert.NotEqual(first.PaymentId, second.PaymentId);
        Assert.NotEqual(first.PaymentNumber, second.PaymentNumber);
        Assert.Equal(2, store.Ledger.Count);
        Assert.Equal(2, store.Drawer.Count);
        Assert.Equal(200m, store.Customers[customer.Id].Owes);
    }

    [Fact]
    public async Task A_cash_receipt_with_no_open_shift_is_refused_and_writes_nothing()
    {
        var store = new FakeCustomers { OpenShiftId = null };
        var customer = store.Seed("CUS-00001", "Mona Adel", owes: 320m);

        var result = await store.TakePaymentAsync(new CustomerReceiptRequest(customer.Id, 100m, "CASH",
            Guid.NewGuid(), Guid.NewGuid()));

        Assert.False(result.Success);
        Assert.Equal("NO_OPEN_SHIFT", result.ErrorCode);
        Assert.Empty(store.Ledger);
        Assert.Empty(store.Drawer);
        Assert.Equal(320m, store.Customers[customer.Id].Owes);
    }

    [Fact]
    public async Task A_cash_receipt_puts_the_money_in_the_open_shifts_drawer()
    {
        var store = new FakeCustomers();
        var shift = store.OpenShiftId!.Value;
        var customer = store.Seed("CUS-00001", "Mona Adel", owes: 320m);

        var result = await store.TakePaymentAsync(new CustomerReceiptRequest(customer.Id, 100m, "CASH",
            Guid.NewGuid(), Guid.NewGuid()));

        Assert.True(result.Success, result.ErrorMessage);
        var movement = Assert.Single(store.Drawer);
        Assert.Equal(shift, movement.ShiftId);
        Assert.Equal(100m, movement.Amount);
        Assert.Equal(result.PaymentNumber, movement.Reference);
    }

    [Fact]
    public async Task A_receipt_with_no_user_or_branch_is_refused_the_way_the_controller_refused_it()
    {
        var store = new FakeCustomers();
        var customer = store.Seed("CUS-00001", "Mona Adel", owes: 320m);

        var result = await store.TakePaymentAsync(new CustomerReceiptRequest(customer.Id, 100m, "CASH",
            Guid.Empty, Guid.Empty));

        Assert.False(result.Success);
        Assert.Equal("NOT_ALLOWED", result.ErrorCode);
        Assert.Equal(401, result.StatusCode);
        Assert.Empty(store.Ledger);
    }

    /// <summary>
    /// The rule the till learned the hard way: a terminal with no database does not post to a server instead.
    /// The screen says nothing was saved, rather than a customer landing where this shop cannot read it.
    /// </summary>
    [Fact]
    public async Task A_terminal_with_no_database_refuses_the_save_rather_than_posting_it()
    {
        var loc = new Loc();
        loc.SetLanguage(false);
        var editor = new CustomerEditViewModel(new DemoApiClient(), loc) { Name = "No Database" };

        Assert.False(await editor.SaveAsync());
        Assert.Contains("no database", editor.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// One fake for the customers screen's writes, over one set of customer rows and one ledger. It refuses what
/// the Ef implementation refuses: a duplicate code, a save against a stale row version, a payment larger than
/// the debt, a payment on an account that owes nothing, and an amount that is not positive.
/// </summary>
public sealed class FakeCustomers : ICustomerWriteRepository
{
    public sealed class Row(Guid id, string code, string name)
    {
        public Guid Id { get; } = id;
        public string CustomerCode { get; } = code;
        public string FullName { get; set; } = name;
        public string? Phone { get; set; }
        public string? Address { get; set; }
        public decimal CreditLimit { get; set; }
        public bool IsActive { get; set; } = true;
        public bool IsBlacklisted { get; set; }
        public int RowVersion { get; set; } = 1;
        public decimal Owes { get; set; }
    }

    public sealed record LedgerLine(Guid CustomerId, decimal Debit, decimal Credit, decimal BalanceAfter);

    public sealed record DrawerMovement(Guid ShiftId, decimal Amount, string Reference);

    public Dictionary<Guid, Row> Customers { get; } = new();
    public List<LedgerLine> Ledger { get; } = new();
    public List<string> ReceiptNumbers { get; } = new();
    public List<DrawerMovement> Drawer { get; } = new();

    /// <summary>The shift a cash receipt is written into; null means nobody has opened one.</summary>
    public Guid? OpenShiftId { get; set; } = Guid.NewGuid();

    /// <summary>The receipts already written, by request id, so a retry answers with the first one.</summary>
    private readonly Dictionary<Guid, CustomerReceiptResult> _byRequest = new();

    public string LastReceiptNumber => ReceiptNumbers.Count == 0 ? string.Empty : ReceiptNumbers[^1];

    public Row Seed(string code, string name, decimal owes = 0m, decimal creditLimit = 500m, Guid? id = null)
    {
        var row = new Row(id ?? Guid.NewGuid(), code, name) { Owes = owes, CreditLimit = creditLimit };
        Customers[row.Id] = row;
        return row;
    }

    /// <summary>A save that bypasses the row-version check, standing in for another till's save.</summary>
    public void SaveDirect(Guid id, string name)
    {
        Customers[id].FullName = name;
        Customers[id].RowVersion += 1;
    }

    public Task<CustomerSaveResult> SaveAsync(CustomerSaveRequest request, Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.FullName))
        {
            return Task.FromResult(CustomerSaveResult.Fail("INVALID_REQUEST", "A customer needs a name.", 400));
        }

        if (request.CreditLimit < 0)
        {
            return Task.FromResult(CustomerSaveResult.Fail("INVALID_REQUEST",
                "The credit limit cannot be negative.", 400));
        }

        return request.Id is { } id ? Update(id, request) : Create(request);
    }

    private Task<CustomerSaveResult> Create(CustomerSaveRequest request)
    {
        var code = string.IsNullOrWhiteSpace(request.CustomerCode) ? NextCode() : request.CustomerCode.Trim();
        if (Customers.Values.Any(row => row.CustomerCode == code))
        {
            return Task.FromResult(CustomerSaveResult.Fail("DUPLICATE_CODE",
                "That customer code is already used.", 409));
        }

        var row = new Row(Guid.NewGuid(), code, request.FullName.Trim())
        {
            Phone = request.Phone,
            Address = request.Address,
            CreditLimit = request.CreditLimit,
            IsActive = request.IsActive ?? true
        };
        Customers[row.Id] = row;
        return Task.FromResult(CustomerSaveResult.Ok(Snapshot(row)));
    }

    private Task<CustomerSaveResult> Update(Guid id, CustomerSaveRequest request)
    {
        if (!Customers.TryGetValue(id, out var row))
        {
            return Task.FromResult(CustomerSaveResult.Fail("NOT_FOUND",
                "No customer exists with this identifier.", 404));
        }

        // The version is read from the stored row, the way the UPDATE's WHERE clause reads it. A fake that
        // trusted the version it was handed would stay green if the real UPDATE lost its guard.
        var storedVersion = Customers[id].RowVersion;
        if (request.RowVersion is not null && request.RowVersion != storedVersion)
        {
            return Task.FromResult(CustomerSaveResult.Fail("ROW_VERSION_CONFLICT",
                "The customer changed since it was loaded.", 409));
        }

        row.FullName = request.FullName.Trim();
        row.Phone = request.Phone;
        row.Address = request.Address;
        row.CreditLimit = request.CreditLimit;
        row.IsActive = request.IsActive ?? row.IsActive;
        row.RowVersion += 1;
        return Task.FromResult(CustomerSaveResult.Ok(Snapshot(row)));
    }

    public Task<CustomerReceiptResult> TakePaymentAsync(CustomerReceiptRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.UserId == Guid.Empty || request.BranchId == Guid.Empty)
        {
            return Task.FromResult(CustomerReceiptResult.Fail("NOT_ALLOWED",
                "A signed-in user and a branch are required.", 401));
        }

        // A retry carrying the id of an attempt already written answers with that receipt rather than writing
        // a second payment, ledger line and drawer movement.
        if (request.RequestId is { } requestId && _byRequest.TryGetValue(requestId, out var already))
        {
            return Task.FromResult(already);
        }

        if (request.Amount <= 0m)
        {
            return Task.FromResult(CustomerReceiptResult.Fail("INVALID_REQUEST",
                "The amount must be greater than zero.", 400));
        }

        var method = (request.Method ?? "CASH").Trim().ToUpperInvariant();
        if (method is not ("CASH" or "INSTAPAY" or "WALLET"))
        {
            return Task.FromResult(CustomerReceiptResult.Fail("INVALID_REQUEST",
                "The method must be CASH, INSTAPAY or WALLET.", 400));
        }

        if (!Customers.TryGetValue(request.CustomerId, out var row))
        {
            return Task.FromResult(CustomerReceiptResult.Fail("NOT_FOUND",
                "No customer exists with this identifier.", 404));
        }

        if (row.Owes <= 0m)
        {
            return Task.FromResult(CustomerReceiptResult.Fail("NOTHING_OUTSTANDING",
                "This customer owes nothing.", 409));
        }

        if (request.Amount > row.Owes)
        {
            return Task.FromResult(CustomerReceiptResult.Fail("AMOUNT_EXCEEDS_BALANCE",
                $"The customer owes {row.Owes:0.00}; the payment is larger than that.", 409));
        }

        // Cash goes into a drawer, and a drawer belongs to an open shift: without one the money has nowhere to
        // be counted at closing, so the receipt is refused rather than written into nothing.
        if (method == "CASH" && OpenShiftId is null)
        {
            return Task.FromResult(CustomerReceiptResult.Fail("NO_OPEN_SHIFT",
                "No shift is open for this branch.", 409));
        }

        row.Owes -= request.Amount;
        Ledger.Add(new LedgerLine(row.Id, 0m, request.Amount, row.Owes));
        var number = "RCP-BR-" + DateTime.UtcNow.Year + "-" + (ReceiptNumbers.Count + 1).ToString("D6");
        ReceiptNumbers.Add(number);

        if (method == "CASH" && OpenShiftId is { } shiftId)
        {
            Drawer.Add(new DrawerMovement(shiftId, request.Amount, number));
        }

        var receipt = new CustomerReceiptResult(true, Guid.NewGuid(), number, row.Id, row.FullName,
            request.Amount, method, row.Owes + request.Amount, row.Owes,
            method == "CASH" ? OpenShiftId : null);

        if (request.RequestId is { } id)
        {
            _byRequest[id] = receipt;
        }

        return Task.FromResult(receipt);
    }

    private string NextCode()
    {
        var highest = Customers.Values
            .Select(row => row.CustomerCode)
            .Where(code => code.StartsWith("CUS-", StringComparison.Ordinal)
                           && int.TryParse(code[4..], out _))
            .Select(code => int.Parse(code[4..]))
            .DefaultIfEmpty(0)
            .Max();
        return "CUS-" + (highest + 1).ToString("D5");
    }

    private static CustomerSaved Snapshot(Row row) =>
        new(row.Id, row.CustomerCode, row.FullName, row.Phone, row.Address, row.CreditLimit, row.IsActive,
            row.RowVersion, row.IsBlacklisted);
}
