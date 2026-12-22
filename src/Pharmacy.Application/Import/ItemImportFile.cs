using System.Globalization;
using System.Text;

namespace Pharmacy.Application.Import;

/// <summary>
/// The owner's item file, parsed and classified once. The preview and the import both come through here,
/// so the numbers a pharmacist reads on the strip are the numbers the write produces: the same classifier
/// decides add, duplicate, conflict and error for both, and the pack-size reading that counts what came
/// with a size and what still needs one lives beside it.
/// </summary>
public static class ItemClassifier
{
    public const string AddStatus = "ADD";
    public const string DuplicateStatus = "DUPLICATE";
    public const string ConflictStatus = "CONFLICT";
    public const string ErrorStatus = "ERROR";

    /// <summary>A barcode on two rows is either refused (default) or imported and flagged; the owner decides.</summary>
    public const string BarcodeStore = "STORE";
    public const string BarcodeRefuse = "REFUSE";
    public const string BarcodeFlag = "FLAG";

    public static readonly string[] RequiredColumns = ["trade_name_en", "price"];

    public static string Classify(ImportRow row, KnownData known, Dictionary<string, int> seenBarcodes,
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


        }

        // The item's own code is what makes it the same item. A shared barcode is not: the second item on a
        // code the catalogue already holds is still a new item, and the policy above decides what its barcode
        // does.
        if (known.Skus is { Count: > 0 } skus && skus.Contains(row.Code!.Trim()))
        {
            row.Reason = $"Item {row.Code} is already in the catalogue.";
            return DuplicateStatus;
        }

        if (known.NameCompanyKeys.Contains(row.NameCompanyKey))
        {
            row.Reason = "An item with this name and company already exists.";
            return DuplicateStatus;
        }

        return AddStatus;
    }

    public static void CountPack(ImportRow row, ref int withPackSize, ref int needsPackSize,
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
}

    /// <summary>What the database already holds, so a row can be told apart from an item that is already there.</summary>
/// <summary>
/// What the catalogue already holds, for telling a new row from one that is already there. The item's own
/// code is the identity: a barcode is not, because one code can sit on two items - a distributor prints its
/// number on both pack sizes - and the owner's file does exactly that on 2,487 rows. Treating a known barcode
/// as "already imported" made the second item on a shared code disappear without an error.
/// </summary>
public sealed record KnownData(HashSet<string> Barcodes, HashSet<string> NameCompanyKeys, HashSet<string>? Skus = null);

public sealed class ImportRow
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
        /// not appear on the list of rows that do. A row that states how many pieces are inside is not one
        /// of these, whatever its form says: a cream in twelve sachets is twelve sachets to sell, so it
        /// belongs with the rows that came with a pack size and nowhere else. Counting it in both columns
        /// is what made the three figures add up to more rows than the file has.
        /// </summary>
        public bool IsSingleContainer =>
            FormKey is { } form && SingleContainerForms.Contains(form) && PiecesPerPack is not > 1;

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

        /// <summary>
        /// The opening quantity a row states, when the file has a quantity column. A file without one imports
        /// the catalogue and no stock, which is a catalogue that cannot be sold - so the column is read when it
        /// is there and the import says what it did with it.
        /// </summary>
        /// <summary>
        /// Whether the row says the item needs a prescription. The owner's file has no such column, and without
        /// one every item imports as over-the-counter - an antibiotic sells at the till because nobody could say
        /// otherwise. A column the file does have is read here, and the product screen can set it by hand.
        /// </summary>
        public bool PrescriptionRequired => FirstFlag("prescription_required", "rx", "rx_only", "prescription", "rx_required");

        private bool FirstFlag(params string[] columns)
        {
            foreach (var column in columns)
            {
                var text = Value(column).Trim().ToLowerInvariant();
                if (text is "1" or "true" or "yes" or "y" or "rx" or "required")
                {
                    return true;
                }
            }

            return false;
        }

        public decimal Quantity => FirstDecimal("quantity", "qty", "stock", "opening_stock", "opening_stock_qty");

        /// <summary>The expiry the row states for that opening stock, when it states one.</summary>
        public DateOnly? ExpiryDate => FirstDate("expiry", "expiry_date", "expiration_date", "exp");

        private decimal FirstDecimal(params string[] columns)
        {
            foreach (var column in columns)
            {
                var text = Value(column);
                if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) && value > 0)
                {
                    return value;
                }
            }

            return 0m;
        }

        private DateOnly? FirstDate(params string[] columns)
        {
            foreach (var column in columns)
            {
                var text = Value(column);
                if (DateOnly.TryParse(text, CultureInfo.InvariantCulture, out var date))
                {
                    return date;
                }

                if (DateTime.TryParse(text, CultureInfo.InvariantCulture, out var parsed))
                {
                    return DateOnly.FromDateTime(parsed);
                }
            }

            return null;
        }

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
