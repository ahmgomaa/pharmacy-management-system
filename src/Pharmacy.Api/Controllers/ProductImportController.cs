using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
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
public sealed class ProductImportController(PmsDbContext db) : ControllerBase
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

        var known = await LoadKnownAsync(cancellationToken);
        var seenBarcodes = new Dictionary<string, int>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int> { [ItemClassifier.AddStatus] = 0, [ItemClassifier.DuplicateStatus] = 0, [ItemClassifier.ConflictStatus] = 0, [ItemClassifier.ErrorStatus] = 0 };
        var samples = new List<ImportPreviewRow>();
        var conflicts = new List<ImportConflict>();
        var withPackSize = 0;
        var needsPackSize = 0;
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

        var known = await LoadKnownAsync(cancellationToken);
        var seenBarcodes = new Dictionary<string, int>(StringComparer.Ordinal);
        var conflicts = new List<ImportConflict>();
        var failures = new List<ImportFailure>();
        var added = 0;
        var skipped = 0;
        var failed = 0;
        var processed = 0;
        var withPackSize = 0;
        var needsPackSize = 0;
        var packRows = new List<ImportPackRow>();
        var needsRows = new List<ImportNeedsRow>();

        var taxRateId = await DefaultTaxRateAsync(cancellationToken);

        for (var index = 1; index < rows.Count; index++)
        {
            var row = new ImportRow(header, rows[index], index + 1);
            var status = ItemClassifier.Classify(row, known, seenBarcodes, conflicts, barcodePolicy);

            if (processed < from)
            {
                processed++;
                continue;
            }

            if (processed >= from + count)
            {
                break;
            }

            processed++;

            if (status != ItemClassifier.AddStatus)
            {
                if (status == ItemClassifier.ErrorStatus)
                {
                    failed++;
                    failures.Add(new ImportFailure(row.RowNumber, row.Reason ?? "Invalid row."));
                }
                else
                {
                    skipped++;
                }

                continue;
            }

            try
            {
                await AddAsync(row, taxRateId, cancellationToken);
                added++;
                ItemClassifier.CountPack(row, ref withPackSize, ref needsPackSize, packRows, needsRows);
            }
            catch (Exception exception)
            {
                failed++;
                failures.Add(new ImportFailure(row.RowNumber, exception.GetBaseException().Message));
            }
        }

        // The counter the loop walks with holds the rows it has passed, including the prefix before `from`, so
        // what this batch actually processed is that count minus its own offset. Reporting the raw counter made
        // every resume start at twice its offset and silently skip the rows in between.
        var inBatch = Math.Max(0, processed - from);
        var next = from + inBatch;
        return Ok(new
        {
            from,
            processed = inBatch,
            next,
            hasMore = next < rows.Count - 1,
            added,
            skipped,
            failed,
            failures = failures.Take(200).ToList(),
            conflictCount = conflicts.Count,
            withPackSize,
            needsPackSize,
            packSamples = packRows.Take(200).ToList(),
            needsSamples = needsRows.Take(200).ToList()
        });
    }


    /// <summary>
    /// Counts what the report shows and keeps the rows behind it: the ones that came with a pack size,
    /// with where the number came from, and the ones a pharmacist still has to give one.
    /// </summary>

    private async Task AddAsync(ImportRow row, Guid taxRateId, CancellationToken cancellationToken)
    {
        var sku = row.Code!.Trim();
        // The pack size stored on the item is the one the row states, never a guess; a row with none
        // keeps null here and the units table carries only its base piece.
        short? unitsPerPack = row.PiecesPerPack is > 1 ? (short)row.PiecesPerPack.Value : null;
        var manufacturerId = await ResolveMasterAsync("manufacturers", row.Company, cancellationToken);
        var categoryId = await ResolveMasterAsync("categories", row.Category, cancellationToken);
        var route = await ResolveRouteAsync(row.Route, cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicines (sku, name_en, name_ar, generic_name, dosage, pharmaceutical_form, route,
                                   units_per_pack, description_en, description_ar, dosage_instructions_ar,
                                   tax_rate_id, selling_price, previous_price, category_id, manufacturer_id, data_source)
            VALUES ({sku}, {row.Name}, {row.NameAr ?? string.Empty}, {row.Ingredients}, {row.Strength},
                    {row.Form}, {route}, {unitsPerPack}, {row.DescriptionEn}, {row.DescriptionAr},
                    {row.DosingAr}, {taxRateId}, {row.Price}, NULL, {categoryId}, {manufacturerId}, 'owner_file')
            """, cancellationToken);

        var medicineId = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM medicines WHERE sku = {sku} LIMIT 1
            """).SingleAsync(cancellationToken);

        // Every imported item gets a base unit, or the till has nothing to price a line against. The
        // piece is the base; a pack of more than one piece also gets a Box so a box can be sold whole.
        var piecesPerPack = unitsPerPack ?? 1;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (id, medicine_id, unit_name_en, unit_name_ar, conversion_to_base,
                                        is_base_unit, is_default_sale_unit, is_default_purchase_unit)
            VALUES ({Guid.NewGuid()}, {medicineId}, 'Piece', 'قطعة', 1, TRUE, {piecesPerPack == 1}, {piecesPerPack == 1})
            ON CONFLICT (medicine_id, unit_name_en) DO NOTHING
            """, cancellationToken);

        if (piecesPerPack > 1)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_units (id, medicine_id, unit_name_en, unit_name_ar, conversion_to_base,
                                            is_base_unit, is_default_sale_unit, is_default_purchase_unit)
                VALUES ({Guid.NewGuid()}, {medicineId}, 'Box', 'علبة', {piecesPerPack}, FALSE, TRUE, TRUE)
                ON CONFLICT (medicine_id, unit_name_en) DO NOTHING
                """, cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(row.Barcode) && !row.DropBarcode)
        {
            // A barcode is unique per item, so two items may carry the same international barcode. The
            // row keeps its barcode, and the till lists both when that code is scanned.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_barcodes (medicine_id, barcode, source, is_primary)
                VALUES ({medicineId}, {row.Barcode}, 'OWNER_FILE', TRUE)
                ON CONFLICT (medicine_id, barcode) DO NOTHING
                """, cancellationToken);
        }

        foreach (var ingredient in row.IngredientNames)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ingredients (name) VALUES ({ingredient}) ON CONFLICT (name) DO NOTHING
                """, cancellationToken);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_ingredients (medicine_id, ingredient_id, strength)
                SELECT {medicineId}, id, {row.Strength} FROM ingredients WHERE name = {ingredient}
                ON CONFLICT (medicine_id, ingredient_id) DO NOTHING
                """, cancellationToken);
        }
    }

    /// <summary>The route is a lookup code; a value the catalogue does not know is stored as no route, not invented.</summary>
    private async Task<string?> ResolveRouteAsync(string? value, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var code = value.Trim();
        var known = await db.Database.SqlQuery<string?>($"""
            SELECT code AS "Value" FROM medicine_routes WHERE lower(code) = lower({code}) LIMIT 1
            """).SingleOrDefaultAsync(cancellationToken);

        return known;
    }

    private async Task<Guid?> ResolveMasterAsync(string table, string? value, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var name = value.Trim();
        if (table == "manufacturers")
        {
            var existing = await db.Database.SqlQuery<Guid?>($"""
                SELECT id AS "Value" FROM manufacturers WHERE lower(name) = lower({name}) LIMIT 1
                """).SingleOrDefaultAsync(cancellationToken);
            if (existing is not null)
            {
                return existing;
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO manufacturers (name) VALUES ({name}) ON CONFLICT (name) DO NOTHING
                """, cancellationToken);

            return await db.Database.SqlQuery<Guid?>($"""
                SELECT id AS "Value" FROM manufacturers WHERE lower(name) = lower({name}) LIMIT 1
                """).SingleOrDefaultAsync(cancellationToken);
        }

        var found = await db.Database.SqlQuery<Guid?>($"""
            SELECT id AS "Value" FROM categories WHERE lower(name_en) = lower({name}) LIMIT 1
            """).SingleOrDefaultAsync(cancellationToken);
        if (found is not null)
        {
            return found;
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO categories (name_en) VALUES ({name})
            """, cancellationToken);

        return await db.Database.SqlQuery<Guid?>($"""
            SELECT id AS "Value" FROM categories WHERE lower(name_en) = lower({name}) LIMIT 1
            """).SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<Guid> DefaultTaxRateAsync(CancellationToken cancellationToken)
    {
        var id = await db.Database.SqlQuery<Guid?>($"""
            SELECT id AS "Value" FROM tax_rates WHERE is_active ORDER BY effective_from DESC LIMIT 1
            """).SingleOrDefaultAsync(cancellationToken);

        if (id is not null)
        {
            return id.Value;
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
            VALUES ('IMPORT0', 'Import default', 'افتراضي', 0, DATE '2020-01-01')
            ON CONFLICT (tax_code, effective_from) DO NOTHING
            """, cancellationToken);

        return await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM tax_rates WHERE tax_code = 'IMPORT0' LIMIT 1
            """).SingleAsync(cancellationToken);
    }

    private async Task<KnownData> LoadKnownAsync(CancellationToken cancellationToken)
    {
        var barcodes = await db.Database.SqlQuery<string>($"""
            SELECT barcode AS "Value" FROM medicine_barcodes
            """).ToListAsync(cancellationToken);

        var keys = await db.Database.SqlQuery<string>($"""
            SELECT lower(m.name_en) || '|' || coalesce(lower(manufacturer.name), '') AS "Value"
            FROM medicines m
            LEFT JOIN manufacturers manufacturer ON manufacturer.id = m.manufacturer_id
            """).ToListAsync(cancellationToken);

        return new KnownData(
            new HashSet<string>(barcodes.Where(value => !string.IsNullOrWhiteSpace(value)), StringComparer.Ordinal),
            new HashSet<string>(keys.Where(value => !string.IsNullOrWhiteSpace(value)), StringComparer.Ordinal));
    }

}
