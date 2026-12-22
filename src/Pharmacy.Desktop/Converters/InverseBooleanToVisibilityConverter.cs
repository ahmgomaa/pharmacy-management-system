using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Pharmacy.Desktop.Converters;

/// <summary>Visible when the bound flag is false: an empty grid row shows no controls of its own.</summary>
public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility.Collapsed;
}
