using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Catalog;

public sealed class MedicineRow
{
    public MedicineRow(int number, MedicineDto medicine, Loc loc)
    {
        Number = number;
        Sku = medicine.Sku;
        NameAr = medicine.NameAr;
        NameEn = medicine.NameEn;
        GenericName = medicine.GenericName ?? string.Empty;
        Form = medicine.PharmaceuticalForm ?? string.Empty;
        Route = medicine.Route ?? string.Empty;
        UnitsPerPack = medicine.UnitsPerPack?.ToString() ?? string.Empty;
        Price = loc.FormatMoney(medicine.SellingPrice);
        Prescription = medicine.PrescriptionRequired ? loc["yes"] : loc["no"];
        Controlled = string.Equals(medicine.ControlledClass, "NONE", StringComparison.OrdinalIgnoreCase) ? loc["no"] : loc["yes"];
    }

    public int Number { get; }
    public string Sku { get; }
    public string NameAr { get; }
    public string NameEn { get; }
    public string GenericName { get; }
    public string Form { get; }
    public string Route { get; }
    public string UnitsPerPack { get; }
    public string Price { get; }
    public string Prescription { get; }
    public string Controlled { get; }
}
