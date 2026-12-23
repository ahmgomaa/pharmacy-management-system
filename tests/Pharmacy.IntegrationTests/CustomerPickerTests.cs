using Pharmacy.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Sales;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The till naming a customer with no server. The name box was free text that set no customer at all, so a
/// credit sale was refused for a customer the cashier could see written on the screen.
/// </summary>
public sealed class CustomerPickerTests
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    private static async Task<Guid> BranchIdAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1")
            .FirstAsync();

    private static async Task<(Guid Id, string Name)> CustomerAsync(PmsDbContext db, decimal creditLimit)
    {
        var id = Guid.NewGuid();
        var code = "C" + Guid.NewGuid().ToString("N")[..10];
        // The whole code: a four-character prefix collided with an earlier run's customer and the search
        // returned two, which is a flaky test rather than a broken till.
        var name = "Picker Customer " + code;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO customers (id, customer_code, full_name, phone, credit_limit, is_active)
            VALUES ({id}, {code}, {name}, '0100000000', {creditLimit}, TRUE)
            """);
        return (id, name);
    }

    [Fact]
    public async Task The_till_finds_the_customer_in_its_own_database_and_puts_them_on_the_sale()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var (customerId, name) = await CustomerAsync(db, 250m);

        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { BranchId = branchId };
        var catalogue = new CatalogueGateway(
            () => new EfCatalogueRepository(NewContext()), session);
        var picker = new CustomerPickerViewModel(new ServerMustNotBeCalled(), loc, catalogue);
        var sale = new SaleViewModel(new ServerMustNotBeCalled(), loc, "Cashier");
        sale.AttachCustomerPicker(picker);

        picker.SearchText = name;
        await picker.SearchAsync();
        sale.CustomerMatchesChanged();

        var found = Assert.Single(picker.Rows);
        Assert.Equal(customerId, found.Id);
        Assert.True(sale.HasCustomerMatches);

        // The pick is what puts the customer on the sale: without it a credit sale is refused for having no
        // customer, which is exactly what a free-text box produced.
        Assert.True(sale.ApplyPickedCustomer(found));
        Assert.Equal(customerId, sale.CustomerId);
        Assert.Equal(name, sale.CustomerName);
        Assert.Equal(name, sale.CustomerLabel);
    }

    [Fact]
    public async Task The_credit_left_comes_from_the_terminal_ledger_when_a_customer_is_picked()
    {
        // A credit sale is refused at the counter when the till cannot work out the credit left, so the balance
        // has to come from the terminal's own ledger and not from a server that is not there.
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var (customerId, name) = await CustomerAsync(db, 500m);

        // What they owe: one credit invoice, and a part payment against it.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO customer_ledger (customer_id, branch_id, document_type, document_id, debit, credit, balance_after)
            VALUES ({customerId}, {branchId}, 'SALE', {Guid.NewGuid()}, 500, 0, 500),
                   ({customerId}, {branchId}, 'PAYMENT', {Guid.NewGuid()}, 0, 120, 380)
            """);

        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { BranchId = branchId };
        var catalogue = new CatalogueGateway(() => new EfCatalogueRepository(NewContext()), session);
        var picker = new CustomerPickerViewModel(new ServerMustNotBeCalled(), loc, catalogue);
        var sale = new SaleViewModel(new ServerMustNotBeCalled(), loc, "Cashier");
        sale.AttachCatalogue(catalogue);
        sale.AttachCustomerPicker(picker);

        picker.SearchText = name;
        await picker.SearchAsync();
        var found = Assert.Single(picker.Rows);
        Assert.True(sale.ApplyPickedCustomer(found));

        // ApplyCustomer kicks the balance read off without awaiting it; give it the moment it needs.
        for (var attempt = 0; attempt < 50 && sale.CreditAvailable is null or 500m; attempt++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(120m, sale.CreditAvailable);
    }

    [Fact]
    public async Task A_search_that_matches_nobody_leaves_the_sale_on_a_walk_in()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { BranchId = branchId };
        var catalogue = new CatalogueGateway(() => new EfCatalogueRepository(NewContext()), session);
        var picker = new CustomerPickerViewModel(new ServerMustNotBeCalled(), loc, catalogue);
        var sale = new SaleViewModel(new ServerMustNotBeCalled(), loc, "Cashier");
        sale.AttachCustomerPicker(picker);

        picker.SearchText = "Nobody With This Name " + Guid.NewGuid().ToString("N")[..8];
        await picker.SearchAsync();

        Assert.Empty(picker.Rows);
        Assert.False(sale.HasCustomerMatches);
        Assert.Null(sale.CustomerId);
        Assert.False(sale.ApplyPickedCustomer(null));
    }

    [Fact]
    public async Task A_customer_in_credit_owes_nothing_and_keeps_the_whole_limit()
    {
        // The receivables screen shows no balance for a customer who has paid ahead, and the till has to say the
        // same thing: one arithmetic decides what a customer owes, so an overpayment cannot hand the counter
        // more credit than the limit.
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var (customerId, name) = await CustomerAsync(db, 300m);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO customer_ledger (customer_id, branch_id, document_type, document_id, debit, credit, balance_after)
            VALUES ({customerId}, {branchId}, 'SALE', {Guid.NewGuid()}, 100, 0, 100),
                   ({customerId}, {branchId}, 'PAYMENT', {Guid.NewGuid()}, 0, 250, 0)
            """);

        var loc = new Loc();
        loc.SetLanguage(false);
        var session = new SessionContext { BranchId = branchId };
        var catalogue = new CatalogueGateway(() => new EfCatalogueRepository(NewContext()), session);
        var picker = new CustomerPickerViewModel(new ServerMustNotBeCalled(), loc, catalogue);
        var sale = new SaleViewModel(new ServerMustNotBeCalled(), loc, "Cashier");
        sale.AttachCatalogue(catalogue);
        sale.AttachCustomerPicker(picker);

        picker.SearchText = name;
        await picker.SearchAsync();
        Assert.True(sale.ApplyPickedCustomer(Assert.Single(picker.Rows)));

        for (var attempt = 0; attempt < 50 && sale.CreditAvailable is null; attempt++)
        {
            await Task.Delay(20);
        }

        // The receivables screen's own answer for this customer, read the way the screen reads it.
        var ledger = await new EfCatalogueRepository(NewContext()).GetCustomerLedgerAsync(customerId);
        var screenBalance = ReceivablesCalculator.Compute(ledger, DateTimeOffset.Now).Sum(x => x.Balance);
        Assert.Equal(0m, screenBalance);
        Assert.Equal(300m, sale.CreditAvailable);
    }

    /// <summary>A client that fails the test if the till reaches for a server that is not there.</summary>
    private sealed class ServerMustNotBeCalled : DemoApiClient
    {
        public override Task<ApiResult<IReadOnlyList<CustomerDto>>> GetCustomersAsync(string? query,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The customer search went to the server, and there is no server here.");
    }
}
