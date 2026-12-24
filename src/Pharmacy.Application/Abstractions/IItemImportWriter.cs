using Pharmacy.Application.Import;

namespace Pharmacy.Application.Abstractions;

/// <summary>
/// The owner's item file, written in process: one batch of rows, one transaction, and the offset the next
/// batch resumes from. The preview and the write classify with the same code, so the numbers the operator
/// watches are the numbers that landed.
/// </summary>
public interface IItemImportWriter
{
    /// <summary>Whether the database answers at all, so a terminal without one falls back deliberately.</summary>
    Task<bool> CanReadAsync(CancellationToken cancellationToken = default);

    /// <summary>The catalogue as it stands, so the classifier can tell a new row from one already there.</summary>
    Task<KnownData> LoadKnownAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Classifies the rows and writes the ones that are new, from <paramref name="from"/> for at most
    /// <paramref name="count"/> rows. A row that throws is rolled back on its own savepoint, so one bad row
    /// never costs the batch and never leaves half an item behind.
    /// </summary>
    Task<ItemImportBatch> WriteBatchAsync(IReadOnlyList<ImportRow> rows, int from, int count, string barcodePolicy,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The same batch, recording any opening quantity against a branch and a user: a row that states stock
    /// puts it on a shelf and in the ledger, which needs to know whose shelf and whose name.
    /// </summary>
    Task<ItemImportBatch> WriteBatchAsync(IReadOnlyList<ImportRow> rows, int from, int count, string barcodePolicy,
        Guid branchId, Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>What a batch did, in the shape the import screen shows and the next call resumes from.</summary>
public sealed record ItemImportBatch(int From, int Processed, int Next, bool HasMore, int Added, int Skipped, int Failed,
    IReadOnlyList<ImportFailure> Failures, int ConflictCount, IReadOnlyList<ImportConflict> Conflicts,
    int WithPackSize, int NeedsPackSize, int SingleContainers, IReadOnlyList<ImportPackRow> PackSamples,
    IReadOnlyList<ImportNeedsRow> NeedsSamples, string? ErrorCode = null, string? ErrorMessage = null)
{
    /// <summary>
    /// The batch that was refused before it wrote anything: the file's offset does not move and there is no
    /// next batch, because half an import is worse than none.
    /// </summary>
    public static ItemImportBatch Refused(int from, string code, string message) =>
        new(from, 0, from, false, 0, 0, 0, [], 0, [], 0, 0, 0, [], [], code, message);
}
