using System.Collections.ObjectModel;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Receiving;

public sealed class ReceivingLineItem(MedicineDto product) : ObservableObject
{
    private string _shelf = product.DefaultLocationCode ?? string.Empty;

    private string _batchNumber = "B" + CairoTime.Now.ToString("yyMM");
    private DateTime _expiryDate = CairoTime.Today.AddYears(2).ToDateTime(TimeOnly.MinValue);
    private decimal _quantity = 1;
    private decimal _unitCost;
    private decimal _discountAmount;
    private decimal _taxPercent;
    private SaleUnit? _selectedUnit;

    public Guid ProductId => product.Id;
    public string NameAr => product.NameAr;
    public string NameEn => product.NameEn;
    public string Sku => product.Sku;
    public decimal SellingPrice => product.SellingPrice;

    public string BatchNumber
    {
        get => _batchNumber;
        set => SetProperty(ref _batchNumber, value);
    }

    public DateTime ExpiryDate
    {
        get => _expiryDate;
        set => SetProperty(ref _expiryDate, value);
    }

    public decimal Quantity
    {
        get => _quantity;
        set
        {
            var clamped = value < 0 ? 0 : value;
            if (SetProperty(ref _quantity, clamped))
            {
                OnPropertyChanged(nameof(LineCost));
            }
        }
    }

    public decimal UnitCost
    {
        get => _unitCost;
        set
        {
            var clamped = value < 0 ? 0 : value;
            if (SetProperty(ref _unitCost, clamped))
            {
                OnPropertyChanged(nameof(LineCost));
            }
        }
    }

    public decimal LineCost => Math.Round(Quantity * UnitCost, 2, MidpointRounding.AwayFromZero);

    /// <summary>What the supplier takes off this line. It is the discount that decides the payable.</summary>
    public decimal DiscountAmount
    {
        get => _discountAmount;
        set
        {
            var clamped = value < 0 ? 0 : value;
            if (SetProperty(ref _discountAmount, clamped))
            {
                OnPropertyChanged(nameof(NetIncl));
                OnPropertyChanged(nameof(LineCost));
            }
        }
    }

    /// <summary>The tax rate already inside the price on the line, as the supplier prints it.</summary>
    public decimal TaxPercent
    {
        get => _taxPercent;
        set
        {
            var clamped = value < 0 ? 0 : value;
            if (SetProperty(ref _taxPercent, clamped))
            {
                OnPropertyChanged(nameof(NetIncl));
            }
        }
    }

    /// <summary>The line after its discount: what this line adds to what the pharmacy pays.</summary>
    public decimal NetIncl => Math.Round(Math.Max(0m, Quantity * UnitCost - DiscountAmount), 2, MidpointRounding.AwayFromZero);

    /// <summary>What the line is worth on the shelf at the public price, tax included.</summary>
    public decimal PublicIncl => Math.Round(Quantity * SellingPrice, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// The units this item can be received in, the pack first: a delivery arrives in boxes, and typing 3 for
    /// three boxes has to record three boxes, not three pieces. Empty until the screen has asked the catalogue.
    /// </summary>
    public ObservableCollection<SaleUnit> UnitOptions { get; } = [];

    public SaleUnit? SelectedUnit
    {
        get => _selectedUnit;
        set
        {
            if (SetProperty(ref _selectedUnit, value))
            {
                OnPropertyChanged(nameof(BaseQuantity));
                OnPropertyChanged(nameof(BaseUnitCost));
            }
        }
    }

    /// <summary>How many base pieces the typed quantity means.</summary>
    public decimal BaseQuantity => Math.Round(Quantity * (SelectedUnit?.Conversion ?? 1m), 3, MidpointRounding.AwayFromZero);

    /// <summary>The cost of one base piece, from the cost typed for the unit received.</summary>
    public decimal BaseUnitCost => SelectedUnit is { Conversion: > 0 } unit
        ? Math.Round(UnitCost / unit.Conversion, 4, MidpointRounding.AwayFromZero)
        : UnitCost;

    /// <summary>Fills the unit list and starts on the pack, the way a delivery is counted.</summary>
    public void SetUnits(IEnumerable<SaleUnit> units)
    {
        UnitOptions.Clear();
        foreach (var unit in units.OrderByDescending(unit => unit.Conversion))
        {
            UnitOptions.Add(unit);
        }

        if (UnitOptions.Count == 0)
        {
            // A catalogue entry with no units yet must not leave a blank picker: the receipt is counted in
            // pieces, and that is what the line records when the catalogue knows nothing else.
            var piece = Loc.Instance["column.piece"];
            UnitOptions.Add(new SaleUnit(Guid.Empty, piece, piece, 1m, true));
        }

        SelectedUnit = UnitOptions.FirstOrDefault();
    }

    public DateOnly Expiry => DateOnly.FromDateTime(ExpiryDate);

    /// <summary>
    /// Where this line is put away. It starts on the item's own default shelf and the receiver can change it
    /// line by line, because one delivery can land on several shelves.
    /// </summary>
    public string Shelf
    {
        get => _shelf;
        set => SetProperty(ref _shelf, value ?? string.Empty);
    }

    private decimal _bonus;

    /// <summary>The free units in a 3+1 offer. They are stock, and the paid cost is spread over them.</summary>
    public decimal Bonus
    {
        get => _bonus;
        set
        {
            var clamped = value < 0 ? 0 : value;
            if (SetProperty(ref _bonus, clamped))
            {
                OnPropertyChanged(nameof(ReceivedQuantity));
            }
        }
    }

    public decimal ReceivedQuantity => Quantity + Bonus;

    public string CurrentBalanceLabel => string.Empty;
}
