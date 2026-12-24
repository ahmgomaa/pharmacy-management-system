using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The products editor's two permissions, proved against the roles table rather than assumed: a new item needs
/// medicines.create and an edit needs medicines.edit, and a user holding one is refused the other. The second
/// half matters as much as the first - a guard that also refuses the pharmacist is worse than the gap it closes.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class ProductSavePermissionTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    private static ProductWrite Item(Guid? id, string sku) =>
        new(id, sku, "Permission item", "صنف صلاحية", null, null, 1, 25m, false, "NONE", true, 0);

    [Fact]
    public async Task A_new_item_needs_medicines_create_and_an_edit_needs_medicines_edit()
    {
        await using var db = NewContext();
        var branchId = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY name_en LIMIT 1").FirstAsync();
        var sku = "PRM-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

        // A user who may edit but not create: the new item is refused, and nothing is written.
        var editor = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, editor, "medicines.edit");
        var editorGateway = new ProductGateway(new DemoApiClient(), NewContext,
            new SessionContext { UserId = editor, BranchId = branchId });

        var refusedCreate = await editorGateway.SaveAsync(Item(null, sku), CancellationToken.None);

        Assert.False(refusedCreate.IsSuccess);
        Assert.Equal("FORBIDDEN", refusedCreate.Error?.Code);
        Assert.Contains("medicines.create", refusedCreate.Error!.Message);
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM medicines WHERE sku = {sku}
            """).SingleAsync());

        // Granted create, the same item goes in.
        await PermissionGrants.GrantAsync(db, editor, "medicines.create");
        var created = await editorGateway.SaveAsync(Item(null, sku), CancellationToken.None);

        Assert.True(created.IsSuccess, created.Error?.Message);
        var productId = created.Value!.Id;

        // A second user who may create but not edit: their edit of that item is refused.
        var creator = await NewUserAsync(db);
        await PermissionGrants.GrantAsync(db, creator, "medicines.create");
        var creatorGateway = new ProductGateway(new DemoApiClient(), NewContext,
            new SessionContext { UserId = creator, BranchId = branchId });

        var refusedEdit = await creatorGateway.SaveAsync(Item(productId, sku), CancellationToken.None);

        Assert.False(refusedEdit.IsSuccess);
        Assert.Equal("FORBIDDEN", refusedEdit.Error?.Code);
        Assert.Contains("medicines.edit", refusedEdit.Error!.Message);
    }

    /// <summary>A user of the test's own, with no grants until the test gives them.</summary>
    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"product-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Product user', TRUE)
            """);
        return id;
    }
}
