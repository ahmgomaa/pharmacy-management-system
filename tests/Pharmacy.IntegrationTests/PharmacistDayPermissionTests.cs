using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The pharmacist's role is the one that runs the day: the first-day guide has them taking in what the
/// supplier delivers and recording what leaves the drawer, and the Pharmacist role was refused at both - the
/// screens opened and the saves came back 403 "Missing required permission". A role that can open a screen and
/// never save on it cannot do the job the program gives it.
///
/// The grant is in the seeder, which adds the grants a role is missing on every run, so an installed program
/// picks it up on its next seed rather than needing a new role by hand.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class PharmacistDayPermissionTests(ApiFactory factory) : IClassFixture<ApiFactory>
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
    public async Task The_pharmacist_role_receives_goods_and_records_expenses()
    {
        await using var db = NewContext();

        var permissions = await db.Database.SqlQuery<string>($"""
            SELECT p.code AS "Value"
            FROM roles r
            JOIN role_permissions rp ON rp.role_id = r.id
            JOIN permissions p ON p.id = rp.permission_id
            WHERE r.name = 'Pharmacist'
            ORDER BY 1
            """).ToListAsync();

        // A database that has not been seeded says so rather than passing on an empty list.
        Assert.True(permissions.Count > 0, "The database has no Pharmacist role, so this cannot be proved here.");

        Assert.Contains("purchases.receive", permissions);
        Assert.Contains("finance.manage_expenses", permissions);

        // The four-eyes pair is untouched: the pharmacist still approves a count and still does not submit one.
        Assert.Contains("inventory.approve_adjustment", permissions);
        Assert.DoesNotContain("inventory.adjust", permissions);
    }
}
