using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The product dialog saving into the database in process. On an installed machine there is no server, so a
/// dialog that only writes through one saves nothing - and a product screen that cannot save is worse than a
/// missing field, because the pharmacist has no way to tell.
/// </summary>
public sealed class ProductGatewayTests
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

    private static ProductGateway Gateway(IApiClient apiClient, SessionContext session) =>
        new(apiClient, NewContext, session);

    /// <summary>A client that fails the test if the gateway reaches for the server at all.</summary>
    private sealed class ServerMustNotBeCalled : DemoApiClient
    {
        public override Task<ApiResult<ProductEditDto>> SaveProductAsync(ProductWrite product,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The product save went to the server, and there is no server here.");
    }

    [Fact]
    public async Task A_new_product_saves_into_the_database_without_asking_a_server()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await AdminIdAsync(db);
        var session = new SessionContext { UserId = userId, BranchId = branchId };

        var sku = "PG" + Guid.NewGuid().ToString("N")[..10];
        var gateway = Gateway(new ServerMustNotBeCalled(), session);

        var written = await gateway.SaveAsync(new ProductWrite(null, sku, "Saved in process", "محفوظ في البرنامج",
            null, "Tablet", 20, 45.50m, false, "NONE", true, 0), CancellationToken.None);

        Assert.True(written.IsSuccess, written.Error?.Message);
        Assert.NotNull(written.Value);
        Assert.Equal(sku, written.Value!.Sku);
        Assert.Equal(45.50m, written.Value.SellingPrice);

        // It is in the tables, with the units the till sells from: the pack and its piece.
        var stored = await db.Database.SqlQuery<string>($"""
            SELECT sku AS "Value" FROM medicines WHERE id = {written.Value.Id}
            """).SingleAsync();
        Assert.Equal(sku, stored);

        var units = await db.Database.SqlQuery<string>($"""
            SELECT unit_name_en AS "Value" FROM medicine_units WHERE medicine_id = {written.Value.Id}
            ORDER BY conversion_to_base
            """).ToListAsync();
        Assert.Contains("Piece", units);
        Assert.Contains("Box", units);
    }

    [Fact]
    public async Task The_minimum_stock_saves_with_the_product_and_comes_back_with_it()
    {
        // The shortage list stands on this number, and until now it could only be set in process with no
        // field on any screen: a level nothing can reach is a level that is never right.
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await AdminIdAsync(db);
        var session = new SessionContext { UserId = userId, BranchId = branchId };
        var sku = "PM" + Guid.NewGuid().ToString("N")[..10];
        var gateway = Gateway(new ServerMustNotBeCalled(), session);

        var created = await gateway.SaveAsync(new ProductWrite(null, sku, "Stocked item", "صنف مخزون", null, null, 10,
            25m, false, "NONE", true, 0, null, null, 15m), CancellationToken.None);
        Assert.True(created.IsSuccess, created.Error?.Message);
        Assert.Equal(15m, created.Value!.MinimumStock);

        var stored = await db.Database.SqlQuery<decimal>($"""
            SELECT minimum_stock AS "Value" FROM medicines WHERE id = {created.Value.Id}
            """).SingleAsync();
        Assert.Equal(15m, stored);

        // Editing it down to zero is a real change and saves too, on the version the dialog was opened with.
        var lowered = await gateway.SaveAsync(new ProductWrite(created.Value.Id, sku, "Stocked item", "صنف مخزون",
            null, null, 10, 25m, false, "NONE", true, created.Value.RowVersion, null, null, 0m), CancellationToken.None);
        Assert.True(lowered.IsSuccess, lowered.Error?.Message);
        Assert.Equal(0m, lowered.Value!.MinimumStock);
    }

    [Fact]
    public async Task The_same_code_twice_is_refused_by_the_database_and_not_written()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await AdminIdAsync(db);
        var session = new SessionContext { UserId = userId, BranchId = branchId };
        var sku = "PD" + Guid.NewGuid().ToString("N")[..10];
        var gateway = Gateway(new ServerMustNotBeCalled(), session);

        var first = await gateway.SaveAsync(new ProductWrite(null, sku, "First", "أول", null, null, 1, 10m,
            false, "NONE", true, 0), CancellationToken.None);
        Assert.True(first.IsSuccess, first.Error?.Message);

        var second = await gateway.SaveAsync(new ProductWrite(null, sku, "Second", "ثاني", null, null, 1, 10m,
            false, "NONE", true, 0), CancellationToken.None);
        Assert.False(second.IsSuccess);
        Assert.Equal("DUPLICATE_SKU", second.Error?.Code);

        var count = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM medicines WHERE sku = {sku}
            """).SingleAsync();
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task A_dialog_holding_an_old_row_version_is_refused_rather_than_overwriting()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);
        var userId = await AdminIdAsync(db);
        var session = new SessionContext { UserId = userId, BranchId = branchId };
        var sku = "PV" + Guid.NewGuid().ToString("N")[..10];
        var gateway = Gateway(new ServerMustNotBeCalled(), session);

        var created = await gateway.SaveAsync(new ProductWrite(null, sku, "Versioned", "بنسخة", null, null, 1, 10m,
            false, "NONE", true, 0), CancellationToken.None);
        Assert.True(created.IsSuccess, created.Error?.Message);
        var opened = created.Value!;

        // Someone else saved it in the meantime.
        var firstSave = await gateway.SaveAsync(new ProductWrite(opened.Id, sku, "Versioned", "بنسخة", null, null, 1,
            10m, false, "NONE", true, opened.RowVersion), CancellationToken.None);
        Assert.True(firstSave.IsSuccess, firstSave.Error?.Message);

        // The dialog still holds the version it was opened with, so its save is refused and nothing changes.
        var stale = await gateway.SaveAsync(new ProductWrite(opened.Id, sku, "Overwritten", "متجاوز", null, null, 1,
            10m, false, "NONE", true, opened.RowVersion), CancellationToken.None);
        Assert.False(stale.IsSuccess);
        Assert.Equal("ROW_VERSION_CONFLICT", stale.Error?.Code);

        var name = await db.Database.SqlQuery<string>($"""
            SELECT name_en AS "Value" FROM medicines WHERE id = {opened.Id}
            """).SingleAsync();
        Assert.Equal("Versioned", name);
    }
}
