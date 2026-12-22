using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Sales;

public sealed class SaleLineItem(Guid productId, string nameAr, string nameEn, Guid batchId, string batchNumber,
    DateOnly expiryDate, decimal unitPrice, decimal units, int unitsPerPack) : ObservableObject
{
    private decimal _units = units;

    public Guid ProductId { get; } = productId;
    public string NameAr { get; } = nameAr;
    public string NameEn { get; } = nameEn;
    public Guid BatchId { get; } = batchId;

    /// <summary>The unit this line is sold in (a box, a strip, a piece); null means the base unit.</summary>
    public Guid? UnitId { get; init; }
    public string BatchNumber { get; } = batchNumber;
    public DateOnly ExpiryDate { get; } = expiryDate;
    public decimal UnitPrice { get; } = unitPrice;
    public int UnitsPerPack { get; } = unitsPerPack;

    public decimal Units
    {
        get => _units;
        set
        {
            if (SetProperty(ref _units, value < 0 ? 0 : value))
            {
                OnPropertyChanged(nameof(LineTotal));
            }
        }
    }

    public decimal LineTotal => Math.Round(UnitPrice * Units, 2, MidpointRounding.AwayFromZero);

    public string ExpiryLabel => ExpiryDate.ToString("yyyy-MM-dd");

    private decimal _onHand;

    public decimal OnHand
    {
        get => _onHand;
        init => _onHand = value;
    }

    public void SetOnHand(decimal value)
    {
        _onHand = value;
        OnPropertyChanged(nameof(OnHand));
    }

    public string Sku { get; init; } = string.Empty;

    public string Barcode => Sku;

    private int _lineNumber;

    public int LineNumber
    {
        get => _lineNumber;
        set => SetProperty(ref _lineNumber, value);
    }

    public string UnitLabel => "Piece";

    public decimal DiscountPercent => 0m;

    public decimal DiscountValue => 0m;

    public decimal ExtraCostValue => 0m;

    public decimal BonusCostValue => 0m;

    public string MinimumStockLabel => string.Empty;

    /// <summary>True when the item has nothing left on the shelf, so the grid can flag the line.</summary>
    public bool IsOutOfStock => OnHand <= 0;
}
