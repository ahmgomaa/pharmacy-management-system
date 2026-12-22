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
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY name_en LIMIT 1")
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
    public async Task A_scanned_code_resolves_to_its_item_and_an_unknown_one_does_not()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var repository = new EfSaleRepository(db);

        var barcode = await db.Database.SqlQuery<string>(
            $"SELECT barcode AS \"Value\" FROM medicine_barcodes ORDER BY is_primary DESC LIMIT 1").FirstAsync();

        var found = await repository.GetByBarcodeAsync(barcode, branchId);
        Assert.NotNull(found);

        var missing = await repository.GetByBarcodeAsync("0000000000000", branchId);
        Assert.Null(missing);
    }

    [Fact]
    public async Task The_batches_behind_a_line_are_the_ones_with_stock_at_this_branch()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var repository = new EfSaleRepository(db);

        var withStock = await db.Database.SqlQuery<Guid>($"""
            SELECT b.medicine_id AS "Value"
            FROM batches b JOIN stock_balances sb ON sb.batch_id = b.id
            WHERE sb.branch_id = {branchId} AND sb.on_hand <> 0
            LIMIT 1
            """).FirstAsync();

        var batches = await repository.GetBatchesAsync(withStock, branchId);
        Assert.NotEmpty(batches);
        Assert.All(batches, batch => Assert.True(batch.OnHand > 0));
        Assert.All(batches, batch => Assert.Equal(withStock, batch.ProductId));
    }
}
