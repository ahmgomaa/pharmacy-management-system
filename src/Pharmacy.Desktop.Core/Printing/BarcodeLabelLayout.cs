namespace Pharmacy.Desktop.Core.Printing;

public enum Symbology
{
    None,
    Ean13,
    Code128
}

public enum LabelAlign
{
    Left,
    Center,
    Right
}

/// <summary>The six fields of the label, in the order the reference lays them out.</summary>
public enum LabelField
{
    CompanyName,
    Phone,
    Barcode,
    ItemCode,
    ExpireDate,
    Price,
    ItemName
}

public sealed record LabelText(string Text, double XMm, double YMm, double WidthMm, double HeightMm, double FontSizeMm,
    bool Bold, LabelAlign Align);

public sealed record LabelBar(double XMm, double WidthMm);

/// <summary>
/// Where every mark of a label sits, in millimetres from its top-left corner. The boxes are the
/// reference layout's, taken from a 3800 x 1040 design space and scaled onto the label the printer
/// holds, so a label is the same drawing at 40 mm and at 76 mm. Pure arithmetic: no printer, no
/// window, so the arrangement is checked by test rather than by eye.
/// </summary>
public sealed record BarcodeLabelLayout(
    IReadOnlyList<LabelFieldBox> Boxes,
    IReadOnlyList<LabelText> Texts,
    IReadOnlyList<LabelBar> Bars,
    double BarTopMm,
    double BarHeightMm,
    double ModuleWidthMm,
    bool IsScannable = true,
    string Problem = "")
{
    public const double DesignWidth = 3800;
    public const double DesignHeight = 1040;
    public const double QuietZoneUnits = 40;

    private const double CompanyNameFontRatio = 0.62;
    private const double FieldFontRatio = 0.56;

    /// <summary>The narrowest bar a scanner reads reliably, in millimetres. Below this the label is refused.</summary>
    public const double MinimumModuleWidthMm = 0.25;
    private const double ItemCodeFontRatio = 0.72;
    private const double ItemNameFontRatio = 0.92;

    /// <summary>The smallest a name may be set before it is cut with an ellipsis instead.</summary>
    public const double MinimumTextMm = 1.5;

    /// <summary>The pharmacy name never goes below this, however long the item name is.</summary>
    public const double MinimumCompanyNameMm = 1.8;

    /// <summary>How much larger the item name stays than the pharmacy name, whatever the name's length.</summary>
    private const double ItemNameDominance = 1.18;

    /// <summary>The item name takes two lines at most, so a long name stays readable.</summary>
    public const int ItemNameLines = 2;
    private const double AverageGlyphWidth = 0.62;
    private const double BoldGlyphWidth = 0.72;
    private const double FitSafety = 0.94;

    /// <summary>The reference layout, exactly as given: nothing overlaps and nothing leaves the label.</summary>
    public static readonly IReadOnlyList<LabelFieldBox> ReferenceBoxes =
    [
        new(LabelField.CompanyName, 60, 10, 2600, 260),
        new(LabelField.Phone, 2700, 40, 1040, 200),
        new(LabelField.Barcode, 60, 290, 3680, 300),
        // The item name takes the bottom band at Y 850 with H 190. The row above ends there, so it
        // starts at 610 instead of 620: the same fields, ten units higher, clear of the name's band.
        new(LabelField.ItemCode, 60, 610, 1300, 240),
        new(LabelField.ExpireDate, 1420, 610, 900, 240),
        new(LabelField.Price, 2400, 610, 1340, 240),
        new(LabelField.ItemName, 60, 850, 3680, 190)
    ];

    public static BarcodeLabelLayout Build(BarcodeLabel label, LabelSpec spec) => Build(label, spec, ReferenceBoxes);

    /// <summary>The same drawing, on the boxes the terminal stores instead of the reference's.</summary>
    public static BarcodeLabelLayout Build(BarcodeLabel label, LabelSpec spec, IReadOnlyList<LabelFieldBox> fields)
    {
        var scaleX = spec.WidthMm / DesignWidth;
        var scaleY = spec.HeightMm / DesignHeight;

        var boxes = fields
            .Select(box => new LabelFieldBox(box.Field, box.X * scaleX, box.Y * scaleY, box.Width * scaleX, box.Height * scaleY))
            .ToList();

        var texts = new List<LabelText>();
        var bars = new List<LabelBar>();
        var scannable = true;
        var problem = string.Empty;
        var barTop = 0.0;
        var barHeight = 0.0;
        var moduleWidth = 0.0;

        foreach (var box in boxes)
        {
            switch (box.Field)
            {
                case LabelField.Barcode:
                {
                    // Bars only for EAN-13: the whole box is the symbol, with no digits under it.
                    barTop = box.Y;
                    barHeight = box.Height;
                    // The label carries the item's own code, always: an international barcode stays on the
                    // record and is never printed. Code 128 carries it, and the Item Code line below is the
                    // same characters, so no digits are drawn under the bars.
                    var printedCode = label.PrintedCode;
                    var symbology = BarcodeSymbol.TryEncodeCode128(printedCode, out var modules)
                        ? Symbology.Code128
                        : Symbology.None;

                    if (symbology == Symbology.None)
                    {
                        scannable = false;
                        problem = (label.Name.Length > 0 ? label.Name : label.Sku) +
                                  " has a code that cannot be printed as a barcode: " +
                                  (printedCode.Length == 0 ? "it has no code." : "\"" + printedCode + "\".");
                        break;
                    }

                    barTop = box.Y;
                    barHeight = box.Height;

                    {
                        var quiet = QuietZoneUnits * scaleX;
                        moduleWidth = (box.Width - (quiet * 2)) / modules.Length;
                        if (moduleWidth < MinimumModuleWidthMm)
                        {
                            // Fitting the bars inside the box is not enough: below the scan floor the
                            // label would print and then refuse to read, which is worse than no label.
                            scannable = false;
                            problem = (label.Name.Length > 0 ? label.Name : label.Sku) +
                                      " has a code too long for a " + spec.SizeLabel + " label: " +
                                      printedCode.Length + " characters need bars " +
                                      (moduleWidth * 1000).ToString("0", System.Globalization.CultureInfo.InvariantCulture) +
                                      " µm wide, and a scanner needs " +
                                      (MinimumModuleWidthMm * 1000).ToString("0", System.Globalization.CultureInfo.InvariantCulture) +
                                      " µm.";
                            bars.Clear();
                            moduleWidth = 0;
                            break;
                        }

                        var runStart = -1;
                        for (var index = 0; index <= modules.Length; index++)
                        {
                            var isBar = index < modules.Length && modules[index] == '1';
                            if (isBar && runStart < 0)
                            {
                                runStart = index;
                            }
                            else if (!isBar && runStart >= 0)
                            {
                                bars.Add(new LabelBar(box.X + quiet + (runStart * moduleWidth), (index - runStart) * moduleWidth));
                                runStart = -1;
                            }
                        }
                    }

                    break;
                }

                case LabelField.CompanyName:
                    texts.Add(Fit(box.Field, label.CompanyName, box, box.Y, box.Height,
                        box.Height * CompanyNameFontRatio, true, LabelAlign.Center));
                    break;

                case LabelField.Phone:
                    texts.Add(Fit(box.Field, label.Phone, box, box.Y, box.Height,
                        box.Height * FieldFontRatio, false, LabelAlign.Right));
                    break;

                case LabelField.ItemCode:
                    // The code the bars carry, written out: the item's own code, not the supplier's.
                    texts.Add(Fit(box.Field, label.PrintedCode, box, box.Y, box.Height,
                        box.Height * ItemCodeFontRatio, true, LabelAlign.Left));
                    break;

                case LabelField.ExpireDate:
                    texts.Add(Fit(box.Field, MonthAndYear(label.ExpireDate), box, box.Y, box.Height,
                        box.Height * FieldFontRatio, false, LabelAlign.Left));
                    break;

                case LabelField.Price:
                    texts.Add(Fit(box.Field, label.PriceText, box, box.Y, box.Height,
                        box.Height * FieldFontRatio, true, LabelAlign.Right));
                    break;

                case LabelField.ItemName:
                {
                    // One line, sized to the band and shrunk until it fits the width; below the smallest
                    // readable size it ends in an ellipsis rather than wrapping onto a second line.
                    texts.Add(FitName(label.Name, box, box.Height * ItemNameFontRatio));
                    break;
                }
            }
        }

        // The item name is the line the eye should land on after the barcode. A long name shrinks to fit
        // its box, so the pharmacy name is held below it rather than allowed to overtake it.
        var itemNameText = texts.FirstOrDefault(text => text.Text.Length > 0 && IsItemName(text, boxes));
        if (itemNameText is not null)
        {
            var ceiling = Math.Max(itemNameText.FontSizeMm / ItemNameDominance, MinimumCompanyNameMm);
            for (var index = 0; index < texts.Count; index++)
            {
                var text = texts[index];
                if (!IsCompanyName(text, boxes) || text.FontSizeMm <= ceiling)
                {
                    continue;
                }

                texts[index] = text with { FontSizeMm = ceiling };
            }
        }

        return new BarcodeLabelLayout(boxes, texts, bars, barTop, barHeight, moduleWidth, scannable, problem);
    }

    /// <summary>
    /// One line in a box: the font starts from the box's height and shrinks until the text is inside the
    /// box's width, so a long company or item name cannot reach into the field beside it.
    /// </summary>
    private static LabelText Fit(LabelField field, string? text, LabelFieldBox box, double yMm, double heightMm,
        double startFontMm, bool bold, LabelAlign align)
    {
        var value = text ?? string.Empty;
        var font = Math.Max(0.5, startFontMm);

        if (value.Length > 0)
        {
            var glyph = bold ? BoldGlyphWidth : AverageGlyphWidth;
            var estimated = value.Length * font * glyph;
            if (estimated > 0)
            {
                font = Math.Max(0.5, Math.Min(font, font * box.Width * FitSafety / estimated));
            }
        }

        return new LabelText(value, box.X, yMm, box.Width, heightMm, font, bold, align);
    }

    /// <summary>
    /// The item name on one line: the band's height sets the starting size, the width decides the rest.
    /// A name that will not fit at the smallest readable size is cut and ends in an ellipsis, so it can
    /// never spill into the field beside it or wrap onto a second line.
    /// </summary>
    private static LabelText FitName(string? name, LabelFieldBox box, double startFontMm)
    {
        var value = name ?? string.Empty;
        var widestFont = value.Length == 0
            ? startFontMm
            : box.Width * FitSafety / (value.Length * BoldGlyphWidth);
        var font = Math.Max(MinimumTextMm, Math.Min(startFontMm, widestFont));

        if (value.Length > 0 && EstimatedWidth(value, font) > box.Width)
        {
            var keep = Math.Max(1, (int)Math.Floor(box.Width * FitSafety / (font * BoldGlyphWidth)) - 1);
            value = value[..Math.Min(value.Length, keep)].TrimEnd() + "…";
        }

        return new LabelText(value, box.X, box.Y, box.Width, box.Height, font, true, LabelAlign.Center);
    }

    /// <summary>
    /// Greedy word wrap for one field: words are added while the line still fits the box at the given
    /// font, and a word is never split. The last allowed line takes whatever is left, so no word is lost
    /// or repeated.
    /// </summary>
    public static IReadOnlyList<string> WrapByWord(string? text, double widthMm, double fontMm, int maxLines)
    {
        var words = (text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var index = 0;

        while (index < words.Length && lines.Count < maxLines)
        {
            var current = words[index++];
            while (index < words.Length && EstimatedWidth(current + " " + words[index], fontMm) <= widthMm)
            {
                current = current + " " + words[index++];
            }

            if (lines.Count == maxLines - 1 && index < words.Length)
            {
                current = current + " " + string.Join(" ", words[index..]);
                index = words.Length;
            }

            lines.Add(current);
        }

        return lines;
    }

    private static bool IsCompanyName(LabelText text, IReadOnlyList<LabelFieldBox> boxes) =>
        boxes.Any(box => box.Field == LabelField.CompanyName && Math.Abs(box.X - text.XMm) < 0.0001 &&
                         Math.Abs(box.Y - text.YMm) < 0.0001);

    private static bool IsItemName(LabelText text, IReadOnlyList<LabelFieldBox> boxes) =>
        boxes.Any(box => box.Field == LabelField.ItemName && Math.Abs(box.X - text.XMm) < 0.0001 &&
                         Math.Abs(box.Y - text.YMm) < 0.0001);

    /// <summary>
    /// The expiry as the label carries it: month and year, MM/yyyy. A date typed as yyyy-MM-dd is
    /// converted; anything else is printed as it stands.
    /// </summary>
    public static string MonthAndYear(string? expireDate)
    {
        var value = (expireDate ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return string.Empty;
        }

        return DateTime.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var date)
            ? date.ToString("MM/yyyy", System.Globalization.CultureInfo.InvariantCulture)
            : value;
    }

    /// <summary>The estimated width of a line at a font size, in millimetres. Used to fit and to test.</summary>
    public static double EstimatedWidth(string? text, double fontMm) =>
        (text?.Length ?? 0) * fontMm * AverageGlyphWidth;

    /// <summary>How many characters of a line fit, allowing for the average glyph of the face.</summary>
    public static int CharactersPerLine(double widthMm, double fontMm) =>
        Math.Max(1, (int)Math.Floor(widthMm / (fontMm * AverageGlyphWidth)));
}
