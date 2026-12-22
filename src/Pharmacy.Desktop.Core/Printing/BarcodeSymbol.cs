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

    /// <summary>
    /// Code 128's 106 eleven-module symbols: values 0 to 105, where 104 starts subset B and 105 starts
    /// subset C. The stop is thirteen modules and is appended whole, termination bar included.
    /// </summary>
    private static readonly string[] Code128Patterns =
    [
        "11011001100", "11001101100", "11001100110", "10010011000", "10010001100", "10001001100",
        "10011001000", "10011000100", "10001100100", "11001001000", "11001000100", "11000100100",
        "10110011100", "10011011100", "10011001110", "10111001100", "10011101100", "10011100110",
        "11001110010", "11001011100", "11001001110", "11011100100", "11001110100", "11101101110",
        "11101001100", "11100101100", "11100100110", "11101100100", "11100110100", "11100110010",
        "11011011000", "11011000110", "11000110110", "10100011000", "10001011000", "10001000110",
        "10110001000", "10001101000", "10001100010", "11010001000", "11000101000", "11000100010",
        "10110111000", "10110001110", "10001101110", "10111011000", "10111000110", "10001110110",
        "11101110110", "11010001110", "11000101110", "11011101000", "11011100010", "11011101110",
        "11101011000", "11101000110", "11100010110", "11101101000", "11101100010", "11100011010",
        "11101111010", "11001000010", "11110001010", "10100110000", "10100001100", "10010110000",
        "10010000110", "10000101100", "10000100110", "10110010000", "10110000100", "10011010000",
        "10011000010", "10000110100", "10000110010", "11000010010", "11001010000", "11110111010",
        "11000010100", "10001111010", "10100111100", "10010111100", "10010011110", "10111100100",
        "10011110100", "10011110010", "11110100100", "11110010100", "11110010010", "11011011110",
        "11011110110", "11110110110", "10101111000", "10100011110", "10001011110", "10111101000",
        "10111100010", "11110101000", "11110100010", "10111011110", "10111101110", "11101011110",
        "11110101110", "11010000100", "11010010000", "11010011100"
    ];

    public const int Code128StartB = 104;
    /// <summary>The stop character, thirteen modules including its termination bar.</summary>
    public const string Code128Stop = "1100011101011";

    /// <summary>
    /// Code 128 subset B: any printable ASCII string. Used for a code that is not an EAN-13, so an item
    /// whose barcode is CODE128, an internal code or a supplier's own string still prints bars.
    /// </summary>
    public static bool TryEncodeCode128(string? code, out string modules)
    {
        modules = string.Empty;
        if (string.IsNullOrEmpty(code))
        {
            return false;
        }

        foreach (var character in code)
        {
            if (character is < (char)32 or > (char)126)
            {
                return false;
            }
        }

        var values = new List<int> { Code128StartB };
        foreach (var character in code)
        {
            values.Add(character - 32);
        }

        var checksum = Code128StartB;
        for (var index = 0; index < code.Length; index++)
        {
            checksum += (index + 1) * (code[index] - 32);
        }

        values.Add(checksum % 103);

        var builder = new StringBuilder(values.Count * 11 + 2);
        foreach (var value in values)
        {
            builder.Append(Code128Patterns[value]);
        }

        builder.Append(Code128Stop);
        modules = builder.ToString();
        return true;
    }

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
