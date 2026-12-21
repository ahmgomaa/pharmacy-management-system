using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Pharmacy.Desktop.Converters;

public sealed class BooleanToFlowDirectionConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is FlowDirection.RightToLeft;
}
