using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Gives a test user a permission the way the program gives one: through a role. A test that skips this is
/// testing a user who holds nothing, which is exactly the case the guard has to refuse.
/// </summary>
internal static class PermissionGrants
{
    public static async Task GrantAsync(PmsDbContext db, Guid userId, params string[] permissions)
    {
        var roleName = "test-role-" + Guid.NewGuid().ToString("N")[..8];
        var roleId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO roles (id, name, description, is_read_only) VALUES ({roleId}, {roleName}, 'test role', TRUE)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO user_roles (user_id, role_id) VALUES ({userId}, {roleId})
            """);
        foreach (var permission in permissions)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO role_permissions (role_id, permission_id)
                SELECT {roleId}, id FROM permissions WHERE code = {permission}
                """);
        }
    }

    /// <summary>The permission set the caller holds, read back the same way the guard reads it.</summary>
    public static Task<bool> HasAsync(PmsDbContext db, Guid userId, string permission) =>
        InProcessPermissions.HasAsync(db, userId, permission);
}
