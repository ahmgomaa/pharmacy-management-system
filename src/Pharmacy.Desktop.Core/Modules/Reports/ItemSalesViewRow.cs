using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Reports;

/// <summary>One row of the item sales report, with its share of the range's value already worked out.</summary>
public sealed class ItemSalesViewRow(ItemSalesRowDto row, decimal share)
{
    public Guid MedicineId { get; } = row.MedicineId;

    public string Sku { get; } = row.Sku;

    public string NameEn { get; } = row.NameEn;

    public string NameAr { get; } = row.NameAr;

    public decimal Quantity { get; } = row.Quantity;

    public decimal Value { get; } = row.Value;

    public string ShareLabel { get; } = share.ToString("0.0", CultureInfo.InvariantCulture) + "%";
}
