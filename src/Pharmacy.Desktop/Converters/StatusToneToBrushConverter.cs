using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Converters;

/// <summary>
/// Turns a status line's kind into the colour it is painted in. The only place the four colours are decided:
/// a refusal is the error red, a warning the amber the stock screens use, success the green they use for a
/// healthy shelf, and a note the ordinary text colour. Every dialog's status line binds this, so a success
/// cannot be painted red by one screen's copy of the rule.
/// </summary>
public sealed class StatusToneToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var tone = value is StatusTone given ? given : StatusTone.Refusal;
        var key = tone switch
        {
            StatusTone.Success => "SuccessBrush",
            StatusTone.Warning => "WarningBrush",
            StatusTone.Neutral => "TextBrush",
            _ => "ErrorBrush"
        };

        return System.Windows.Application.Current?.TryFindResource(key) as Brush ?? Brushes.Black;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException("A status line's colour is not edited from the screen.");
}
