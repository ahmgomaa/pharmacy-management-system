using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Import;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The import is the one action that can create hundreds of products at once, so it asks the permission the API's
/// controller carried before it writes a single row - and it asks it on the preview too, so a pharmacist who
/// cannot import is told before the file is parsed rather than after.
///
/// The counts here are read from the database, not from the batch's own counters: a refusal that still wrote
/// rows would report zero either way.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class ItemImportPermissionTests
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static readonly List<string> Header =
    [
        "trade_name_en", "product_id", "primary_barcode", "company", "category", "price"
    ];

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    private static List<ImportRow> Rows(string prefix, int count) =>
        Enumerable.Range(1, count).Select(number => new ImportRow(Header,
            [$"{prefix} item {number}", $"{prefix}-{number:D5}", $"{prefix}-BC-{number:D5}", $"{prefix} company",
                $"{prefix} category", "12.50"],
            number + 1)).ToList();

    private static async Task<Guid> NewUserAsync(PmsDbContext db)
    {
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users (id, username, password_hash, full_name, is_active)
            VALUES ({id}, {"imp-" + Guid.NewGuid().ToString("N")[..8]}, 'x', 'Import user', TRUE)
            """);
        return id;
    }

    private static async Task<Guid> AdminIdAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM users WHERE username = 'admin' LIMIT 1")
            .FirstAsync();

    private static async Task<Guid> BranchIdAsync(PmsDbContext db) =>
        await db.Database.SqlQuery<Guid>(
                $"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1")
            .FirstAsync();

    private static Task<int> CountAsync(PmsDbContext db, string prefix) =>
        db.Database.SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM medicines WHERE sku LIKE {0}", prefix + "-%")
            .SingleAsync();

    private static async Task CleanUpAsync(string prefix)
    {
        await using var db = NewContext();
        foreach (var statement in new[]
                 {
                     "DELETE FROM medicine_barcodes WHERE medicine_id IN (SELECT id FROM medicines WHERE sku LIKE {0})",
                     "DELETE FROM medicine_units WHERE medicine_id IN (SELECT id FROM medicines WHERE sku LIKE {0})",
                     "DELETE FROM medicines WHERE sku LIKE {0}"
                 })
        {
            await db.Database.ExecuteSqlRawAsync(statement, prefix + "-%");
        }
    }

    private static string NewPrefix(string stem) =>
        stem + new string(Guid.NewGuid().ToString("N").Where(char.IsLetter).Take(8).ToArray()).ToUpperInvariant();

    [Fact]
    public async Task A_user_without_medicines_create_imports_nothing_at_all()
    {
        var prefix = NewPrefix("IMPP");
        var rows = Rows(prefix, 25);

        try
        {
            await using var db = NewContext();
            var branchId = await BranchIdAsync(db);
            var userId = await NewUserAsync(db);

            var batch = await new EfItemImportWriter(db).WriteBatchAsync(rows, 0, rows.Count,
                ItemClassifier.BarcodeStore, branchId, userId);

            Assert.Equal("NOT_ALLOWED", batch.ErrorCode);
            Assert.Equal(0, batch.Added);
            Assert.Equal(0, batch.Processed);
            Assert.False(batch.HasMore);

            // The counters say nothing was written; the database says the same.
            Assert.Equal(0, await CountAsync(db, prefix));
        }
        finally
        {
            await CleanUpAsync(prefix);
        }
    }

    [Fact]
    public async Task The_preview_refuses_a_user_who_cannot_import_before_it_parses_the_file()
    {
        var prefix = NewPrefix("IMPQ");
        var path = Path.Combine(Path.GetTempPath(), prefix + ".csv");

        try
        {
            await using (var db = NewContext())
            {
                var userId = await NewUserAsync(db);
                await File.WriteAllLinesAsync(path, new[]
                {
                    string.Join(',', Header),
                    $"{prefix} item 1,{prefix}-00001,{prefix}-BC-00001,{prefix} company,{prefix} category,12.50"
                });

                var gateway = new LocalItemImportGateway(NewContext,
                    new SessionContext { UserId = userId, BranchId = await BranchIdAsync(db) });

                var refused = await gateway.PreviewAsync(path, ItemClassifier.BarcodeStore, CancellationToken.None);

                Assert.False(refused.IsSuccess);
                Assert.Equal("NOT_ALLOWED", refused.Error?.Code);
                Assert.Contains("medicines.create", refused.Error?.Message);
            }

            // The same file for an account that holds the permission reads normally.
            await using (var db = NewContext())
            {
                var adminId = await AdminIdAsync(db);
                var gateway = new LocalItemImportGateway(NewContext,
                    new SessionContext { UserId = adminId, BranchId = await BranchIdAsync(db) });

                var allowed = await gateway.PreviewAsync(path, ItemClassifier.BarcodeStore, CancellationToken.None);

                Assert.True(allowed.IsSuccess, allowed.Error?.Message);
                Assert.Equal(1, allowed.Value!.TotalRows);
            }
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            await CleanUpAsync(prefix);
        }
    }
}
