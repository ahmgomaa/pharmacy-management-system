using System.Text;
using Pharmacy.Application.Import;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// What the import screen asks for: a preview of the file, then the rows in batches. The screen does not
/// care whether the answer comes from the database it sits on or from a server; the terminal that has no
/// server uses <see cref="LocalItemImportGateway"/>.
/// </summary>
public interface IItemImportGateway
{
    Task<ApiResult<ImportPreviewDto>> PreviewAsync(string filePath, string barcodePolicy,
        CancellationToken cancellationToken);

    Task<ApiResult<ImportBatchResultDto>> ImportBatchAsync(string filePath, int from, int count, string barcodePolicy,
        CancellationToken cancellationToken);
}

/// <summary>
/// The item file imported in process, on the same classifier the API endpoint and the command-line importer
/// use (<see cref="ItemImportPreview"/>, <see cref="ItemClassifier"/>) and the same writer that owns the
/// transaction and the offset. The screen's preview and its import therefore cannot disagree, and a
/// terminal with no server imports exactly the way the server would have.
/// </summary>
public sealed class LocalItemImportGateway(Func<PmsDbContext> contextFactory, SessionContext? session = null) : IItemImportGateway
{
    public async Task<ApiResult<ImportPreviewDto>> PreviewAsync(string filePath, string barcodePolicy,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var db = contextFactory();

            // The same permission the write needs, asked before the parse: a pharmacist who cannot import is
            // told so in a second rather than after waiting on a 38,728-row file.
            if (!await CanImportAsync(db, cancellationToken))
            {
                return Refused<ImportPreviewDto>();
            }

            var writer = new EfItemImportWriter(db);
            var rows = ReadFile(filePath);
            if (rows.Count == 0)
            {
                return Fail<ImportPreviewDto>("INVALID_REQUEST", "The file is empty.");
            }

            var header = ItemImportPreview.ReadHeader(rows[0]);
            var missing = ItemImportPreview.MissingColumns(header);
            if (missing.Count > 0)
            {
                return Fail<ImportPreviewDto>("MISSING_COLUMNS", $"The file has no {string.Join(", ", missing)} column.");
            }

            var known = await writer.LoadKnownAsync(cancellationToken);
            var preview = ItemImportPreview.Build(header, rows, known, barcodePolicy);

            return ApiResult<ImportPreviewDto>.Ok(
                new ImportPreviewDto(
                    Path.GetFileName(filePath),
                    preview.TotalRows,
                    new ImportCountsDto(
                        preview.Counts[ItemClassifier.AddStatus],
                        preview.Counts[ItemClassifier.DuplicateStatus],
                        preview.Counts[ItemClassifier.ConflictStatus],
                        preview.Counts[ItemClassifier.ErrorStatus]),
                    preview.Samples.Select(row => new ImportPreviewRowDto(row.RowNumber, row.Status, row.Name,
                        row.Company, row.Barcode, row.Reason)).ToList(),
                    preview.ConflictCount,
                    preview.WithPackSize,
                    preview.NeedsPackSize,
                    preview.NeedsSamples.Select(row => new ImportNeedsRowDto(row.RowNumber, row.Code, row.Name, row.Form)).ToList(),
                    preview.SingleContainers),
                200);
        }
        catch (Exception exception)
        {
            return Fail<ImportPreviewDto>("IMPORT_FAILED", exception.GetBaseException().Message);
        }
    }

    public async Task<ApiResult<ImportBatchResultDto>> ImportBatchAsync(string filePath, int from, int count,
        string barcodePolicy, CancellationToken cancellationToken)
    {
        try
        {
            await using var db = contextFactory();
            var writer = new EfItemImportWriter(db);
            var rows = ReadFile(filePath);
            if (rows.Count == 0)
            {
                return Fail<ImportBatchResultDto>("INVALID_REQUEST", "The file is empty.");
            }

            var header = ItemImportPreview.ReadHeader(rows[0]);
            var missing = ItemImportPreview.MissingColumns(header);
            if (missing.Count > 0)
            {
                return Fail<ImportBatchResultDto>("MISSING_COLUMNS", $"The file has no {string.Join(", ", missing)} column.");
            }

            // The row numbers are the file's own, header included, so a reason the screen prints points at the
            // line the pharmacist will open in the spreadsheet.
            var data = rows.Skip(1)
                .Select((cells, index) => new ImportRow(header, cells, index + 2))
                .ToList();

            var batch = await writer.WriteBatchAsync(data, from, count, barcodePolicy,
                session?.BranchId ?? Guid.Empty, session?.UserId ?? Guid.Empty, cancellationToken);

            // A refused batch wrote nothing and does not move the offset; the screen shows the reason and stops
            // rather than walking on through the file a batch at a time.
            if (batch.ErrorCode is { } refusal)
            {
                return ApiResult<ImportBatchResultDto>.Fail(
                    new ApiErrorBody(refusal, batch.ErrorMessage ?? "The import was refused.", null), 403);
            }

            return ApiResult<ImportBatchResultDto>.Ok(
                new ImportBatchResultDto(
                    batch.From,
                    batch.Processed,
                    batch.Next,
                    batch.HasMore,
                    batch.Added,
                    batch.Skipped,
                    batch.Failed,
                    batch.Failures.Select(failure => "row " + failure.RowNumber + ": " + failure.Reason).ToList(),
                    batch.WithPackSize,
                    batch.NeedsPackSize,
                    batch.NeedsSamples.Select(row => new ImportNeedsRowDto(row.RowNumber, row.Code, row.Name, row.Form)).ToList(),
                    batch.SingleContainers),
                200);
        }
        catch (Exception exception)
        {
            return Fail<ImportBatchResultDto>("IMPORT_FAILED", exception.GetBaseException().Message);
        }
    }

    /// <summary>
    /// Whether the signed-in user may import at all. A terminal with no signed-in user cannot: the import
    /// writes the catalogue, and there is nobody to attribute it to.
    /// </summary>
    private async Task<bool> CanImportAsync(PmsDbContext db, CancellationToken cancellationToken)
    {
        if (session?.UserId is not { } userId)
        {
            return false;
        }

        return await Pharmacy.Infrastructure.Persistence.InProcessPermissions.HasAsync(db, userId,
            Pharmacy.Infrastructure.Persistence.InProcessPermissions.MedicinesCreate, cancellationToken);
    }

    private static ApiResult<T> Refused<T>() =>
        ApiResult<T>.Fail(new ApiErrorBody("NOT_ALLOWED",
            "Importing items needs the medicines.create permission. Nothing was written.", null), 403);

    private static ApiResult<T> Fail<T>(string code, string message) =>
        ApiResult<T>.Fail(new ApiErrorBody(code, message, null), 400);

    /// <summary>The file as rows of cells, read the way the API reads an uploaded one: RFC 4180, UTF-8, BOM allowed.</summary>
    private static List<List<string>> ReadFile(string filePath)
    {
        using var reader = new StreamReader(filePath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return CsvReader.ReadAll(reader);
    }
}
