namespace Pharmacy.Domain.Rules;

public sealed record Gs1ParsedData(
    string? Gtin14,
    string? Ean13,
    DateOnly? ExpirationDate,
    string? ExpiryPrecision,
    string? BatchNumber,
    string? SerialNumber);

/// <summary>
/// Parses GS1 DataMatrix strings (prefix ]d2 and FNC1/GS separator 0x1D) for Egyptian EDA R3 readiness.
/// Extracts AI 01 (GTIN-14), AI 17 (Expiry YYMMDD, DD=00 => MONTH precision), AI 10 (Batch), AI 21 (Serial).
/// </summary>
public static class Gs1Parser
{
    private const char GroupSeparator = '\u001D';

    public static bool TryParse(string? rawInput, out Gs1ParsedData? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return false;
        }

        var s = rawInput.Trim();
        var hasSymbologyPrefix = s.StartsWith("]d2", StringComparison.Ordinal) || s.StartsWith("]C1", StringComparison.Ordinal);
        if (hasSymbologyPrefix)
        {
            s = s[3..];
        }

        // Only treat as GS1 if prefixed or clearly starting with AI 01 + 14 digits followed by another AI.
        if (!hasSymbologyPrefix && !(s.Length >= 18 && s.StartsWith("01", StringComparison.Ordinal) && s.AsSpan(2, 14).ToString().All(char.IsDigit)))
        {
            return false;
        }

        string? gtin14 = null;
        string? ean13 = null;
        DateOnly? expirationDate = null;
        string? expiryPrecision = null;
        string? batchNumber = null;
        string? serialNumber = null;

        var i = 0;
        while (i < s.Length)
        {
            if (s[i] == GroupSeparator)
            {
                i++;
                continue;
            }

            if (i + 2 > s.Length)
            {
                return false;
            }

            var ai = s.Substring(i, 2);
            i += 2;

            switch (ai)
            {
                case "01": // Fixed length: 14 digits
                    if (i + 14 > s.Length) return false;
                    gtin14 = s.Substring(i, 14);
                    if (!gtin14.All(char.IsDigit)) return false;
                    ean13 = gtin14.StartsWith('0') ? gtin14[1..] : null;
                    i += 14;
                    break;

                case "17": // Fixed length: YYMMDD (DD == 00 => MONTH precision)
                    if (i + 6 > s.Length) return false;
                    var yymmdd = s.Substring(i, 6);
                    if (!int.TryParse(yymmdd[..2], out var yy) ||
                        !int.TryParse(yymmdd.Substring(2, 2), out var mm) ||
                        !int.TryParse(yymmdd.Substring(4, 2), out var dd) ||
                        mm is < 1 or > 12)
                    {
                        return false;
                    }

                    var year = 2000 + yy;
                    if (dd == 0)
                    {
                        expirationDate = new DateOnly(year, mm, 1);
                        expiryPrecision = Rules.ExpiryPrecision.Month;
                    }
                    else
                    {
                        var maxDay = DateTime.DaysInMonth(year, mm);
                        if (dd < 1 || dd > maxDay) return false;
                        expirationDate = new DateOnly(year, mm, dd);
                        expiryPrecision = Rules.ExpiryPrecision.Day;
                    }

                    i += 6;
                    break;

                case "10": // Variable length up to GS separator or end
                    var batchEnd = s.IndexOf(GroupSeparator, i);
                    if (batchEnd < 0) batchEnd = s.Length;
                    batchNumber = s[i..batchEnd];
                    i = batchEnd;
                    break;

                case "21": // Variable length up to GS separator or end
                    var serialEnd = s.IndexOf(GroupSeparator, i);
                    if (serialEnd < 0) serialEnd = s.Length;
                    serialNumber = s[i..serialEnd];
                    i = serialEnd;
                    break;

                default:
                    // Skip unknown variable-length segment safely to next GS or stop.
                    var unknownEnd = s.IndexOf(GroupSeparator, i);
                    if (unknownEnd < 0)
                    {
                        i = s.Length;
                    }
                    else
                    {
                        i = unknownEnd;
                    }
                    break;
            }
        }

        if (gtin14 is null && batchNumber is null && expirationDate is null)
        {
            return false;
        }

        result = new Gs1ParsedData(gtin14, ean13, expirationDate, expiryPrecision, batchNumber, serialNumber);
        return true;
    }
}
