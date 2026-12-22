using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Returns;

public sealed class ReturnLineItem(SaleDetailLineDto line) : ObservableObject
{
    private decimal _quantity;
    private bool _restockable = true;

    public Guid SaleLineId => line.Id;
    public Guid ProductId => line.ProductId;
    public string NameAr => line.NameAr;
    public string NameEn => line.NameEn;
    public decimal SoldUnits => line.Units;
    public decimal UnitPrice => line.UnitPrice;
    public string SoldLabel => line.Units.ToString("0.###") + " x " + line.UnitPrice.ToString("0.00");

    public decimal Quantity
    {
        get => _quantity;
        set
        {
            var clamped = value < 0 ? 0 : value > SoldUnits ? SoldUnits : value;
            if (SetProperty(ref _quantity, clamped))
            {
                OnPropertyChanged(nameof(Refund));
            }
        }
    }

    public bool Restockable
    {
        get => _restockable;
        set => SetProperty(ref _restockable, value);
    }

    public decimal Refund => Math.Round(UnitPrice * Quantity, 2, MidpointRounding.AwayFromZero);
}
