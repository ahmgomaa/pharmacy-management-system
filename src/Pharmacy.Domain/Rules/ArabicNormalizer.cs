using System.Text;
using System.Text.RegularExpressions;

namespace Pharmacy.Domain.Rules;

/// <summary>
/// Mirrors PostgreSQL function pms_normalize_arabic(TEXT) so in-memory checks
/// and database trigram indexes behave identically.
/// </summary>
public static partial class ArabicNormalizer
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespace();

    public static string Normalize(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var lower = input.ToLowerInvariant();
        var sb = new StringBuilder(lower.Length);

        foreach (var ch in lower)
        {
            switch (ch)
            {
                case 'أ':
                case 'إ':
                case 'آ':
                case 'ٱ':
                    sb.Append('ا');
                    break;
                case 'ى':
                    sb.Append('ي');
                    break;
                case 'ة':
                    sb.Append('ه');
                    break;
                case 'ؤ':
                    sb.Append('و');
                    break;
                case 'ئ':
                    sb.Append('ي');
                    break;
                case 'ً':
                case 'ٌ':
                case 'ٍ':
                case 'َ':
                case 'ُ':
                case 'ِ':
                case 'ّ':
                case 'ْ':
                    // Strip Arabic diacritics (tashkeel).
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }

        return MultiWhitespace().Replace(sb.ToString(), " ").Trim();
    }
}
