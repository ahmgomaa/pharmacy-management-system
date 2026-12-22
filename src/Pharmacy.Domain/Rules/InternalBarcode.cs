using System.Globalization;

namespace Pharmacy.Domain.Rules;

/// <summary>
/// The barcode the pharmacy assigns itself to an item that came in without one. It is a real EAN-13:
/// the leading 2 is the GS1 range a store keeps for the codes it makes up, and the eleven digits behind
/// it are derived from the product id. The same item always gets the same code, so a label printed
/// last year still resolves today, and the check digit is the standard EAN-13 one.
/// </summary>
public static class InternalBarcode
{
    public const string BarcodeType = "INTERNAL";
    public const string Source = "GENERATED";

    private const long BodyModulus = 100_000_000_000L;
    private const long AttemptStride = 7919L;

    /// <summary>The code for a product. Later attempts only matter when the first one is already taken.</summary>
    public static string Create(Guid productId, int attempt = 0)
    {
        var body = (ProductNumber(productId) + (attempt * AttemptStride)) % BodyModulus;
        var twelve = "2" + body.ToString("D11", CultureInfo.InvariantCulture);
        return twelve + CheckDigit(twelve).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>True when the code is thirteen digits and the last one is the EAN-13 check digit of the first twelve.</summary>
    public static bool IsEan13(string? code)
    {
        if (code is null || code.Length != 13)
        {
            return false;
        }

        foreach (var character in code)
        {
            if (!char.IsAsciiDigit(character))
            {
                return false;
            }
        }

        return CheckDigit(code[..12]) == code[12] - '0';
    }

    /// <summary>The EAN-13 check digit of the twelve digits that precede it.</summary>
    public static int CheckDigit(string twelveDigits)
    {
        if (twelveDigits.Length != 12)
        {
            throw new ArgumentException("An EAN-13 check digit is computed over twelve digits.", nameof(twelveDigits));
        }

        var sum = 0;
        for (var index = 0; index < 12; index++)
        {
            var digit = twelveDigits[index] - '0';
            if (digit is < 0 or > 9)
            {
                throw new ArgumentException("An EAN-13 check digit is computed over digits only.", nameof(twelveDigits));
            }

            sum += index % 2 == 0 ? digit : digit * 3;
        }

        return (10 - (sum % 10)) % 10;
    }

    private static long ProductNumber(Guid productId)
    {
        // FNV-1a over the id's bytes: stable across processes, unlike string hashing, which is salted.
        var bytes = productId.ToByteArray();
        var hash = 14695981039346656037UL;
        foreach (var value in bytes)
        {
            hash ^= value;
            hash *= 1099511628211UL;
        }

        return (long)(hash % (ulong)BodyModulus);
    }
}
