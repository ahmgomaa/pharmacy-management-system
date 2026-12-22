namespace Pharmacy.Application.Import;

/// <summary>
/// What the preview of an item file says: the counts, the sample rows, the barcodes two rows share, and the
/// rows a pharmacist still has to look at. One shape, so the API endpoint and the desktop screen print the
/// same numbers from the same classification.
/// </summary>
public sealed record ItemImportPreviewResult(
    int TotalRows,
    IReadOnlyDictionary<string, int> Counts,
    IReadOnlyList<ImportPreviewRow> Samples,
    IReadOnlyList<ImportConflict> Conflicts,
    int ConflictCount,
    int WillAdd,
    int WithPackSize,
    int NeedsPackSize,
    int SingleContainers,
    IReadOnlyList<ImportPackRow> PackSamples,
    IReadOnlyList<ImportNeedsRow> NeedsSamples);

/// <summary>
/// The preview of the owner's item file: the same classifier the write uses, run over every row before
/// anything is written. It lives here rather than in the endpoint because the desktop screen needs it too,
/// and a second copy of these rules is how the preview and the import start disagreeing.
/// </summary>
public static class ItemImportPreview
{
    /// <summary>How many rows the screen is shown; the counts always cover the whole file.</summary>
    public const int SampleLimit = 200;

    /// <summary>The header row of a CSV: trimmed, without a byte-order mark, lowered.</summary>
    public static List<string> ReadHeader(IReadOnlyList<string> firstRow) =>
        firstRow.Select(column => column.Trim().TrimStart('\uFEFF').ToLowerInvariant()).ToList();

    /// <summary>The columns the file must have, so the screen can say which one is missing.</summary>
    public static List<string> MissingColumns(IReadOnlyList<string> header) =>
        ItemClassifier.RequiredColumns.Where(column => !header.Contains(column)).ToList();

    public static ItemImportPreviewResult Build(IReadOnlyList<string> header, IReadOnlyList<IReadOnlyList<string>> rows,
        KnownData known, string barcodePolicy)
    {
        var headerList = header as List<string> ?? header.ToList();
        var seenBarcodes = new Dictionary<string, int>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>
        {
            [ItemClassifier.AddStatus] = 0,
            [ItemClassifier.DuplicateStatus] = 0,
            [ItemClassifier.ConflictStatus] = 0,
            [ItemClassifier.ErrorStatus] = 0
        };

        var samples = new List<ImportPreviewRow>();
        var conflicts = new List<ImportConflict>();
        var withPackSize = 0;
        var needsPackSize = 0;
        var singleContainers = 0;
        var packRows = new List<ImportPackRow>();
        var needsRows = new List<ImportNeedsRow>();

        for (var index = 1; index < rows.Count; index++)
        {
            var row = new ImportRow(headerList, rows[index], index + 1);
            var status = ItemClassifier.Classify(row, known, seenBarcodes, conflicts, barcodePolicy);
            counts[status]++;

            if (samples.Count < SampleLimit)
            {
                samples.Add(new ImportPreviewRow(row.RowNumber, status, row.Name, row.Company, row.Barcode, row.Reason));
            }

            if (status == ItemClassifier.AddStatus)
            {
                ItemClassifier.CountPack(row, ref withPackSize, ref needsPackSize, packRows, needsRows);
                if (row.IsSingleContainer)
                {
                    singleContainers++;
                }
            }
        }

        return new ItemImportPreviewResult(
            rows.Count - 1,
            counts,
            samples,
            conflicts,
            conflicts.Count,
            counts[ItemClassifier.AddStatus],
            withPackSize,
            needsPackSize,
            singleContainers,
            packRows,
            needsRows);
    }
}
