using System.Globalization;
using System.Windows.Data;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Converters;

/// <summary>Every money figure in a grid goes through the one formatter, so no column can drift from the strip.</summary>
public sealed class MoneyConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        decimal amount => Loc.Instance.FormatMoney(amount),
        double amount => Loc.Instance.FormatMoney((decimal)amount),
        float amount => Loc.Instance.FormatMoney((decimal)amount),
        int amount => Loc.Instance.FormatMoney(amount),
        _ => string.Empty
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
