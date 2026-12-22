using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Api.Authorization;
using Pharmacy.Api.Problems;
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
    public const string AddStatus = "ADD";
    public const string DuplicateStatus = "DUPLICATE";
    public const string ConflictStatus = "CONFLICT";
    public const string ErrorStatus = "ERROR";

    /// <summary>A barcode on two rows is either refused (default) or imported and flagged; the owner decides.</summary>
    public const string BarcodeStore = "STORE";
    public const string BarcodeRefuse = "REFUSE";
    public const string BarcodeFlag = "FLAG";

    private static readonly string[] RequiredColumns = ["trade_name_en", "price"];

    [HttpPost("/products/import/preview")]
    [RequirePermission("medicines.create")]
    [RequestSizeLimit(64 * 1024 * 1024)]
    public async Task<IActionResult> Preview([FromForm] IFormFile? file, [FromForm] string barcodePolicy = BarcodeStore,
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
        var missing = RequiredColumns.Where(column => !header.Contains(column)).ToList();
        if (missing.Count > 0)
        {
            return this.ProblemWithCode(StatusCodes.Status400BadRequest, "MISSING_COLUMNS",
                $"The file has no {string.Join(", ", missing)} column.");
        }

        var known = await LoadKnownAsync(cancellationToken);
        var seenBarcodes = new Dictionary<string, int>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int> { [AddStatus] = 0, [DuplicateStatus] = 0, [ConflictStatus] = 0, [ErrorStatus] = 0 };
        var samples = new List<ImportPreviewRow>();
        var conflicts = new List<ImportConflict>();
        var withPackSize = 0;
        var needsPackSize = 0;
        var packRows = new List<ImportPackRow>();
        var needsRows = new List<ImportNeedsRow>();

        for (var index = 1; index < rows.Count; index++)
        {
            var row = new ImportRow(header, rows[index], index + 1);
            var status = Classify(row, known, seenBarcodes, conflicts, barcodePolicy);
            counts[status]++;
            if (samples.Count < 200)
            {
                samples.Add(new ImportPreviewRow(row.RowNumber, status, row.Name, row.Company, row.Barcode, row.Reason));
            }

            if (status == AddStatus)
            {
                CountPack(row, ref withPackSize, ref needsPackSize, packRows, needsRows);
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
            willAdd = counts[AddStatus],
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
        [FromForm] string barcodePolicy = BarcodeStore, CancellationToken cancellationToken = default)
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
        var missing = RequiredColumns.Where(column => !header.Contains(column)).ToList();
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
            var status = Classify(row, known, seenBarcodes, conflicts, barcodePolicy);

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

            if (status != AddStatus)
            {
                if (status == ErrorStatus)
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
                CountPack(row, ref withPackSize, ref needsPackSize, packRows, needsRows);
            }
            catch (Exception exception)
            {
                failed++;
                failures.Add(new ImportFailure(row.RowNumber, exception.GetBaseException().Message));
            }
        }

        var next = from + processed;
        return Ok(new
        {
            from,
            processed,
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

    private string Classify(ImportRow row, KnownData known, Dictionary<string, int> seenBarcodes,
        List<ImportConflict> conflicts, string barcodePolicy)
    {
        if (string.IsNullOrWhiteSpace(row.Name))
        {
            row.Reason = "trade_name_en is empty.";
            return ErrorStatus;
        }

        if (!row.HasPrice)
        {
            row.Reason = "price is empty or not a number.";
            return ErrorStatus;
        }

        if (string.IsNullOrWhiteSpace(row.Code))
        {
            row.Reason = "product_id is empty; it is the item's own code and cannot be generated.";
            return ErrorStatus;
        }

        if (!string.IsNullOrWhiteSpace(row.Barcode))
        {
            if (seenBarcodes.TryGetValue(row.Barcode, out var firstRow))
            {
                conflicts.Add(new ImportConflict(row.Barcode, firstRow, row.RowNumber, row.Name));
                row.Reason = $"Barcode {row.Barcode} is also on row {firstRow}.";

                if (string.Equals(barcodePolicy, BarcodeRefuse, StringComparison.OrdinalIgnoreCase))
                {
                    return ConflictStatus;
                }

                if (string.Equals(barcodePolicy, BarcodeFlag, StringComparison.OrdinalIgnoreCase))
                {
                    // Flagged: the row is imported without the shared barcode, so the two items never merge.
                    row.DropBarcode = true;
                }

                // Stored as it comes (the default): the row is imported with its barcode, duplicates and all.
            }

            seenBarcodes[row.Barcode] = row.RowNumber;

            if (known.Barcodes.Contains(row.Barcode))
            {
                row.Reason = $"Barcode {row.Barcode} already belongs to an item.";
                return DuplicateStatus;
            }
        }

        if (known.NameCompanyKeys.Contains(row.NameCompanyKey))
        {
            row.Reason = "An item with this name and company already exists.";
            return DuplicateStatus;
        }

        return AddStatus;
    }

    /// <summary>
    /// Counts what the report shows and keeps the rows behind it: the ones that came with a pack size,
    /// with where the number came from, and the ones a pharmacist still has to give one.
    /// </summary>
    private static void CountPack(ImportRow row, ref int withPackSize, ref int needsPackSize,
        List<ImportPackRow> packRows, List<ImportNeedsRow> needsRows)
    {
        if (row.PiecesPerPack is > 1)
        {
            withPackSize++;
            if (packRows.Count < 2000)
            {
                packRows.Add(new ImportPackRow(row.RowNumber, row.Code, row.Name, row.PiecesPerPack.Value, row.PackSource!));
            }

            return;
        }

        if (row.NeedsPackSize)
        {
            needsPackSize++;
            if (needsRows.Count < 2000)
            {
                needsRows.Add(new ImportNeedsRow(row.RowNumber, row.Code, row.Name, row.Form));
            }
        }
    }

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

    private sealed record KnownData(HashSet<string> Barcodes, HashSet<string> NameCompanyKeys);

    private sealed class ImportRow
    {
        private readonly Dictionary<string, string> _values;

        public ImportRow(List<string> header, IReadOnlyList<string> cells, int rowNumber)
        {
            RowNumber = rowNumber;
            _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < header.Count; index++)
            {
                _values[header[index]] = index < cells.Count ? cells[index] : string.Empty;
            }
        }

        public int RowNumber { get; }

        public string? Reason { get; set; }

        public bool DropBarcode { get; set; }

        public string Name => Value("trade_name_en");

        public string? NameAr => NullIfBlank(Value("trade_name_ar"));

        public string? Company => NullIfBlank(Value("company"));

        public string? Category => NullIfBlank(Value("category"));

        public string? Form => NullIfBlank(Value("dosage_form"));

        public string? Route => NullIfBlank(Value("route"));

        public string? Strength => NullIfBlank(Value("strength"));

        public string? Code => NullIfBlank(Value("product_id"));

        public string? DescriptionEn => NullIfBlank(Value("description_en"));

        public string? DescriptionAr => NullIfBlank(Value("description_ar"));

        public string? DosingAr => NullIfBlank(Value("dosing_ar"));

        public string? Barcode => NullIfBlank(Value("primary_barcode"));

        public string? Ingredients => NullIfBlank(Value("ingredients"));

        /// <summary>
        /// The pieces in a pack, but only when the row itself states them: the leading count in
        /// pack_size ("20 tabs", "14 caps"), otherwise a count in the name when pack_size is empty.
        /// A volume or a strength is not a count ("120 ml", "5 mg"), and the units column is never used
        /// because it is not pieces per pack.
        /// </summary>
        public int? PiecesPerPack => PackCountFromPackSize ?? PackCountFromName;

        public int? PackCountFromPackSize => FirstCount(PackSizeText);

        public int? PackCountFromName => FirstCount(Name);

        public string? PackSource => PackCountFromPackSize is not null ? "pack_size"
            : PackCountFromName is not null ? "name"
            : null;

        private static readonly System.Text.RegularExpressions.Regex CountInPackSize = new(
            @"^\s*(\d{1,4})\s*(tab|tabs|tablet|tablets|cap|caps|caplet|caplets|capsule|capsules|sachet|sachets|supp|suppositor(y|ies)|lozenge|lozenges|pill|pills|piece|pieces|pcs)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        private static readonly System.Text.RegularExpressions.Regex CountInName = new(
            @"(\d{1,4})\s*(tab|tabs|tablet|tablets|cap|caps|caplet|caplets|capsule|capsules|f\.?c\.?\s*tabs?)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        private static int? FirstCount(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var match = CountInPackSize.Match(text) is { Success: true } pack && pack.Index == 0
                ? pack
                : CountInName.Match(text);
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var count) || count < 1)
            {
                return null;
            }

            return count;
        }

        /// <summary>The raw text of the pack-size column, which is words and units, never a number.</summary>
        public string? PackSizeText => NullIfBlank(Value("pack_size"));

        /// <summary>
        /// One bottle, tube, spray or ampoule is what you sell, so those rows need no pack size and must
        /// not appear on the list of rows that do.
        /// </summary>
        public bool IsSingleContainer => FormKey is { } form && SingleContainerForms.Contains(form);

        private static readonly HashSet<string> SingleContainerForms = new(StringComparer.Ordinal)
        {
            "syrup", "suspension", "cream", "gel", "spray", "lotion", "vial", "ampoule", "drops", "drop",
            "eye drops", "oral drops", "ear drops", "ointment", "solution", "shampoo", "mouth wash", "douche",
            "bottle", "syringe", "emulsion", "foam", "patch", "inhaler", "serum", "paste", "powder", "granules",
            "oil", "milk", "paint", "soap", "wipes", "mask", "condom", "lubricant"
        };

        private string? FormKey => Form?.Trim().ToLowerInvariant();

        /// <summary>Rows a pharmacist has to look at: nothing in the row says how many pieces are in the pack.</summary>
        public bool NeedsPackSize => PiecesPerPack is null or <= 1 && !IsSingleContainer;

        public short? PackSize =>
            short.TryParse(Value("pack_size"), NumberStyles.Number, CultureInfo.InvariantCulture, out var pack) && pack > 0
                ? pack
                : null;

        public decimal Price =>
            decimal.TryParse(Value("price"), NumberStyles.Number, CultureInfo.InvariantCulture, out var price) ? price : 0m;

        public bool HasPrice =>
            decimal.TryParse(Value("price"), NumberStyles.Number, CultureInfo.InvariantCulture, out _);

        public string NameCompanyKey => Name.Trim().ToLowerInvariant() + "|" + (Company ?? string.Empty).ToLowerInvariant();

        /// <summary>The file lists ingredients joined by '+', so the set is split and trimmed; nothing is invented.</summary>
        public IEnumerable<string> IngredientNames =>
            string.IsNullOrWhiteSpace(Ingredients)
                ? []
                : Ingredients.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(name => name.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase);

        private string Value(string column) => _values.TryGetValue(column, out var value) ? value : string.Empty;

        private static string? NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}

public sealed record ImportPreviewRow(int RowNumber, string Status, string Name, string? Company, string? Barcode,
    string? Reason);

/// <summary>A row that came with a pack size, and which column the number came from.</summary>
public sealed record ImportPackRow(int RowNumber, string? Code, string Name, int PiecesPerPack, string Source);

/// <summary>A row with nothing in it that says how many pieces are in the pack.</summary>
public sealed record ImportNeedsRow(int RowNumber, string? Code, string Name, string? Form);

public sealed record ImportConflict(string Barcode, int FirstRow, int SecondRow, string Name);

public sealed record ImportFailure(int RowNumber, string Reason);

/// <summary>
/// RFC 4180 reader: comma separated, double quotes, doubled quotes inside a quoted value, and newlines
/// inside quoted values, which is what the owner's file uses.
/// </summary>
public static class CsvReader
{
    public static List<List<string>> ReadAll(TextReader reader)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var hasField = false;

        while (true)
        {
            var next = reader.Read();
            if (next == -1)
            {
                break;
            }

            var character = (char)next;
            if (inQuotes)
            {
                if (character == '"')
                {
                    if (reader.Peek() == '"')
                    {
                        reader.Read();
                        field.Append('"');
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(character);
                }

                continue;
            }

            switch (character)
            {
                case '"':
                    inQuotes = true;
                    hasField = true;
                    break;
                case ',':
                    row.Add(field.ToString());
                    field.Clear();
                    hasField = true;
                    break;
                case '\r':
                    break;
                case '\n':
                    if (hasField || field.Length > 0 || row.Count > 0)
                    {
                        row.Add(field.ToString());
                        rows.Add(row);
                        row = [];
                        field.Clear();
                        hasField = false;
                    }

                    break;
                default:
                    field.Append(character);
                    hasField = true;
                    break;
            }
        }

        if (hasField || field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
