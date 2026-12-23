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
/// What this fake deliberately does not enforce: the customers.manage and finance.manage_payments permissions,
/// the branch scope, the drawer movement and shift state a cash payment writes, and the receipt number's
/// per-branch sequence. Those live in EfCustomerWriteRepository and are proved by the API's own tests.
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

    public Dictionary<Guid, Row> Customers { get; } = new();
    public List<LedgerLine> Ledger { get; } = new();
    public List<string> ReceiptNumbers { get; } = new();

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

        if (request.RowVersion is not null && request.RowVersion != row.RowVersion)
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

        row.Owes -= request.Amount;
        Ledger.Add(new LedgerLine(row.Id, 0m, request.Amount, row.Owes));
        var number = "RCP-BR-" + DateTime.UtcNow.Year + "-" + (ReceiptNumbers.Count + 1).ToString("D6");
        ReceiptNumbers.Add(number);

        return Task.FromResult(new CustomerReceiptResult(true, Guid.NewGuid(), number, row.Id, row.FullName,
            request.Amount, method, row.Owes + request.Amount, row.Owes, null));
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
