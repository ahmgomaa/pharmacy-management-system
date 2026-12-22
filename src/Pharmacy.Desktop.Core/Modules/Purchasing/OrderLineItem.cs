using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Infrastructure;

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
    private string _batchNumber = "B" + DateTime.Now.ToString("yyMM");
    private DateTime _expiryDate = DateTime.Today.AddYears(2);
    private decimal _quantity = Math.Max(0m, line.Quantity - line.ReceivedQuantity);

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

    /// <summary>The receipt does not carry bonus quantity yet; the column stays visible and empty until it does.</summary>
    public string Bonus => "—";

    /// <summary>No shelf location on a receipt yet either, so the column is honest about it.</summary>
    public string ShelfLocation => "—";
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
