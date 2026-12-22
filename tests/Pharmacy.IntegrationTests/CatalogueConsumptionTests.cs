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
    public async Task The_customer_directory_reads_from_the_database_and_finds_a_customer_by_name_or_phone()
    {
        await using var db = NewContext();
        var repository = new EfCatalogueRepository(db);

        var tag = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var customerId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO customers (id, customer_code, full_name, phone, credit_limit)
            VALUES ({customerId}, {"CUS-" + tag}, {"Directory customer " + tag}, {"0100" + tag}, 250)
            """);

        var byName = await repository.SearchCustomersAsync("Directory customer " + tag, 200, CancellationToken.None);
        var found = Assert.Single(byName);
        Assert.Equal(customerId, found.Id);
        Assert.Equal(250m, found.CreditLimit);
        Assert.True(found.IsActive);

        var byPhone = await repository.SearchCustomersAsync("0100" + tag, 200, CancellationToken.None);
        Assert.Contains(byPhone, row => row.Id == customerId);
    }

    [Fact]
    public async Task The_editor_opens_a_product_and_its_batches_from_the_database()
    {
        await using var db = NewContext();
        var repository = new EfCatalogueRepository(db);

        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1").SingleAsync();
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var sku = "EDIT-" + tag;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ({"ET" + tag}, 'Edit tax', 'ضريبة', 0.14, DATE '2020-01-01')
            """);
        var taxRateId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM tax_rates WHERE tax_code = {"ET" + tag}").SingleAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id, prescription_required)
            VALUES ({sku}, {"Editor item " + tag}, 'صنف', 12, 48, {taxRateId}, TRUE)
            """);
        var productId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM medicines WHERE sku = {sku}").SingleAsync();

        var batchId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO batches (id, medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
            VALUES ({batchId}, {productId}, {"B-EDIT-" + tag}, DATE '2031-05-01', 'DAY', 20, 'ACTIVE')
            """);
        // The shelf row and the movement that put it there go together: a balance with no movement is the
        // drift the reconciliation reports, and a test must not create it.
        var seededBy = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM users ORDER BY id LIMIT 1").SingleAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand) VALUES ({branchId}, {batchId}, 7)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                         reference_id, reason, created_by)
            VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', 7, 'TEST', {batchId}, 'test opening', {seededBy})
            """);

        var product = await repository.GetProductAsync(productId, CancellationToken.None);
        Assert.NotNull(product);
        Assert.Equal(sku, product!.Sku);
        Assert.Equal(12, product.UnitsPerPack);
        Assert.True(product.RequiresRx);
        Assert.Equal(48m, product.SellingPrice);

        var batches = await repository.GetBatchesAsync(productId, branchId, CancellationToken.None);
        var batch = Assert.Single(batches);
        Assert.Equal(7m, batch.OnHand);
        Assert.Equal(20m, batch.UnitCost);
        Assert.Equal("ACTIVE", batch.Status);
    }

    [Fact]
    public async Task The_list_reads_from_the_database_and_finds_an_item_by_its_name_or_code()
    {
        await using var db = NewContext();
        var repository = new EfCatalogueRepository(db);

        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1").SingleAsync();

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
