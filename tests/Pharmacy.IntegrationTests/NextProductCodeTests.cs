using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The next item code the New product editor opens with, read straight from the catalogue. A fresh
/// install has no items at all, which is the case that has to answer MED-0001 rather than nothing.
/// </summary>
public sealed class NextProductCodeTests
{
    private static PmsDbContext Context()
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
            ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(connectionString).Options;
        return new PmsDbContext(options);
    }

    [Fact]
    public async Task The_code_follows_the_highest_number_in_the_catalogue_not_the_last_row()
    {
        await using var db = Context();
        var repository = new EfCatalogueRepository(db);

        var high = 9000 + Random.Shared.Next(1, 900);
        await db.Database.ExecuteSqlRawAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, tax_rate_id, selling_price)
            SELECT 'MED-{high}', 'Out of order item', 'x', (SELECT id FROM tax_rates ORDER BY tax_code LIMIT 1), 10
            WHERE NOT EXISTS (SELECT 1 FROM medicines WHERE sku = 'MED-{high}')
            """);

        var afterHigh = await repository.NextProductCodeAsync(CancellationToken.None);
        Assert.Equal("MED-" + (HighestSuffix(await SkusAsync(db)) + 1).ToString("D4", System.Globalization.CultureInfo.InvariantCulture), afterHigh);

        // A lower code inserted afterwards must not become the answer: the catalogue's highest number decides.
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO medicines (sku, name_en, name_ar, tax_rate_id, selling_price)
            SELECT 'MED-0005', 'Lower item', 'x', (SELECT id FROM tax_rates ORDER BY tax_code LIMIT 1), 10
            WHERE NOT EXISTS (SELECT 1 FROM medicines WHERE sku = 'MED-0005')
            """);

        var afterLow = await repository.NextProductCodeAsync(CancellationToken.None);
        Assert.Equal(afterHigh, afterLow);
    }

    private static async Task<List<string>> SkusAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<string>($"""SELECT sku AS "Value" FROM medicines WHERE sku LIKE 'MED-%'""").ToListAsync();

    /// <summary>Read the numbers the slow, obvious way, so the repository's answer is checked independently.</summary>
    private static int HighestSuffix(IEnumerable<string> skus) =>
        skus.Select(sku => int.TryParse(new string(sku.Where(char.IsDigit).ToArray()), out var number) ? number : 0)
            .DefaultIfEmpty(0)
            .Max();

    [Fact]
    public async Task An_empty_catalogue_answers_the_first_code()
    {
        await using var db = Context();
        var repository = new EfCatalogueRepository(db);

        // A prefix no item carries is the empty-catalogue case: no rows match, so the count starts at one.
        var code = await repository.NextCodeAsync("ZZZ-", CancellationToken.None);

        Assert.Equal("ZZZ-0001", code);
    }

    [Fact]
    public async Task The_catalogue_answers_one_past_its_highest_code()
    {
        await using var db = Context();
        var repository = new EfCatalogueRepository(db);

        var highest = await db.Database
            .SqlQuery<int>($"""SELECT COALESCE(MAX(NULLIF(regexp_replace(sku, '\D', '', 'g'), '')::int), 0) AS "Value" FROM medicines WHERE sku LIKE 'MED-%'""")
            .SingleAsync();
        var code = await repository.NextProductCodeAsync(CancellationToken.None);

        Assert.Equal("MED-" + (highest + 1).ToString("D4", System.Globalization.CultureInfo.InvariantCulture), code);
    }
}
