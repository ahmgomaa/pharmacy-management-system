using System.Text;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Printing;

/// <summary>
/// The bars of an EAN-13, as the 95 modules the standard lays out: three guard modules, six left digits
/// encoded in the parity that spells out the first digit, the centre guard, six right digits and the end guard.
/// '1' is a bar and '0' is a space; the renderer turns them into rectangles.
/// </summary>
public static class BarcodeSymbol
{
    private static readonly string[] LeftOdd =
    [
        "0001101", "0011001", "0010011", "0111101", "0100011",
        "0110001", "0101111", "0111011", "0110111", "0001011"
    ];

    // Which of the six left digits are written in the even (G) parity. The pattern itself names the
    // first digit of the code, so a scanner reads thirteen digits back out of twelve encoded ones.
    private static readonly string[] LeftParity =
    [
        "LLLLLL", "LLGLGG", "LLGGLG", "LLGGGL", "LGLLGG",
        "LGGLLG", "LGGGLL", "LGLGLG", "LGLGGL", "LGGLGL"
    ];

    public const int ModuleCount = 95;

    /// <summary>The modules of an EAN-13, or false when the code is not one.</summary>
    public static bool TryEncodeEan13(string? code, out string modules)
    {
        modules = string.Empty;
        if (!InternalBarcode.IsEan13(code))
        {
            return false;
        }

        var builder = new StringBuilder(ModuleCount);
        builder.Append("101");

        var parity = LeftParity[code![0] - '0'];
        for (var index = 0; index < 6; index++)
        {
            var pattern = LeftOdd[code[1 + index] - '0'];
            builder.Append(parity[index] == 'G' ? Reverse(Complement(pattern)) : pattern);
        }

        builder.Append("01010");

        for (var index = 0; index < 6; index++)
        {
            builder.Append(Complement(LeftOdd[code[7 + index] - '0']));
        }

        builder.Append("101");
        modules = builder.ToString();
        return modules.Length == ModuleCount;
    }

    private static string Reverse(string pattern)
    {
        var characters = pattern.ToCharArray();
        Array.Reverse(characters);
        return new string(characters);
    }

    private static string Complement(string pattern)
    {
        var characters = pattern.ToCharArray();
        for (var index = 0; index < characters.Length; index++)
        {
            characters[index] = characters[index] == '1' ? '0' : '1';
        }

        return new string(characters);
    }
}
