using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The products list, read from the terminal's own database. It is the first screen after sign-in, so it is the
/// read that must not need a server: sold minus returned, per day, with the shelf beside it.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class CatalogueConsumptionTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    [Fact]
    public async Task The_list_reads_from_the_database_and_finds_an_item_by_its_name_or_code()
    {
        await using var db = NewContext();
        var repository = new EfCatalogueRepository(db);

        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY name_en LIMIT 1").SingleAsync();

        var tag = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var sku = "CONS-" + tag;
        var taxCode = "CT" + tag;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ({taxCode}, 'Consumption tax', 'ضريبة', 0.14, DATE '2020-01-01')
            """);
        var taxRateId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM tax_rates WHERE tax_code = {taxCode}").SingleAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            VALUES ({sku}, {"Consumption item " + tag}, 'صنف', 1, 20, {taxRateId})
            """);
        var productId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM medicines WHERE sku = {sku}").SingleAsync();

        // Nothing sold yet: the item is in the list with zeroes and it is found by its code.
        var byCode = await repository.GetConsumptionAsync(branchId, tag, 200, CancellationToken.None);
        var row = Assert.Single(byCode, item => item.ProductId == productId);
        Assert.Equal(0m, row.Units30);
        Assert.Equal(0m, row.Units90);
        Assert.Equal(0m, row.OnHand);

        // And by its name, which is how a pharmacist looks for it.
        var byName = await repository.GetConsumptionAsync(branchId, "Consumption item " + tag, 200, CancellationToken.None);
        Assert.Contains(byName, item => item.ProductId == productId);
    }
}
