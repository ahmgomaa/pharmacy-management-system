using System.Globalization;

namespace Pharmacy.Domain.Rules;

/// <summary>
/// How a stored code is written on a label. The catalogue's own codes are plain integers, and a label
/// reading "1" or "38728" looks like a price or a shelf tag, so they print with a fixed prefix and six
/// digits: PH-000001 to PH-038728. The stored value is never changed; this is only what is printed and
/// what a scanner sends back, and the API resolves both forms.
/// </summary>
public static class BarcodeFormats
{
    public const string InternalPrefix = "PH-";
    private const int InternalDigits = 6;

    /// <summary>The code as the label prints it and the bars carry it.</summary>
    public static string ForPrint(string? code)
    {
        var value = (code ?? string.Empty).Trim();
        if (value.Length == 0 || !value.All(char.IsAsciiDigit) || value.Length > 18)
        {
            return value;
        }

        // Leading zeros are not part of the number, so "00038728" and "38728" print the same way.
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            number > 999_999)
        {
            return value;
        }

        return InternalPrefix + number.ToString("D" + InternalDigits, CultureInfo.InvariantCulture);
    }

    /// <summary>The stored value a printed code stands for, or null when it is already the stored value.</summary>
    public static string? ForLookup(string? printedCode)
    {
        var value = (printedCode ?? string.Empty).Trim();
        if (!value.StartsWith(InternalPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var digits = value[InternalPrefix.Length..];
        if (digits.Length == 0 || digits.Length > InternalDigits || !digits.All(char.IsAsciiDigit))
        {
            return null;
        }

        return int.Parse(digits, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
    }
}
