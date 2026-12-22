using Pharmacy.Application.Import;

namespace Pharmacy.UnitTests;

/// <summary>
/// Skips the test at discovery, with the path it looked for, when the owner's file is not on this machine.
/// A skipped test that says why is honest; one that passes on a file it never read is not.
/// </summary>
public sealed class OwnerFileFactAttribute : FactAttribute
{
    public OwnerFileFactAttribute()
    {
        if (!File.Exists(ItemFileClassifierTests.FilePath))
        {
            Skip = $"The owner's item file is not on this machine (looked for {ItemFileClassifierTests.FilePath}); "
                   + "set PMS_ITEM_FILE to run this against it.";
        }
    }
}

/// <summary>
/// The owner's own item file, run through the classifier the program uses. This is his file as a
/// specification: the counts here are the numbers the import strip shows him, and a change that moves any of
/// them is a change he would notice before we did. The file is not in the repository, so the test skips with
/// a named reason where it is absent rather than passing quietly on a file it never read.
/// </summary>
public sealed class ItemFileClassifierTests
{
    /// <summary>Where the owner's file is looked for; the environment that has it points PMS_ITEM_FILE here.</summary>
    internal static string FilePath =>
        Environment.GetEnvironmentVariable("PMS_ITEM_FILE")
        ?? "/downloads/DOC-20261222-WA0012.csv";

    [OwnerFileFact]
    public void The_owners_file_classifies_to_the_numbers_the_screen_shows()
    {
        using var reader = new StreamReader(File.OpenRead(FilePath));
        var rows = CsvReader.ReadAll(reader);
        Assert.NotEmpty(rows);

        var header = rows[0].Select(column => column.Trim().TrimStart('\uFEFF').ToLowerInvariant()).ToList();
        foreach (var required in ItemClassifier.RequiredColumns)
        {
            Assert.Contains(required, header);
        }

        // An empty catalogue: the file is classified against nothing, which is what a fresh install does.
        var known = new KnownData([], []);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var conflicts = new List<ImportConflict>();
        var counts = new Dictionary<string, int>
        {
            [ItemClassifier.AddStatus] = 0,
            [ItemClassifier.DuplicateStatus] = 0,
            [ItemClassifier.ConflictStatus] = 0,
            [ItemClassifier.ErrorStatus] = 0
        };

        var withPackSize = 0;
        var needsPackSize = 0;
        var singleContainers = 0;
        var errors = new List<(int Row, string? Name, string? Reason)>();

        for (var index = 1; index < rows.Count; index++)
        {
            var row = new ImportRow(header, rows[index], index + 1);
            var status = ItemClassifier.Classify(row, known, seen, conflicts, ItemClassifier.BarcodeStore);
            counts[status]++;
            if (status == ItemClassifier.ErrorStatus)
            {
                errors.Add((row.RowNumber, row.Name, row.Reason));
            }

            if (status != ItemClassifier.AddStatus)
            {
                continue;
            }

            ItemClassifier.CountPack(row, ref withPackSize, ref needsPackSize, [], []);
            if (row.IsSingleContainer)
            {
                singleContainers++;
            }
        }

        Assert.Equal(38_728, rows.Count - 1);
        Assert.Equal(38_727, counts[ItemClassifier.AddStatus]);

        // One row cannot be imported: the esmopral row carries no price.
        var error = Assert.Single(errors);
        Assert.Contains("esmopral", error.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("price", error.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(2_487, conflicts.Count);
        Assert.Equal(12_649, withPackSize);
        Assert.Equal(10_407, needsPackSize);
        Assert.Equal(15_671, singleContainers);

        // The three lists are a partition of the rows that were added: every imported row is on exactly one
        // of them, so the numbers have to add up. This is the check that catches a classifier counting a row
        // twice - a container that states its piece count was on two lists, and the figures came to 38,757
        // against 38,727 added, which is how it was found.
        Assert.Equal(counts[ItemClassifier.AddStatus], withPackSize + needsPackSize + singleContainers);
    }
}
