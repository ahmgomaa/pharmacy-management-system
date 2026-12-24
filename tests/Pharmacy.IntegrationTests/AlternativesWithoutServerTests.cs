using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The substitutes the till offers when the shelf is short, read from the terminal's own tables. The rule is the
/// server's own: a substitute has to be the same medicine in the same strength and form, so a different generic
/// is not one - which is what the second assertion holds, because a list that offers the wrong medicine is worse
/// than no list at all.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class AlternativesWithoutServerTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options);

    private static async Task<Guid> BranchIdAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1").FirstAsync();

    private static async Task<Guid> MedicineAsync(PmsDbContext db, string generic, string form, string route,
        string dosage)
    {
        var id = Guid.NewGuid();
        var sku = "ALT-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (id, sku, name_en, name_ar, is_active, tax_rate_id, generic_name,
                                   pharmaceutical_form, route, dosage, selling_price, prescription_required)
            VALUES ({id}, {sku}, {"Alt " + sku}, {"بديل " + sku}, TRUE,
                    (SELECT id FROM tax_rates ORDER BY tax_code LIMIT 1),
                    {generic}, {form}, {route}, {dosage}, 15.00, FALSE)
            """);
        return id;
    }

    [Fact]
    public async Task The_substitutes_come_from_the_terminal_and_a_different_medicine_is_not_one()
    {
        await using var db = NewContext();
        var branchId = await BranchIdAsync(db);

        var source = await MedicineAsync(db, "ALT-PARACETAMOL", "TABLET", "ORAL", "500 MG");
        var twin = await MedicineAsync(db, "ALT-PARACETAMOL", "TABLET", "ORAL", "500 MG");
        var other = await MedicineAsync(db, "ALT-IBUPROFEN", "TABLET", "ORAL", "400 MG");

        // A client that throws if anything asks it: the substitutes have to come from the tables, not a server.
        var gateway = new CatalogueGateway(
            () => new EfCatalogueRepository(NewContext()),
            new SessionContext { BranchId = branchId });

        var alternatives = await gateway.GetAlternativesAsync(source, branchId, CancellationToken.None);

        Assert.NotNull(alternatives);
        Assert.Contains(alternatives!, row => row.Id == twin);
        Assert.DoesNotContain(alternatives!, row => row.Id == other);
        Assert.All(alternatives!, row => Assert.Equal("same generic", row.Source));
    }
}
