using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The administration screen is where a pharmacy changes who may do what, so its two lists - the accounts and
/// the role catalogue - need users.manage. The screen is behind a menu, and a menu is not a permission: the store
/// asks the roles table, and this is the test that says the refusal is there rather than assumed.
///
/// One identity, both sides: refused with NOT_ALLOWED naming users.manage while the accounts table still holds
/// the account this test made, then the grant written on that same account and both lists answering.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class AdminUsersPermissionTests
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    [Fact]
    public async Task The_account_list_and_the_role_catalogue_need_users_manage_and_answer_once_it_is_granted()
    {
        var username = "admin-list-" + Guid.NewGuid().ToString("N")[..8];

        await using var db = NewContext();
        var userId = await NewUserAsync(db, username);
        var store = new SqlAdminStore(NewContext, new SessionContext { UserId = userId });

        try
        {
            var refused = await store.GetUsersAsync(null, 1, 50, CancellationToken.None);
            Assert.False(refused.IsSuccess);
            Assert.Equal(403, refused.StatusCode);
            Assert.Equal("NOT_ALLOWED", refused.Error?.Code);
            Assert.Contains("users.manage", refused.Error?.Message);

            var refusedRoles = await store.GetRolesAsync(CancellationToken.None);
            Assert.False(refusedRoles.IsSuccess);
            Assert.Contains("users.manage", refusedRoles.Error?.Message);

            // The accounts the database holds, counted there rather than read off the answer: the account this
            // test made has to be among them once the grant is written, or the list answered something else.
            var accounts = await db.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM users WHERE deleted_at IS NULL").SingleAsync();
            Assert.True(accounts > 0);

            await PermissionGrants.GrantAsync(db, userId, "users.manage");

            var read = await store.GetUsersAsync(null, 1, 50, CancellationToken.None);
            Assert.True(read.IsSuccess, read.Error?.Message);
            Assert.Equal(accounts, read.Value!.TotalCount);
            Assert.Contains(read.Value.Items, row => row.Username == username);

            var roles = await store.GetRolesAsync(CancellationToken.None);
            Assert.True(roles.IsSuccess, roles.Error?.Message);
            Assert.NotEmpty(roles.Value!.Roles);
        }
        finally
        {
            await CleanUpAsync(userId);
        }
    }

    private static async Task<Guid> NewUserAsync(PmsDbContext db, string username)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {username}, 'x', 'Account list user', TRUE)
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
