using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// A customer is a credit account, so creating one is a permission and not a form: customers.manage, asked of
/// the roles table at the write. The screen hides the button, which refuses nobody - a caller that reaches the
/// repository still has to hold it.
///
/// One identity, both sides: refused first, the grant written on that same account, then the same save lands.
/// The count that proves the refusal wrote nothing is read from the customers table, not from the result.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class CustomerManagePermissionTests
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    [Fact]
    public async Task Saving_a_customer_needs_customers_manage_and_lands_once_the_grant_is_written()
    {
        var name = "Refused customer " + Guid.NewGuid().ToString("N")[..8];

        await using var db = NewContext();
        var userId = await NewUserAsync(db);
        var repository = new EfCustomerWriteRepository(db);

        try
        {
            var refused = await repository.SaveAsync(
                new CustomerSaveRequest(null, null, name, null, null, 0, true, null), userId);

            Assert.False(refused.Success);
            Assert.Equal(403, refused.StatusCode);
            Assert.Equal("FORBIDDEN", refused.ErrorCode);
            Assert.Contains("customers.manage", refused.ErrorMessage);

            // Nothing landed: counted in the table, not read off the refusal.
            Assert.Equal(0, await CountAsync(db, name));

            await PermissionGrants.GrantAsync(db, userId, "customers.manage");

            var saved = await repository.SaveAsync(
                new CustomerSaveRequest(null, null, name, null, null, 0, true, null), userId);

            Assert.True(saved.Success, saved.ErrorMessage);
            Assert.NotNull(saved.Customer);
            Assert.Equal(1, await CountAsync(db, name));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("DELETE FROM customers WHERE full_name = {0}", name);
            await CleanUpAsync(userId);
        }
    }

    private static Task<int> CountAsync(PmsDbContext db, string name) =>
        db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM customers WHERE full_name = {name}")
            .SingleAsync();

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"customer-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Customer user', TRUE)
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
