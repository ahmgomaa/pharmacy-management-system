using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Reports;

/// <summary>One row of the item sales report: an item, or a group of items that opens to show them.</summary>
public sealed class ItemSalesViewRow : ObservableObject
{
    private bool _isExpanded;

    public ItemSalesViewRow(ItemSalesRowDto? row, string label, Guid medicineId, decimal quantity, decimal value,
        decimal share, IReadOnlyList<ItemSalesViewRow>? children = null)
    {
        MedicineId = medicineId;
        Sku = row?.Sku ?? string.Empty;
        Label = label;
        NameEn = label;
        Quantity = quantity;
        Value = value;
        ShareLabel = share.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        IsItem = row is not null;
        Children = children ?? Array.Empty<ItemSalesViewRow>();
        IsGroup = Children.Count > 0;
    }

    public Guid MedicineId { get; }

    public string Sku { get; }

    public string Label { get; }

    public string NameEn { get; }

    public decimal Quantity { get; }

    public decimal Value { get; }

    public string ShareLabel { get; }

    public bool IsItem { get; }

    public bool IsGroup { get; }

    public IReadOnlyList<ItemSalesViewRow> Children { get; }

    public string Chevron => IsGroup ? (IsExpanded ? "\u25be" : "\u25b8") : string.Empty;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                OnPropertyChanged(nameof(Chevron));
            }
        }
    }
}
