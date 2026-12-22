namespace Pharmacy.Desktop.Core.Printing;

public enum LabelAlign
{
    Left,
    Center,
    Right
}

public sealed record LabelText(string Text, double XMm, double YMm, double WidthMm, double FontSizeMm, bool Bold,
    LabelAlign Align);

public sealed record LabelBar(double XMm, double WidthMm);

/// <summary>
/// Where every mark of a label sits, in millimetres from its top-left corner. Pure arithmetic, so the
/// arrangement can be checked without a printer, and the same numbers drive the preview and the paper.
/// </summary>
public sealed record BarcodeLabelLayout(
    double BarTopMm,
    double BarHeightMm,
    double ModuleWidthMm,
    IReadOnlyList<LabelBar> Bars,
    IReadOnlyList<LabelText> Texts)
{
    public const double QuietZoneMm = 2.2;
    public const double MarginMm = 1.5;

    private const double NameFontMm = 2.6;
    private const double NameLineOneMm = 1.2;
    private const double NameLineTwoMm = 4.3;
    private const double BarsTopMm = 8.0;
    private const double DigitsFontMm = 2.2;
    private const double PriceFontMm = 4.0;
    private const double AverageGlyphWidth = 0.52;

    public static BarcodeLabelLayout Build(BarcodeLabel label, LabelSpec spec)
    {
        var texts = new List<LabelText>();
        var innerWidth = spec.WidthMm - (MarginMm * 2);

        var lines = Wrap(label.Name, CharactersPerLine(innerWidth, NameFontMm), 2);
        if (lines.Count > 0)
        {
            texts.Add(new LabelText(lines[0], MarginMm, NameLineOneMm, innerWidth, NameFontMm, false, LabelAlign.Center));
        }

        if (lines.Count > 1)
        {
            texts.Add(new LabelText(lines[1], MarginMm, NameLineTwoMm, innerWidth, NameFontMm, false, LabelAlign.Center));
        }

        var bars = new List<LabelBar>();
        var moduleWidth = 0.0;
        if (BarcodeSymbol.TryEncodeEan13(label.Barcode, out var modules))
        {
            moduleWidth = (spec.WidthMm - (QuietZoneMm * 2)) / BarcodeSymbol.ModuleCount;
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
                    bars.Add(new LabelBar(QuietZoneMm + (runStart * moduleWidth), (index - runStart) * moduleWidth));
                    runStart = -1;
                }
            }
        }

        var barHeight = Math.Max(6, spec.HeightMm - BarsTopMm - 8.4);
        var digitsTop = spec.HeightMm - 8.2;
        texts.Add(new LabelText(label.Barcode, MarginMm, digitsTop, innerWidth, DigitsFontMm, false, LabelAlign.Center));

        var priceTop = spec.HeightMm - 5.4;
        texts.Add(new LabelText(label.PriceText, MarginMm, priceTop, innerWidth, PriceFontMm, true, LabelAlign.Center));

        return new BarcodeLabelLayout(BarsTopMm, barHeight, moduleWidth, bars, texts);
    }

    /// <summary>How many characters of a line fit, allowing for the average glyph of the bundled face.</summary>
    public static int CharactersPerLine(double widthMm, double fontMm) =>
        Math.Max(1, (int)Math.Floor(widthMm / (fontMm * AverageGlyphWidth)));

    /// <summary>Greedy word wrap; a word too long for a line is cut with an ellipsis on the last line.</summary>
    public static IReadOnlyList<string> Wrap(string? text, int charactersPerLine, int maxLines)
    {
        var lines = new List<string>();
        var words = (text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var current = string.Empty;

        foreach (var word in words)
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (candidate.Length <= charactersPerLine)
            {
                current = candidate;
                continue;
            }

            if (current.Length > 0)
            {
                lines.Add(current);
                current = string.Empty;
            }

            if (lines.Count == maxLines)
            {
                break;
            }

            current = word.Length <= charactersPerLine ? word : word[..charactersPerLine];
        }

        if (current.Length > 0 && lines.Count < maxLines)
        {
            lines.Add(current);
        }

        if (lines.Count == 0)
        {
            return lines;
        }

        var consumed = string.Join(" ", lines).Length;
        var total = string.Join(" ", words).Length;
        if (total > consumed && lines.Count == maxLines)
        {
            var last = lines[^1];
            lines[^1] = last.Length >= charactersPerLine
                ? last[..(charactersPerLine - 1)] + "…"
                : last + "…";
        }

        return lines;
    }
}
