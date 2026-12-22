using System.Globalization;
using System.Windows.Data;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Converters;

/// <summary>
/// A database code is not a word a pharmacist reads. The status and the controlled class are looked up in
/// the same strings the rest of the screen uses, so an unknown code falls back to the code itself rather
/// than to a blank cell.
/// </summary>
public sealed class ClinicalLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string code || string.IsNullOrWhiteSpace(code))
        {
            return "—";
        }

        var kind = parameter as string ?? "status";
        var key = (kind == "class" ? "controlled.class." : "prescription.status.")
                  + code.Trim().ToLowerInvariant();
        var text = Loc.Instance[key];
        return text == key ? code : text;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
