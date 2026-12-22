using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Pharmacy.Desktop.Converters;

/// <summary>
/// Decides the flow direction from the content, not from the column: an Arabic cell reads right to left
/// even when the grid is in English, and an English cell reads left to right inside an Arabic screen.
/// </summary>
public sealed class TextFlowDirectionConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var text = value as string;
        if (string.IsNullOrWhiteSpace(text))
        {
            return FlowDirection.LeftToRight;
        }

        foreach (var character in text)
        {
            // Arabic, Arabic Supplement, Arabic Extended-A, Arabic Presentation Forms.
            if ((character >= 0x0600 && character <= 0x06FF) ||
                (character >= 0x0750 && character <= 0x077F) ||
                (character >= 0x08A0 && character <= 0x08FF) ||
                (character >= 0xFB50 && character <= 0xFDFF) ||
                (character >= 0xFE70 && character <= 0xFEFF))
            {
                return FlowDirection.RightToLeft;
            }

            if (char.IsLetter(character))
            {
                return FlowDirection.LeftToRight;
            }
        }

        return FlowDirection.LeftToRight;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
