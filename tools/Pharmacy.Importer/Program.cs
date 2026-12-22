using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Infrastructure.Persistence;

// Loads the owner's item file into a database that has no server in front of it.
//
// The till talks to PostgreSQL directly, so on a machine installed from docs/windows-install.md there
// is no API to post the file to. This tool is that step for such a machine: same columns, same
// classification, same rows written as POST /products/import writes them (see
// src/Pharmacy.Api/Controllers/ProductImportController.cs - the two must agree, so a change to the
// rules belongs in both).
//
//   dotnet run --project tools/Pharmacy.Importer -- --file stock.csv --dry-run
//   dotnet run --project tools/Pharmacy.Importer -- --file stock.csv
//
// Columns: trade_name_en and price are required, product_id is the item's own code, and
// primary_barcode, company, category, dosage_form, route, strength, pack_size, trade_name_ar,
// ingredients and the description columns are used when present.
//
// Three more columns are this tool's own, for the day a pharmacy starts: quantity, cost and expiry.
// A row that carries a quantity also gets an opening batch and its stock, so the till can sell the
// item straight away instead of showing a catalogue the shop cannot sell from. Without a cost the
// opening batch is valued at the selling price; the expiry defaults to two years from today.
//
// It is idempotent: a row whose barcode or name+company is already in the catalogue is a DUPLICATE
// and is skipped, so running the same file twice adds nothing the second time.

const string AddStatus = "ADD";
const string DuplicateStatus = "DUPLICATE";
const string ConflictStatus = "CONFLICT";
const string ErrorStatus = "ERROR";

string? ArgValue(string name)
{
    var index = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
    return index >= 0 && args.Length > index + 1 && !args[index + 1].StartsWith("--", StringComparison.Ordinal)
        ? args[index + 1]
        : null;
}

var filePath = ArgValue("--file") ?? args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
var dryRun = args.Any(a => string.Equals(a, "--dry-run", StringComparison.OrdinalIgnoreCase));
var barcodePolicy = (ArgValue("--barcode-policy") ?? "STORE").ToUpperInvariant();

if (string.IsNullOrWhiteSpace(filePath))
{
    Console.Error.WriteLine("import: no file given. Pass --file <path to the .csv>.");
    return 2;
}

if (!File.Exists(filePath))
{
    Console.Error.WriteLine($"import: {filePath} does not exist.");
    return 2;
}

if (barcodePolicy is not ("STORE" or "REFUSE" or "FLAG"))
{
    Console.Error.WriteLine($"import: --barcode-policy {barcodePolicy} is not STORE, REFUSE or FLAG.");
    return 2;
}

var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
    ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(connectionString).Options;
await using var db = new PmsDbContext(options);

if (!await db.Database.CanConnectAsync())
{
    Console.Error.WriteLine($"import: cannot reach the database at {connectionString}. Is PostgreSQL running?");
    return 4;
}

List<List<string>> rows;
using (var reader = new StreamReader(filePath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
{
    rows = CsvReader.ReadAll(reader);
}

if (rows.Count == 0)
{
    Console.Error.WriteLine("import: the file is empty.");
    return 2;
}

var header = rows[0].Select(column => column.Trim().TrimStart('\uFEFF').ToLowerInvariant()).ToList();
var missing = new[] { "trade_name_en", "price" }.Where(column => !header.Contains(column)).ToList();
if (missing.Count > 0)
{
    Console.Error.WriteLine($"import: the file has no {string.Join(", ", missing)} column.");
    return 2;
}

Console.WriteLine($"import: {Path.GetFileName(filePath)} - {rows.Count - 1} row(s), {header.Count} column(s)");

// What is already in the catalogue, read once: barcodes and name+company keys, exactly the two
// things that make a row a duplicate.
var knownBarcodes = new HashSet<string>(
    await db.Database.SqlQuery<string>($"SELECT barcode AS \"Value\" FROM medicine_barcodes").ToListAsync(),
    StringComparer.Ordinal);
var knownNames = new HashSet<string>(
    await db.Database.SqlQuery<string>($"""
        SELECT lower(m.name_en) || '|' || coalesce(lower(manufacturer.name), '') AS "Value"
        FROM medicines m
        LEFT JOIN manufacturers manufacturer ON manufacturer.id = m.manufacturer_id
        """).ToListAsync(),
    StringComparer.Ordinal);

var seenBarcodes = new Dictionary<string, int>(StringComparer.Ordinal);
var counts = new Dictionary<string, int> { [AddStatus] = 0, [DuplicateStatus] = 0, [ConflictStatus] = 0, [ErrorStatus] = 0 };
var failures = new List<string>();
var conflicts = new List<string>();
var needsPackSize = new List<string>();

string Classify(ImportRow row)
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
            conflicts.Add($"row {row.RowNumber}: barcode {row.Barcode} is also on row {firstRow}");
            row.Reason = $"Barcode {row.Barcode} is also on row {firstRow}.";

            if (barcodePolicy == "REFUSE")
            {
                return ConflictStatus;
            }

            if (barcodePolicy == "FLAG")
            {
                row.DropBarcode = true;
            }
        }

        seenBarcodes[row.Barcode] = row.RowNumber;

        if (knownBarcodes.Contains(row.Barcode))
        {
            row.Reason = $"Barcode {row.Barcode} already belongs to an item.";
            return DuplicateStatus;
        }
    }

    if (knownNames.Contains(row.NameCompanyKey))
    {
        row.Reason = "An item with this name and company already exists.";
        return DuplicateStatus;
    }

    return AddStatus;
}

var toAdd = new List<ImportRow>();
for (var index = 1; index < rows.Count; index++)
{
    var row = new ImportRow(header, rows[index], index + 1);
    var status = Classify(row);
    counts[status]++;
    if (status == AddStatus)
    {
        toAdd.Add(row);
        if (row.NeedsPackSize)
        {
            needsPackSize.Add($"row {row.RowNumber}: {row.Name}");
        }
    }
    else if (status == ErrorStatus)
    {
        failures.Add($"row {row.RowNumber}: {row.Reason}");
    }
}

Console.WriteLine($"import: {counts[AddStatus]} to add, {counts[DuplicateStatus]} already there, "
    + $"{counts[ConflictStatus]} refused (shared barcode), {counts[ErrorStatus]} with a bad row");

foreach (var failure in failures.Take(20))
{
    Console.WriteLine($"  {failure}");
}

foreach (var conflict in conflicts.Take(20))
{
    Console.WriteLine($"  {conflict}");
}

if (needsPackSize.Count > 0)
{
    Console.WriteLine($"import: {needsPackSize.Count} item(s) come with no pack size; a pharmacist gives them one later");
    foreach (var item in needsPackSize.Take(10))
    {
        Console.WriteLine($"  {item}");
    }
}

if (dryRun)
{
    Console.WriteLine("import: dry run - nothing was written.");
    return 0;
}

if (counts[AddStatus] == 0)
{
    Console.WriteLine("import: nothing to add; the catalogue already has these items.");
    return 0;
}

var taxRateId = await DefaultTaxRateAsync(db);
var added = 0;
var failedToWrite = 0;
var stocked = 0;
var branchId = await MainBranchAsync(db);

foreach (var row in toAdd)
{
    try
    {
        await AddAsync(db, row, taxRateId, branchId);
        added++;
        if (row.Quantity is > 0)
        {
            stocked++;
        }
    }
    catch (Exception exception)
    {
        failedToWrite++;
        var reason = exception.GetBaseException().Message;
        Console.Error.WriteLine($"import: row {row.RowNumber} ({row.Name}) failed: {reason}");
    }
}

Console.WriteLine($"import: {added} item(s) added to the catalogue"
    + (stocked > 0 ? $", {stocked} with opening stock" : string.Empty)
    + (failedToWrite > 0 ? $", {failedToWrite} could not be written" : string.Empty));

// A file that imports cleanly is a success; rows the tool refused are reported above and are not
// errors of the install.
return failedToWrite > 0 ? 1 : 0;

static async Task<Guid> DefaultTaxRateAsync(PmsDbContext db)
{
    var id = await db.Database.SqlQuery<Guid?>($"""
        SELECT id AS "Value" FROM tax_rates WHERE is_active ORDER BY effective_from DESC LIMIT 1
        """).SingleOrDefaultAsync();

    if (id is not null)
    {
        return id.Value;
    }

    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
        VALUES ('IMPORT0', 'Import default', 'افتراضي', 0, DATE '2020-01-01')
        ON CONFLICT (tax_code, effective_from) DO NOTHING
        """);

    return await db.Database.SqlQuery<Guid>($"""
        SELECT id AS "Value" FROM tax_rates WHERE tax_code = 'IMPORT0' LIMIT 1
        """).SingleAsync();
}

static async Task<Guid?> MainBranchAsync(PmsDbContext db) =>
    await db.Database.SqlQuery<Guid?>($"""
        SELECT id AS "Value" FROM branches
        WHERE is_active
        ORDER BY (code = 'MAIN') DESC, name_en
        LIMIT 1
        """).SingleOrDefaultAsync();

static async Task AddAsync(PmsDbContext db, ImportRow row, Guid taxRateId, Guid? branchId)
{
    // One row, one transaction. A row writes the medicine, its units, its barcode, its ingredients and
    // its opening batch; if the last of those fails after the medicine is in, a retry would see the
    // name and barcode already there, call the row a duplicate and leave a half-made item behind.
    await using var transaction = await db.Database.BeginTransactionAsync();
    var sku = row.Code!.Trim();
    short? unitsPerPack = row.PiecesPerPack is > 1 ? (short)row.PiecesPerPack.Value : null;
    var manufacturerId = await ResolveManufacturerAsync(db, row.Company);
    var categoryId = await ResolveCategoryAsync(db, row.Category);
    var route = await ResolveRouteAsync(db, row.Route);

    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO medicines (sku, name_en, name_ar, generic_name, dosage, pharmaceutical_form, route,
                               units_per_pack, description_en, description_ar, dosage_instructions_ar,
                               tax_rate_id, selling_price, previous_price, category_id, manufacturer_id, data_source)
        VALUES ({sku}, {row.Name}, {row.NameAr ?? string.Empty}, {row.Ingredients}, {row.Strength},
                {row.Form}, {route}, {unitsPerPack}, {row.DescriptionEn}, {row.DescriptionAr},
                {row.DosingAr}, {taxRateId}, {row.Price}, NULL, {categoryId}, {manufacturerId}, 'owner_file')
        """);

    var medicineId = await db.Database.SqlQuery<Guid>($"""
        SELECT id AS "Value" FROM medicines WHERE sku = {sku} LIMIT 1
        """).SingleAsync();

    var piecesPerPack = unitsPerPack ?? 1;
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO medicine_units (id, medicine_id, unit_name_en, unit_name_ar, conversion_to_base,
                                    is_base_unit, is_default_sale_unit, is_default_purchase_unit)
        VALUES ({Guid.NewGuid()}, {medicineId}, 'Piece', 'قطعة', 1, TRUE, {piecesPerPack == 1}, {piecesPerPack == 1})
        ON CONFLICT (medicine_id, unit_name_en) DO NOTHING
        """);

    if (piecesPerPack > 1)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_units (id, medicine_id, unit_name_en, unit_name_ar, conversion_to_base,
                                        is_base_unit, is_default_sale_unit, is_default_purchase_unit)
            VALUES ({Guid.NewGuid()}, {medicineId}, 'Box', 'علبة', {piecesPerPack}, FALSE, TRUE, TRUE)
            ON CONFLICT (medicine_id, unit_name_en) DO NOTHING
            """);
    }

    if (!string.IsNullOrWhiteSpace(row.Barcode) && !row.DropBarcode)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_barcodes (medicine_id, barcode, source, is_primary)
            VALUES ({medicineId}, {row.Barcode}, 'OWNER_FILE', TRUE)
            ON CONFLICT (medicine_id, barcode) DO NOTHING
            """);
    }

    foreach (var ingredient in row.IngredientNames)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ingredients (name) VALUES ({ingredient}) ON CONFLICT (name) DO NOTHING
            """);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO medicine_ingredients (medicine_id, ingredient_id, strength)
            SELECT {medicineId}, id, {row.Strength} FROM ingredients WHERE name = {ingredient}
            ON CONFLICT (medicine_id, ingredient_id) DO NOTHING
            """);
    }

    if (row.Quantity is > 0 && branchId is { } branch)
    {
        // The opening batch: one batch per item, so the till has something to take the pieces from.
        // The date is the row's own expiry when the file carries one, otherwise two years out - the
        // shelf life a pharmacy would expect to see on a fresh pack, and editable in Purchasing.
        var expiry = row.Expiry ?? DateOnly.FromDateTime(DateTime.Today.AddYears(2));
        var cost = row.Cost ?? row.Price;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO batches (medicine_id, batch_number, expiration_date, expiry_precision,
                                 effective_unit_cost, source_document, status)
            VALUES ({medicineId}, 'OPENING', {expiry}, 'DAY', {cost}, 'opening stock import', 'ACTIVE')
            ON CONFLICT (medicine_id, batch_number, expiration_date) DO NOTHING
            """);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved)
            SELECT {branch}, b.id, {row.Quantity!.Value}, 0
            FROM batches b
            WHERE b.medicine_id = {medicineId} AND b.batch_number = 'OPENING'
            ON CONFLICT (branch_id, batch_id) DO NOTHING
            """);
    }

    await transaction.CommitAsync();
}

static async Task<Guid?> ResolveManufacturerAsync(PmsDbContext db, string? value)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        return null;
    }

    var name = value.Trim();
    var existing = await db.Database.SqlQuery<Guid?>($"""
        SELECT id AS "Value" FROM manufacturers WHERE lower(name) = lower({name}) LIMIT 1
        """).SingleOrDefaultAsync();
    if (existing is not null)
    {
        return existing;
    }

    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO manufacturers (name) VALUES ({name}) ON CONFLICT (name) DO NOTHING
        """);

    return await db.Database.SqlQuery<Guid?>($"""
        SELECT id AS "Value" FROM manufacturers WHERE lower(name) = lower({name}) LIMIT 1
        """).SingleOrDefaultAsync();
}

static async Task<Guid?> ResolveCategoryAsync(PmsDbContext db, string? value)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        return null;
    }

    var name = value.Trim();
    var found = await db.Database.SqlQuery<Guid?>($"""
        SELECT id AS "Value" FROM categories WHERE lower(name_en) = lower({name}) LIMIT 1
        """).SingleOrDefaultAsync();
    if (found is not null)
    {
        return found;
    }

    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO categories (name_en) VALUES ({name})
        """);

    return await db.Database.SqlQuery<Guid?>($"""
        SELECT id AS "Value" FROM categories WHERE lower(name_en) = lower({name}) LIMIT 1
        """).SingleOrDefaultAsync();
}

static async Task<string?> ResolveRouteAsync(PmsDbContext db, string? value)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        return null;
    }

    var code = value.Trim();
    return await db.Database.SqlQuery<string?>($"""
        SELECT code AS "Value" FROM medicine_routes WHERE lower(code) = lower({code}) LIMIT 1
        """).SingleOrDefaultAsync();
}

/// <summary>One row of the owner's file, read by column name.</summary>
internal sealed class ImportRow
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
    /// The pieces in a pack, but only when the row itself states them: the leading count in pack_size
    /// ("20 tabs"), otherwise a count in the name when pack_size is empty. A volume or a strength is
    /// not a count ("120 ml", "5 mg").
    /// </summary>
    public int? PiecesPerPack => PackCountFromPackSize ?? PackCountFromName;

    public int? PackCountFromPackSize => FirstCount(PackSizeText);

    public int? PackCountFromName => FirstCount(Name);

    private static readonly Regex CountInPackSize = new(
        @"^\s*(\d{1,4})\s*(tab|tabs|tablet|tablets|cap|caps|caplet|caplets|capsule|capsules|sachet|sachets|supp|suppositor(y|ies)|lozenge|lozenges|pill|pills|piece|pieces|pcs)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex CountInName = new(
        @"(\d{1,4})\s*(tab|tabs|tablet|tablets|cap|caps|caplet|caplets|capsule|capsules|f\.?c\.?\s*tabs?)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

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

    public decimal Price =>
        decimal.TryParse(Value("price"), NumberStyles.Number, CultureInfo.InvariantCulture, out var price) ? price : 0m;

    /// <summary>How many units the pharmacy is starting with, when the file says so.</summary>
    public decimal? Quantity =>
        decimal.TryParse(Value("quantity"), NumberStyles.Number, CultureInfo.InvariantCulture, out var quantity)
            && quantity > 0
            ? quantity
            : null;

    /// <summary>What the pack cost, for margin reports; the selling price stands in when it is absent.</summary>
    public decimal? Cost =>
        decimal.TryParse(Value("cost"), NumberStyles.Number, CultureInfo.InvariantCulture, out var cost) && cost >= 0
            ? cost
            : null;

    public DateOnly? Expiry =>
        DateOnly.TryParse(Value("expiry"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry)
            ? expiry
            : null;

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

/// <summary>
/// RFC 4180 reader: comma separated, double quotes, doubled quotes inside a quoted value, and newlines
/// inside quoted values, which is what the owner's file uses. Same reader as the API's.
/// </summary>
internal static class CsvReader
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
