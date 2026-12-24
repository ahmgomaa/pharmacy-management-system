using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Import;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The item import driven through the writer's own loop, the way the screen drives it. A thousand rows in
/// batches of a hundred must land once each and leave the offset at the end of the file, and a row that throws
/// must be rolled back on its own savepoint without costing the batch or the offset. The offset is the part
/// that failed silently: the counter it was computed from held the rows before the window as well, so every
/// resume started at twice its own offset and the rows in between were never read.
/// </summary>
[Collection(ShiftCollection.Name)]
public sealed class ItemImportWriterTests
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

    /// <summary>
    /// A row whose name carries no digit: the pack size is read from a count in the name, so a numbered name
    /// would quietly give every item a box and the unit count would stop meaning what this test checks.
    /// </summary>
    private static ImportRow Row(string prefix, int number, string? sku = null, string? name = null,
        string? barcode = null) =>
        new(Header,
            [
                name ?? $"{prefix} item {Letters(number)}",
                sku ?? $"{prefix}-{number:D5}",
                barcode ?? $"{prefix}-BC-{number:D5}",
                $"{prefix} company",
                $"{prefix} category",
                "12.50"
            ],
            number + 1);

    private static string Letters(int number)
    {
        var letters = string.Empty;
        while (number > 0)
        {
            var remainder = (number - 1) % 26;
            letters = (char)('A' + remainder) + letters;
            number = (number - 1) / 26;
        }

        return letters;
    }

    [Fact]
    public async Task A_thousand_rows_in_batches_of_a_hundred_land_once_each_and_the_last_offset_is_the_file()
    {
        var prefix = NewPrefix("IMPW");
        var rows = Enumerable.Range(1, 1000).Select(number => Row(prefix, number)).ToList();

        try
        {
            await using var db = NewContext();
            var writer = new EfItemImportWriter(db);

            var from = 0;
            var batches = 0;
            while (true)
            {
                var batch = await writer.WriteBatchAsync(rows, from, 100, ItemClassifier.BarcodeStore);

                Assert.Equal(from, batch.From);
                Assert.Equal(Math.Min(100, rows.Count - from), batch.Processed);
                Assert.Equal(from + batch.Processed, batch.Next);
                Assert.Equal(0, batch.Failed);
                Assert.Equal(batch.Processed, batch.Added);

                from = batch.Next;
                batches++;
                Assert.True(batches <= 10, $"the loop did not advance past {from}");
                if (!batch.HasMore)
                {
                    break;
                }
            }

            // Ten batches, the offset at the end of the file, and every row present exactly once: the sku is
            // unique, so the count is the number of rows that landed and a gap shows up as a short count.
            Assert.Equal(10, batches);
            Assert.Equal(1000, from);
            Assert.Equal(1000, await ScalarAsync(db,
                "SELECT count(*)::int AS \"Value\" FROM medicines WHERE sku LIKE {0}", prefix + "-%"));
            Assert.Equal(1000, await ScalarAsync(db, """
                SELECT count(*)::int AS "Value" FROM medicine_units u JOIN medicines m ON m.id = u.medicine_id
                WHERE m.sku LIKE {0}
                """, prefix + "-%"));
        }
        finally
        {
            await CleanUpAsync(prefix);
        }
    }

    /// <summary>
    /// The failure that would quietly cost the pharmacy its catalogue: the same file imported twice. The writer
    /// loads what is already there before it writes, so the second run has to recognise every row as present -
    /// nothing added, nothing doubled, and the item count unchanged.
    /// </summary>
    [Fact]
    public async Task The_same_file_imported_twice_adds_nothing_the_second_time()
    {
        var prefix = NewPrefix("IMPD");
        var rows = Enumerable.Range(1, 40).Select(number => Row(prefix, number)).ToList();

        try
        {
            await using var db = NewContext();
            var writer = new EfItemImportWriter(db);

            var first = await writer.WriteBatchAsync(rows, 0, rows.Count, ItemClassifier.BarcodeStore);
            Assert.Equal(rows.Count, first.Added);
            Assert.Equal(0, first.Failed);

            var afterFirst = await ScalarAsync(db,
                "SELECT count(*)::int AS \"Value\" FROM medicines WHERE sku LIKE {0}", prefix + "-%");
            var unitsAfterFirst = await ScalarAsync(db, """
                SELECT count(*)::int AS "Value" FROM medicine_units u JOIN medicines m ON m.id = u.medicine_id
                WHERE m.sku LIKE {0}
                """, prefix + "-%");
            Assert.Equal(rows.Count, afterFirst);

            var second = await writer.WriteBatchAsync(rows, 0, rows.Count, ItemClassifier.BarcodeStore);

            Assert.Equal(0, second.Added);
            Assert.Equal(rows.Count, second.Skipped);
            Assert.Equal(0, second.Failed);
            Assert.Equal(afterFirst, await ScalarAsync(db,
                "SELECT count(*)::int AS \"Value\" FROM medicines WHERE sku LIKE {0}", prefix + "-%"));
            Assert.Equal(unitsAfterFirst, await ScalarAsync(db, """
                SELECT count(*)::int AS "Value" FROM medicine_units u JOIN medicines m ON m.id = u.medicine_id
                WHERE m.sku LIKE {0}
                """, prefix + "-%"));
        }
        finally
        {
            await CleanUpAsync(prefix);
        }
    }

    [Fact]
    public async Task A_row_that_throws_rolls_back_alone_and_the_offset_still_moves_by_the_window()
    {
        var prefix = NewPrefix("IMPF");
        var takenSku = $"{prefix}-TAKEN";
        var failingName = $"{prefix} barcode too long";

        // The barcode column is VARCHAR(100): a longer one is a row the classifier calls new and the database
        // refuses on its barcode insert, after the medicine row has already gone in. That is the shape of
        // failure the savepoint exists for - a row that throws halfway through its own inserts.
        var longBarcode = new string('9', 150);

        try
        {
            await using var db = NewContext();
            var writer = new EfItemImportWriter(db);

            // An item already in the catalogue, written the same way the import writes one.
            var first = await writer.WriteBatchAsync([Row(prefix, 1, takenSku, $"{prefix} taken item")], 0, 1,
                ItemClassifier.BarcodeStore);
            Assert.Equal(1, first.Added);

            // The same item sent again is a duplicate now that the item's own code is its identity, so it is
            // skipped rather than written a second time.
            var again = await writer.WriteBatchAsync([Row(prefix, 1, takenSku, $"{prefix} taken item")], 0, 1,
                ItemClassifier.BarcodeStore);
            Assert.Equal(0, again.Added);
            Assert.Equal(1, again.Skipped);

            var rows = Enumerable.Range(2, 20).Select(number => Row(prefix, number)).ToList();
            rows[1] = Row(prefix, 3, name: failingName, barcode: longBarcode);

            var batch = await writer.WriteBatchAsync(rows, 0, 10, ItemClassifier.BarcodeStore);

            Assert.Equal(10, batch.Processed);
            Assert.Equal(9, batch.Added);
            Assert.Equal(1, batch.Failed);
            Assert.Equal(0, batch.Skipped);
            Assert.Equal(10, batch.Next);
            Assert.True(batch.HasMore);
            Assert.Equal(rows[1].RowNumber, Assert.Single(batch.Failures).RowNumber);

            // The failed row left nothing behind: no item under its name, no barcode row for its code, and the
            // item that was already there still carries only its own unit.
            Assert.Equal(0, await ScalarAsync(db,
                "SELECT count(*)::int AS \"Value\" FROM medicines WHERE name_en = {0}", failingName));
            Assert.Equal(0, await ScalarAsync(db,
                "SELECT count(*)::int AS \"Value\" FROM medicine_barcodes WHERE barcode = {0}", longBarcode));
            Assert.Equal(1, await ScalarAsync(db, """
                SELECT count(*)::int AS "Value" FROM medicine_units u JOIN medicines m ON m.id = u.medicine_id
                WHERE m.sku = {0}
                """, takenSku));

            // The rest of the window landed, and the offset moved by the whole window rather than by the rows
            // that succeeded.
            Assert.Equal(9, await ScalarAsync(db,
                "SELECT count(*)::int AS \"Value\" FROM medicines WHERE sku LIKE {0} AND sku <> {1}",
                prefix + "-%", takenSku));

            var rest = await writer.WriteBatchAsync(rows, batch.Next, 10, ItemClassifier.BarcodeStore);
            Assert.Equal(10, rest.Added);
            Assert.Equal(20, rest.Next);
            Assert.False(rest.HasMore);
        }
        finally
        {
            await CleanUpAsync(prefix);
        }
    }

    private static string NewPrefix(string stem)
    {
        var letters = new string(Guid.NewGuid().ToString("N").Where(char.IsLetter).Take(8).ToArray());
        return stem + letters.PadRight(8, 'X').ToUpperInvariant();
    }

    private static Task<int> ScalarAsync(PmsDbContext db, string sql, params object[] values) =>
        db.Database.SqlQueryRaw<int>(sql, values).SingleAsync();

    private static async Task CleanUpAsync(string prefix)
    {
        await using var db = NewContext();
        foreach (var statement in new[]
                 {
                     "DELETE FROM medicine_barcodes WHERE medicine_id IN (SELECT id FROM medicines WHERE sku LIKE {0})",
                     "DELETE FROM medicine_ingredients WHERE medicine_id IN (SELECT id FROM medicines WHERE sku LIKE {0})",
                     "DELETE FROM medicine_units WHERE medicine_id IN (SELECT id FROM medicines WHERE sku LIKE {0})",
                     "DELETE FROM medicines WHERE sku LIKE {0}"
                 })
        {
            await db.Database.ExecuteSqlRawAsync(statement, prefix + "-%");
        }

        await db.Database.ExecuteSqlRawAsync("DELETE FROM categories WHERE name_en = {0}", prefix + " category");
        await db.Database.ExecuteSqlRawAsync("DELETE FROM manufacturers WHERE name = {0}", prefix + " company");
    }
}
