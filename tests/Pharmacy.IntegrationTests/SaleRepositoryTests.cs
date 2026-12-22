using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The till's own reads, called in process with no server between the screen and the database:
/// the shift it works under, the catalogue it searches, a scanned code and the batches behind a line.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class SaleRepositoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    private static async Task<Guid> AdminIdAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM users WHERE username = 'admin' LIMIT 1")
            .FirstAsync();

    [Fact]
    public async Task A_shift_opens_and_is_found_again_without_a_server()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await AdminIdAsync(db);
        var repository = new EfSaleRepository(db);

        var current = await repository.GetCurrentShiftAsync(branchId, null);
        var opened = current ?? await repository.OpenShiftAsync(branchId, userId, 0m, null);

        Assert.NotEqual(Guid.Empty, opened.Id);
        Assert.Equal("OPEN", opened.Status);

        var again = await repository.GetCurrentShiftAsync(branchId, opened.RegisterId);
        Assert.NotNull(again);
        Assert.Equal(opened.Id, again!.Id);
    }

    [Fact]
    public async Task Searching_the_catalogue_reads_the_items_and_the_branch_stock()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var repository = new EfSaleRepository(db);

        var all = await repository.SearchAsync(null, branchId, 5);
        Assert.NotEmpty(all);

        var first = all[0];
        Assert.False(string.IsNullOrWhiteSpace(first.Sku));
        Assert.True(first.OnHand >= 0);

        var byName = await repository.SearchAsync(first.NameEn[..Math.Min(4, first.NameEn.Length)], branchId, 20);
        Assert.Contains(byName, item => item.ProductId == first.ProductId);
    }

    [Fact]
    public async Task A_scanned_code_resolves_to_every_item_that_carries_it()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var repository = new EfSaleRepository(db);

        // Two real items on one code, which is what a supplier's own barcode does when it puts the same
        // number on two pack sizes. Both must come back, because the till decides between them.
        var barcode = "299" + Guid.NewGuid().ToString("N")[..10];
        var first = await InsertMedicineAsync(db, "SHARED-A");
        var second = await InsertMedicineAsync(db, "SHARED-B");
        foreach (var productId in new[] { first, second })
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_barcodes (id, medicine_id, barcode, barcode_type, source, is_primary)
                VALUES ({Guid.NewGuid()}, {productId}, {barcode}, 'EAN13', 'TEST', TRUE)
                """);
        }

        var matches = await repository.GetByBarcodeMatchesAsync(barcode, branchId);
        Assert.Equal(2, matches.Count);
        Assert.Contains(matches, item => item.ProductId == first);
        Assert.Contains(matches, item => item.ProductId == second);

        Assert.Empty(await repository.GetByBarcodeMatchesAsync("0000000000000", branchId));
    }

    private static async Task<Guid> InsertMedicineAsync(PmsDbContext db, string prefix)
    {
        var sku = prefix + "-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var taxCode = "T" + Guid.NewGuid().ToString("N")[..7].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ({taxCode}, 'Test rate', 'ضريبة اختبار', 0.14, DATE '2020-01-01')
            """);
        var taxRateId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM tax_rates WHERE tax_code = {taxCode}").SingleAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            VALUES ({sku}, {sku}, {sku}, 20, 50, {taxRateId})
            """);
        return await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM medicines WHERE sku = {sku}").SingleAsync();
    }

    [Fact]
    public async Task The_batches_behind_a_line_are_the_ones_with_stock_at_this_branch()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var repository = new EfSaleRepository(db);

        // Its own item with its own batch on the shelf, because a freshly seeded database may hold no
        // stock at all and this test is about which batches a line may sell from, not about the seeder.
        var withStock = await InsertMedicineAsync(db, "BATCHED");
        var batchId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO batches (id, medicine_id, batch_number, expiration_date, expiry_precision,
                                 effective_unit_cost, status)
            VALUES ({batchId}, {withStock}, 'TEST-BATCH', DATE '2030-01-01', 'DAY', 5, 'ACTIVE')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved)
            VALUES ({branchId}, {batchId}, 7, 0)
            """);

        // The balance needs its movement, or the reconciliation step reports drift this fixture created.
        var userId = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM users ORDER BY id LIMIT 1").SingleAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, reference_type,
                                         reference_id, created_by)
            VALUES ({branchId}, {batchId}, 'OPENING_BALANCE', 7, 'TEST', {batchId}, {userId})
            """);

        var batches = await repository.GetBatchesAsync(withStock, branchId);
        Assert.NotEmpty(batches);
        Assert.All(batches, batch => Assert.True(batch.OnHand > 0));
        Assert.All(batches, batch => Assert.Equal(withStock, batch.ProductId));
    }
}
