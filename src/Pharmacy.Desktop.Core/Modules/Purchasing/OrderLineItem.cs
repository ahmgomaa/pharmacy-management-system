using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Purchasing;

/// <summary>One line being typed on a new purchase order: the product, how many and at what cost.</summary>
public sealed class NewOrderLine(MedicineDto product) : ObservableObject
{
    private decimal _quantity = 1;
    private decimal _unitCost = Math.Round(product.SellingPrice * 0.72m, 2, MidpointRounding.AwayFromZero);

    public Guid ProductId => product.Id;

    public string Sku => product.Sku;

    public string NameEn => product.NameEn;

    public string NameAr => product.NameAr;

    public decimal Quantity
    {
        get => _quantity;
        set
        {
            var clamped = value < 0 ? 0 : value;
            if (SetProperty(ref _quantity, clamped))
            {
                OnPropertyChanged(nameof(LineTotal));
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
                OnPropertyChanged(nameof(LineTotal));
            }
        }
    }

    public decimal LineTotal => Math.Round(Quantity * UnitCost, 2, MidpointRounding.AwayFromZero);
}

/// <summary>One line of an order as it is received: which batch it lands in, its expiry and how much arrives now.</summary>
public sealed class ReceiveLineItem(PurchaseOrderLineDto line) : ObservableObject
{
    private string _batchNumber = "B" + CairoTime.Now.ToString("yyMM");
    private DateTime _expiryDate = CairoTime.Today.AddYears(2).ToDateTime(TimeOnly.MinValue);
    private decimal _quantity = Math.Max(0m, line.Quantity - line.ReceivedQuantity);
    private decimal _bonusQuantity;
    private string _shelfLocation = string.Empty;

    public Guid LineId => line.LineId;

    public Guid ProductId => line.ProductId;

    public string ProductName => line.ProductName;

    public decimal Ordered => line.Quantity;

    public decimal AlreadyReceived => line.ReceivedQuantity;

    public decimal Remaining => line.Remaining;

    public decimal UnitCost => line.UnitCost;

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
                OnPropertyChanged(nameof(LineTotal));
            }
        }
    }

    public decimal LineTotal => Math.Round(Quantity * UnitCost, 2, MidpointRounding.AwayFromZero);

    public DateOnly Expiry => DateOnly.FromDateTime(ExpiryDate);

    /// <summary>Free units the distributor sent on top of the paid ones; they are stock but not ordered quantity.</summary>
    public decimal BonusQuantity
    {
        get => _bonusQuantity;
        set
        {
            var clamped = value < 0 ? 0 : value;
            if (SetProperty(ref _bonusQuantity, clamped))
            {
                OnPropertyChanged(nameof(TotalUnits));
            }
        }
    }

    /// <summary>The shelf the delivery goes on, which the server turns into a storage location for the branch.</summary>
    public string ShelfLocation
    {
        get => _shelfLocation;
        set => SetProperty(ref _shelfLocation, value);
    }

    public decimal TotalUnits => Quantity + BonusQuantity;
}

/// <summary>One line of a supplier return: the batch it comes out of, how many go back and the credit it earns.</summary>
public sealed class ReturnLineItem : ObservableObject
{
    private BatchDto? _selectedBatch;
    private decimal _quantity = 1;

    public ReturnLineItem(MedicineDto product, IReadOnlyList<BatchDto> batches)
    {
        ProductId = product.Id;
        Sku = product.Sku;
        ProductName = product.NameEn;
        Batches = new ObservableCollection<BatchDto>(batches);
        _selectedBatch = Batches.FirstOrDefault();
    }

    public ReturnLineItem(string sku, string productName, BatchDto batch, decimal quantity)
    {
        ProductId = batch.ProductId;
        Sku = sku;
        ProductName = productName;
        Batches = new ObservableCollection<BatchDto> { batch };
        _selectedBatch = batch;
        _quantity = quantity < 0 ? 0 : quantity;
    }

    public Guid ProductId { get; }

    public string Sku { get; }

    public string ProductName { get; }

    public ObservableCollection<BatchDto> Batches { get; }

    public BatchDto? SelectedBatch
    {
        get => _selectedBatch;
        set
        {
            if (SetProperty(ref _selectedBatch, value))
            {
                OnPropertyChanged(nameof(OnHand));
                OnPropertyChanged(nameof(Credit));
            }
        }
    }

    public decimal OnHand => _selectedBatch?.OnHand ?? 0m;

    public decimal Quantity
    {
        get => _quantity;
        set
        {
            var clamped = value < 0 ? 0 : value;
            if (SetProperty(ref _quantity, clamped))
            {
                OnPropertyChanged(nameof(Credit));
            }
        }
    }

    public decimal Credit => Math.Round(Quantity * (_selectedBatch?.UnitCost ?? 0m), 2, MidpointRounding.AwayFromZero);
}
