using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The lost-sale log the schema has always carried and nothing wrote. A request for an item the shelf did not
/// have is what tells the buyer to stock it, so the write is tested where it lands: a row with the branch, the
/// person who took the request and the name they typed, and a refusal for the account that holds no permission
/// to be at the till at all.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class LostSaleWriteTests
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    [Fact]
    public async Task A_request_the_shelf_could_not_fill_is_written_once_the_account_may_stand_at_the_till()
    {
        var name = "Missing item " + Guid.NewGuid().ToString("N")[..8];

        await using var db = NewContext();
        var branchId = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY name_en LIMIT 1")
            .SingleAsync();
        var userId = await NewUserAsync(db);
        var repository = new EfLostSaleWriteRepository(db);

        try
        {
            var refused = await repository.RecordAsync(new LostSaleWriteRequest(branchId, userId, name));

            Assert.False(refused.Success);
            Assert.Equal(403, refused.StatusCode);
            Assert.Equal("FORBIDDEN", refused.ErrorCode);

            // Nothing landed: counted in the table, not read off the refusal.
            Assert.Equal(0, await CountAsync(db, name));

            await PermissionGrants.GrantAsync(db, userId, "sales.create");

            var recorded = await repository.RecordAsync(new LostSaleWriteRequest(branchId, userId, name));

            Assert.True(recorded.Success, recorded.ErrorMessage);
            Assert.Equal(1, await CountAsync(db, name));

            // The row says who took the request and where: a demand with no branch or no person cannot be acted
            // on by anybody.
            var row = await db.Database.SqlQuery<RecordedRow>($"""
                SELECT requested_name AS "Name", requested_quantity AS "Quantity", status AS "Status",
                       recorded_by AS "RecordedBy", branch_id AS "BranchId"
                FROM lost_sales WHERE requested_name = {name}
                """).SingleAsync();
            Assert.Equal(name, row.Name);
            Assert.Equal(1m, row.Quantity);
            Assert.Equal("OPEN", row.Status);
            Assert.Equal(userId, row.RecordedBy);
            Assert.Equal(branchId, row.BranchId);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("DELETE FROM lost_sales WHERE requested_name = {0}", name);
            await CleanUpAsync(userId);
        }
    }

    [Fact]
    public async Task A_request_with_no_name_is_refused_rather_than_written_as_a_blank()
    {
        await using var db = NewContext();
        var branchId = await db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY name_en LIMIT 1")
            .SingleAsync();
        var userId = await NewUserAsync(db);

        try
        {
            await PermissionGrants.GrantAsync(db, userId, "sales.create");
            var repository = new EfLostSaleWriteRepository(db);

            var refused = await repository.RecordAsync(new LostSaleWriteRequest(branchId, userId, "   "));

            Assert.False(refused.Success);
            Assert.Equal("INVALID_REQUEST", refused.ErrorCode);
        }
        finally
        {
            await CleanUpAsync(userId);
        }
    }

    private sealed record RecordedRow(string Name, decimal Quantity, string Status, Guid RecordedBy, Guid BranchId);

    private static Task<int> CountAsync(PmsDbContext db, string name) =>
        db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM lost_sales WHERE requested_name = {name}")
            .SingleAsync();

    /// <summary>
    /// A user whose id sorts after every other one. SaleSeed grants the money permissions to the first user by
    /// id, so a test account that could sort first would take those grants and then be deleted along with them,
    /// leaving whichever test was handed that id holding nothing.
    /// </summary>
    private static Guid NewUserId() => new("ffffffff-ffff-ffff-ffff-" + Guid.NewGuid().ToString("N")[..12]);

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = NewUserId();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"lost-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Lost sale user', TRUE)
            """);
        return id;
    }

    private static async Task CleanUpAsync(Guid userId)
    {
        await using var db = NewContext();
        await db.Database.ExecuteSqlRawAsync("DELETE FROM user_roles WHERE user_id = {0}", userId);
        await db.Database.ExecuteSqlRawAsync("""
            DELETE FROM role_permissions WHERE role_id IN (
                SELECT id FROM roles WHERE name LIKE 'test-role-%'
                AND NOT EXISTS (SELECT 1 FROM user_roles ur WHERE ur.role_id = roles.id))
            """);
        await db.Database.ExecuteSqlRawAsync("""
            DELETE FROM roles WHERE name LIKE 'test-role-%'
            AND NOT EXISTS (SELECT 1 FROM user_roles ur WHERE ur.role_id = roles.id)
            """);
        await db.Database.ExecuteSqlRawAsync("DELETE FROM users WHERE id = {0}", userId);
    }
}
