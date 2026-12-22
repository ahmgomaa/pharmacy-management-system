using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Import;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Skips at discovery, with the path it looked for, when the owner's file is not on this machine. His file is
/// his business data: it is never in the repository, so a machine without it skips rather than passing on a
/// file it never read.
/// </summary>
public sealed class OwnerFileFactAttribute : FactAttribute
{
    public OwnerFileFactAttribute()
    {
        if (!File.Exists(OwnerFileImportTests.FilePath))
        {
            Skip = $"The owner's item file is not on this machine (looked for {OwnerFileImportTests.FilePath}); "
                   + "set PMS_ITEM_FILE to run this against it.";
        }
    }
}

/// <summary>
/// The owner's own file, imported through the writer the screen uses, into a real database. This is the run
/// that matters: 38,728 rows, 38,727 of them landing, the esmopral row refused for its empty price, and the
/// import stopping after two batches and carrying on from where it stopped rather than starting again or
/// skipping a slice. The offset is asserted on every batch, because a wrong offset is the failure that looks
/// like success.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class OwnerFileImportTests
{
    internal static string FilePath =>
        Environment.GetEnvironmentVariable("PMS_ITEM_FILE")
        ?? "/downloads/DOC-20261222-WA0012.csv";

    private const int BatchSize = 2000;

    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    private static PmsDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(ConnectionString).Options;
        return new PmsDbContext(options);
    }

    [OwnerFileFact]
    public async Task His_file_lands_every_row_once_and_resumes_where_it_stopped()
    {
        var rows = LoadRows();
        Assert.Equal(38_728, rows.Count);

        // Start from a catalogue with no imported items, so a run that was killed mid-way cannot make the
        // next one look like a duplicate-heavy import.
        await CleanUpAsync();

        try
        {
            await using var first = NewContext();
            var writer = new EfItemImportWriter(first);

            // Two batches, then the program is closed, as a pharmacist switching the till off mid-import would.
            var from = 0;
            for (var batch = 0; batch < 2; batch++)
            {
                var result = await writer.WriteBatchAsync(rows, from, BatchSize, ItemClassifier.BarcodeStore);
                Assert.Equal(from, result.From);
                Assert.Equal(from + result.Processed, result.Next);
                Assert.Equal(BatchSize, result.Processed);
                Assert.True(result.HasMore);
                from = result.Next;
            }

            Assert.Equal(2 * BatchSize, from);
            var afterTwo = await CountItemsAsync(first);
            Assert.True(afterTwo > 3_900, $"only {afterTwo} items landed from the first {from} rows");

            // A fresh context, as a restarted program has: the import carries on from the offset the last
            // batch returned. If it restarted, the sku unique key would refuse every row it had already
            // written and the added count would collapse; if it skipped a slice, the total would come up short.
            await using var second = NewContext();
            var resumed = new EfItemImportWriter(second);
            // The rows already in from the first two batches count towards the total; only the offset and the
            // resumed batches are new work.
            var added = afterTwo;
            var failed = 0;
            var reasons = new List<string>();
            var skipped = 0;
            var trail = new List<string>();

            while (true)
            {
                var result = await resumed.WriteBatchAsync(rows, from, BatchSize, ItemClassifier.BarcodeStore);
                Assert.Equal(from, result.From);
                Assert.Equal(from + result.Processed, result.Next);
                Assert.True(result.Processed > 0, $"the import stopped advancing at row {from}");

                added += result.Added;
                failed += result.Failed;
                reasons.AddRange(result.Failures.Select(failure => $"{failure.RowNumber}: {failure.Reason}"));
                skipped += result.Skipped;
                if (trail.Count < 6) trail.Add($"{result.From}+{result.Processed} a{result.Added} s{result.Skipped} f{result.Failed}");
                from = result.Next;

                if (!result.HasMore)
                {
                    break;
                }
            }

            Assert.Equal(38_728, from);
            var grouped = reasons
                .Select(reason => reason[(reason.IndexOf(':') + 1)..].Trim())
                .GroupBy(reason => reason)
                .OrderByDescending(group => group.Count())
                .Take(8)
                .Select(group => $"{group.Count()} x {group.Key}");
            Assert.True(38_727 == added,
                $"added {added} rather than 38,727, skipped {skipped}; trail: {string.Join(" ; ", trail)}; failures grouped: {string.Join(" | ", grouped)}");
            Assert.True(1 == failed, $"failed {failed} rather than 1: {string.Join(" | ", reasons.Take(20))}");
            Assert.Equal(38_727, await CountItemsAsync(second));
        }
        finally
        {
            await CleanUpAsync();
        }
    }

    private static List<ImportRow> LoadRows()
    {
        using var reader = new StreamReader(File.OpenRead(FilePath));
        var cells = CsvReader.ReadAll(reader);
        var header = cells[0].Select(column => column.Trim().TrimStart('\uFEFF').ToLowerInvariant()).ToList();
        return cells.Skip(1).Select((row, index) => new ImportRow(header, row, index + 2)).ToList();
    }

    private static Task<int> CountItemsAsync(PmsDbContext db) => db.Database
        .SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM medicines WHERE data_source = 'owner_file'")
        .SingleAsync();

    private static async Task CleanUpAsync()
    {
        await using var db = NewContext();
        foreach (var statement in new[]
                 {
                     "DELETE FROM medicine_barcodes WHERE medicine_id IN (SELECT id FROM medicines WHERE data_source = 'owner_file')",
                     "DELETE FROM medicine_ingredients WHERE medicine_id IN (SELECT id FROM medicines WHERE data_source = 'owner_file')",
                     "DELETE FROM medicine_units WHERE medicine_id IN (SELECT id FROM medicines WHERE data_source = 'owner_file')",
                     "DELETE FROM medicines WHERE data_source = 'owner_file'"
                 })
        {
            await db.Database.ExecuteSqlRawAsync(statement);
        }
    }
}
