using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
using Pharmacy.Application.Abstractions;
using Pharmacy.Application.Import;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Controllers;

/// <summary>
/// Imports the owner's item file. The file is parsed and classified on the server so the preview and the
/// import cannot disagree: the same classifier runs for both, and a batch is a slice of the same file, so
/// an interrupted import resumes by offset instead of starting again.
/// </summary>
[ApiController]
[Authorize]
public sealed class ProductImportController(IItemImportWriter writer) : ControllerBase
{

    /// <summary>A barcode on two rows is either refused (default) or imported and flagged; the owner decides.</summary>


    [HttpPost("/products/import/preview")]
    [RequirePermission("medicines.create")]
    [RequestSizeLimit(64 * 1024 * 1024)]
    public async Task<IActionResult> Preview([FromForm] IFormFile? file, [FromForm] string barcodePolicy = ItemClassifier.BarcodeStore,
        CancellationToken cancellationToken = default)
    {
        if (file is null || file.Length == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A file is required.");
        }

        using var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var rows = CsvReader.ReadAll(reader);
        if (rows.Count == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "The file is empty.");
        }

        var header = rows[0].Select(column => column.Trim().TrimStart('\uFEFF').ToLowerInvariant()).ToList();
        var missing = ItemClassifier.RequiredColumns.Where(column => !header.Contains(column)).ToList();
        if (missing.Count > 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "MISSING_COLUMNS",
                $"The file has no {string.Join(", ", missing)} column.");
        }

        var known = await writer.LoadKnownAsync(cancellationToken);
        var seenBarcodes = new Dictionary<string, int>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int> { [ItemClassifier.AddStatus] = 0, [ItemClassifier.DuplicateStatus] = 0, [ItemClassifier.ConflictStatus] = 0, [ItemClassifier.ErrorStatus] = 0 };
        var samples = new List<ImportPreviewRow>();
        var conflicts = new List<ImportConflict>();
        var withPackSize = 0;
        var needsPackSize = 0;
        var singleContainers = 0;
        var packRows = new List<ImportPackRow>();
        var needsRows = new List<ImportNeedsRow>();

        for (var index = 1; index < rows.Count; index++)
        {
            var row = new ImportRow(header, rows[index], index + 1);
            var status = ItemClassifier.Classify(row, known, seenBarcodes, conflicts, barcodePolicy);
            counts[status]++;
            if (samples.Count < 200)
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

        return Ok(new
        {
            fileName = file.FileName,
            totalRows = rows.Count - 1,
            counts,
            samples,
            conflicts = conflicts.Take(200).ToList(),
            conflictCount = conflicts.Count,
            willAdd = counts[ItemClassifier.AddStatus],
            withPackSize,
            needsPackSize,
            singleContainers,
            packSamples = packRows.Take(200).ToList(),
            needsSamples = needsRows.Take(200).ToList()
        });
    }

    [HttpPost("/products/import")]
    [RequirePermission("medicines.create")]
    [RequestSizeLimit(64 * 1024 * 1024)]
    public async Task<IActionResult> Import([FromForm] IFormFile? file, [FromForm] int from = 0, [FromForm] int count = 500,
        [FromForm] string barcodePolicy = ItemClassifier.BarcodeStore, CancellationToken cancellationToken = default)
    {
        if (file is null || file.Length == 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A file is required.");
        }

        if (from < 0 || count is < 1 or > 2000)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "INVALID_REQUEST",
                "count must be between 1 and 2000.");
        }

        using var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var rows = CsvReader.ReadAll(reader);
        var header = rows[0].Select(column => column.Trim().TrimStart('\uFEFF').ToLowerInvariant()).ToList();
        var missing = ItemClassifier.RequiredColumns.Where(column => !header.Contains(column)).ToList();
        if (missing.Count > 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "MISSING_COLUMNS",
                $"The file has no {string.Join(", ", missing)} column.");
        }

        // One implementation of the write, in the writer: this endpoint used to carry a copy, and the copy
        // and the original drifted - the barcode was an identity in both, and the offset was wrong in both.
        var data = rows.Skip(1).Select((cells, index) => new ImportRow(header, cells, index + 2)).ToList();
        var batch = await writer.WriteBatchAsync(data, from, count, barcodePolicy, cancellationToken);

        return Ok(new
        {
            from = batch.From,
            processed = batch.Processed,
            next = batch.Next,
            hasMore = batch.HasMore,
            added = batch.Added,
            skipped = batch.Skipped,
            failed = batch.Failed,
            failures = batch.Failures,
            conflictCount = batch.ConflictCount,
            withPackSize = batch.WithPackSize,
            needsPackSize = batch.NeedsPackSize,
            singleContainers = batch.SingleContainers,
            packSamples = batch.PackSamples,
            needsSamples = batch.NeedsSamples
        });
    }
}
