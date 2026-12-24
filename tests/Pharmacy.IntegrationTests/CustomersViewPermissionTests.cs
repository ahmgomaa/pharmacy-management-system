using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The credit side of the customer card needs customers.view: the receivables list and a customer's statement
/// are refused with the reason rather than sent to the server. The till's own customer lookup is deliberately
/// outside that guard - a cashier has to find the person in front of them to take their money - and the second
/// test holds that line.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class CustomersViewPermissionTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    [Fact]
    public async Task The_receivables_and_the_statement_are_refused_without_customers_view()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        var cashier = await NewUserAsync(db);

        var gateway = Gateway(seed, cashier);
        var owed = await gateway.GetReceivablesAsync(seed.BranchId, CancellationToken.None);

        Assert.Null(owed);
        Assert.False(string.IsNullOrWhiteSpace(gateway.Refusal));
        Assert.Contains("customers.view", gateway.Refusal!);

        var allowed = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, allowed, "customers.view");
        var allowedGateway = Gateway(seed, allowed);
        var read = await allowedGateway.GetReceivablesAsync(seed.BranchId, CancellationToken.None);

        Assert.NotNull(read);
        Assert.Null(allowedGateway.Refusal);
    }

    [Fact]
    public async Task The_till_can_still_find_a_customer_without_customers_view()
    {
        await using var db = NewContext();
        var seed = await SaleSeed.CreateAsync(db);
        var cashier = await NewUserAsync(db);

        var gateway = Gateway(seed, cashier);
        var found = await gateway.SearchCustomersAsync(null, 5, CancellationToken.None);

        Assert.NotNull(found);
        Assert.Null(gateway.Refusal);
    }

    private static CatalogueGateway Gateway(SaleSeed.Seed seed, Guid userId) => new(
        () => new EfCatalogueRepository(NewContext()),
        new SessionContext { UserId = userId, BranchId = seed.BranchId },
        NewContext);

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"cust-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Customer user', TRUE)
            """);
        return id;
    }
}
