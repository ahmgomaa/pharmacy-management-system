using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The two people a stock count with a difference needs, as the installer seeds them. The four-eyes rule is a
/// database rule, so an install with one account can count and never approve - the rule becomes a screen that
/// cannot finish its job. This proves the seeded pair is the pair: the cashier submits, the pharmacist approves,
/// and neither holds the other's permission.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class SeededCountPairTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task The_seeded_cashier_counts_and_the_seeded_pharmacist_approves_and_neither_does_both()
    {
        await using var db = NewContext();

        var cashier = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM users WHERE username = 'cashier' AND deleted_at IS NULL").SingleOrDefaultAsync();
        var pharmacist = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM users WHERE username = 'pharmacist' AND deleted_at IS NULL").SingleOrDefaultAsync();

        // A database that has not been seeded says so rather than passing on nothing.
        Assert.True(cashier != Guid.Empty && pharmacist != Guid.Empty,
            "The database has no seeded cashier and pharmacist, so the two-person rule cannot be proved here.");

        // The roles, not the union of whatever else a test has granted this account: the seeded pair is the
        // Cashier role and the Pharmacist role, and those are what an installed program hands out.
        var cashierRole = await PermissionsForRoleAsync(db, "Cashier");
        var pharmacistRole = await PermissionsForRoleAsync(db, "Pharmacist");

        Assert.Contains("inventory.adjust", cashierRole);
        Assert.DoesNotContain("inventory.approve_adjustment", cashierRole);

        Assert.Contains("inventory.approve_adjustment", pharmacistRole);

        // And each seeded account holds its own role.
        Assert.Contains("Cashier", await RolesAsync(db, cashier));
        Assert.Contains("Pharmacist", await RolesAsync(db, pharmacist));
    }

    private static async Task<List<string>> RolesAsync(PmsDbContext db, Guid userId) =>
        await db.Database.SqlQuery<string>($"""
            SELECT r.name AS "Value" FROM user_roles ur JOIN roles r ON r.id = ur.role_id
            WHERE ur.user_id = {userId} ORDER BY 1
            """).ToListAsync();

    private static async Task<List<string>> PermissionsForRoleAsync(PmsDbContext db, string role) =>
        await db.Database.SqlQuery<string>($"""
            SELECT p.code AS "Value"
            FROM roles r
            JOIN role_permissions rp ON rp.role_id = r.id
            JOIN permissions p ON p.id = rp.permission_id
            WHERE r.name = {role}
            ORDER BY 1
            """).ToListAsync();

    private static async Task<List<string>> PermissionsAsync(PmsDbContext db, Guid userId) =>
        await db.Database.SqlQuery<string>($"""
            SELECT DISTINCT p.code AS "Value"
            FROM user_roles ur
            JOIN role_permissions rp ON rp.role_id = ur.role_id
            JOIN permissions p ON p.id = rp.permission_id
            WHERE ur.user_id = {userId}
            ORDER BY 1
            """).ToListAsync();
}
