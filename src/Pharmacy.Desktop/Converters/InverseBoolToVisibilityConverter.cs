using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Pharmacy.Desktop.Converters;

/// <summary>Shows an element while a flag is false, for a row that is still waiting for its code.</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
