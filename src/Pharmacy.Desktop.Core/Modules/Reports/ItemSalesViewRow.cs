using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Reports;

/// <summary>One row of the item sales report, by item or rolled up by category or supplier.</summary>
public sealed class ItemSalesViewRow(ItemSalesRowDto? row, string label, Guid medicineId, decimal quantity, decimal value, decimal share)
{
    public Guid MedicineId { get; } = medicineId;

    public string Sku { get; } = row?.Sku ?? string.Empty;

    public string Label { get; } = label;

    public string NameEn { get; } = label;

    public decimal Quantity { get; } = quantity;

    public decimal Value { get; } = value;

    public string ShareLabel { get; } = share.ToString("0.0", CultureInfo.InvariantCulture) + "%";

    public bool IsItem { get; } = row is not null;
}
