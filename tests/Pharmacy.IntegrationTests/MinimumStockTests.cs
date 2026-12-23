using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The reorder point. Nothing in the program used to set it, so on a fresh database no item could ever be below
/// its minimum and the shortage list was empty by construction - correct, and useless. This sets one and proves
/// the shortage list sees it.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class MinimumStockTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task An_item_with_a_minimum_above_what_is_on_the_shelf_appears_in_the_shortage_list()
    {
        await using var db = NewContext();
        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY name_en LIMIT 1").SingleAsync();

        var keeperId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({keeperId}, {"keeper-" + Guid.NewGuid().ToString("N")[..6]}, 'x', 'Stock Keeper', TRUE)
            """);
        await PermissionGrants.GrantAsync(db, keeperId, "medicines.view");

        var sku = "MIN-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
            SELECT {sku}, 'Minimum stock item', 'صنف حد أدنى', 1, 9, (SELECT id FROM tax_rates ORDER BY effective_from DESC LIMIT 1)
            """);
        var productId = await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM medicines WHERE sku = {sku}")
            .SingleAsync();

        var catalogue = new EfCatalogueRepository(db);
        var reorder = new EfPurchaseOrderReadRepository(db);

        // Nothing on the shelf and no minimum: the shortage list is right to say nothing.
        Assert.DoesNotContain(await reorder.ListReorderSuggestionsAsync(branchId, sku, 50), row => row.ProductId == productId);

        // An account without medicines.edit cannot set it, so the number cannot be moved by whoever is passing.
        var refused = await catalogue.SetMinimumStockAsync(productId, 5m, keeperId);
        Assert.False(refused.Success);
        Assert.Equal("FORBIDDEN", refused.ErrorCode);

        var stored = await db.Database.SqlQuery<decimal>($"""
            SELECT minimum_stock AS "Value" FROM medicines WHERE id = {productId}
            """).SingleAsync();
        Assert.Equal(0m, stored);

        // A holder of medicines.edit sets a minimum above the shelf, and the item is short from then on.
        var editorId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({editorId}, {"editor-" + Guid.NewGuid().ToString("N")[..6]}, 'x', 'Item Editor', TRUE)
            """);
        await PermissionGrants.GrantAsync(db, editorId, "medicines.edit");

        var saved = await catalogue.SetMinimumStockAsync(productId, 5m, editorId);
        Assert.True(saved.Success, saved.ErrorMessage);
        Assert.Equal(5m, saved.MinimumStock);
        Assert.True(saved.RowVersion > 0);

        var shortItems = await reorder.ListReorderSuggestionsAsync(branchId, sku, 50);
        var row = Assert.Single(shortItems, suggestion => suggestion.ProductId == productId);
        Assert.Equal(5m, row.MinimumStock);
        Assert.Equal(0m, row.Available);
    }
}
