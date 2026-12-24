using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The basic data screens ask the roles table before they read: the six lists - companies, categories, shelves,
/// doctors, couriers and payment accounts - are the lists every other screen picks from, so a user without
/// basicdata.view sees nothing rather than an empty screen that looks like a database with no data in it.
///
/// One identity, both sides: refused first, the grant written on that same account, then the read answers. The
/// count compared against is read from the database, so a screen that answered with a short list would fail
/// here as loudly as one that answered with nothing.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class BasicDataPermissionTests
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    [Fact]
    public async Task The_basic_data_lists_need_basicdata_view_and_answer_once_the_grant_is_written()
    {
        await using var db = NewContext();
        var userId = await NewUserAsync(db);
        var gateway = new InProcessBasicDataGateway(NewContext, new SessionContext { UserId = userId });

        try
        {
            var refused = await gateway.GetCompaniesAsync(null, CancellationToken.None);
            Assert.False(refused.IsSuccess);
            Assert.Equal("NOT_ALLOWED", refused.Error?.Code);
            Assert.Contains("basicdata.view", refused.Error?.Message);

            var categories = await gateway.GetCategoriesAsync(null, CancellationToken.None);
            Assert.False(categories.IsSuccess);
            Assert.Contains("basicdata.view", categories.Error?.Message);

            // What the database holds, counted there rather than read off the answer.
            var companies = await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM companies").SingleAsync();
            var categoriesInDatabase = await db.Database
                .SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM categories").SingleAsync();
            Assert.True(companies > 0, "The seeded database carries no companies, so this test proves nothing.");
            Assert.True(categoriesInDatabase > 0, "The seeded database carries no categories.");

            await PermissionGrants.GrantAsync(db, userId, "basicdata.view");

            var read = await gateway.GetCompaniesAsync(null, CancellationToken.None);
            Assert.True(read.IsSuccess, read.Error?.Message);
            Assert.Equal(Math.Min(200, companies), read.Value!.Count);

            var readCategories = await gateway.GetCategoriesAsync(null, CancellationToken.None);
            Assert.True(readCategories.IsSuccess, readCategories.Error?.Message);
            Assert.Equal(Math.Min(200, categoriesInDatabase), readCategories.Value!.Count);
        }
        finally
        {
            await CleanUpAsync(userId);
        }
    }

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"basicdata-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Basic data user', TRUE)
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
