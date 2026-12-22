using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Receiving;

public sealed class ReceivingLineItem(MedicineDto product) : ObservableObject
{
    private string _shelf = product.DefaultLocationCode ?? string.Empty;

    private string _batchNumber = "B" + DateTime.Now.ToString("yyMM");
    private DateTime _expiryDate = DateTime.Today.AddYears(2);
    private decimal _quantity = 1;
    private decimal _unitCost;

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

    public string UnitLabel => "Piece";

    public string CurrentBalanceLabel => string.Empty;
}
