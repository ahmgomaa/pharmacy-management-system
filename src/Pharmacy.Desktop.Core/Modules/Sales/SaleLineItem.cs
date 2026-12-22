using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Sales;

/// <summary>One way to sell the item: a piece, a strip or a box, and how many pieces it holds.</summary>
public sealed record SaleUnitOption(Guid Id, string Name, decimal Conversion, bool IsBase);

public sealed class SaleLineItem(Guid productId, string nameAr, string nameEn, Guid batchId, string batchNumber,
    DateOnly expiryDate, decimal unitPrice, decimal units, int unitsPerPack) : ObservableObject
{
    private decimal _units = units;

    public Guid ProductId { get; } = productId;
    public string NameAr { get; } = nameAr;
    public string NameEn { get; } = nameEn;
    public Guid BatchId { get; } = batchId;
    public string BatchNumber { get; } = batchNumber;
    public DateOnly ExpiryDate { get; } = expiryDate;
    public decimal BaseUnitPrice { get; } = unitPrice;

    private SaleUnitOption _selectedUnit = new(Guid.Empty, "Piece", 1m, true);

    public SaleUnitOption SelectedUnit
    {
        get => _selectedUnit;
        set
        {
            if (value is null || value == _selectedUnit)
            {
                return;
            }

            // Keep the physical amount the same when the unit changes: two boxes become forty-eight pieces.
            var baseUnits = _units * _selectedUnit.Conversion;
            _selectedUnit = value;
            OnPropertyChanged();
            _units = value.Conversion <= 0 ? baseUnits : Math.Round(baseUnits / value.Conversion, 3, MidpointRounding.AwayFromZero);
            OnPropertyChanged(nameof(Units));
            OnPropertyChanged(nameof(UnitPrice));
            OnPropertyChanged(nameof(LineTotal));
            OnPropertyChanged(nameof(UnitLabel));
            OnPropertyChanged(nameof(BalanceLabel));
        }
    }

    public IReadOnlyList<SaleUnitOption> UnitOptions { get; private set; } = [new(Guid.Empty, "Piece", 1m, true)];

    /// <summary>
    /// A new line starts on the pack, not the piece: the customer asks for a box and the price printed on it
    /// is the pack price. The operator can switch to a piece in the Unit cell and the shown price follows.
    /// </summary>
    public void SetUnits(IReadOnlyList<SaleUnitOption> options, bool preferPack = false)
    {
        if (options.Count == 0)
        {
            return;
        }

        var keep = preferPack
            ? options.OrderByDescending(option => option.Conversion).First()
            : options.FirstOrDefault(option => option.Conversion == _selectedUnit.Conversion) ?? options[0];
        UnitOptions = options;
        _selectedUnit = keep;
        OnPropertyChanged(nameof(UnitOptions));
        OnPropertyChanged(nameof(SelectedUnit));
        OnPropertyChanged(nameof(UnitPrice));
        OnPropertyChanged(nameof(LineTotal));
        OnPropertyChanged(nameof(UnitLabel));
        OnPropertyChanged(nameof(SelectedUnitName));
        OnPropertyChanged(nameof(UnitNames));
        OnPropertyChanged(nameof(BalanceLabel));
    }

    public decimal UnitPrice => Math.Round(BaseUnitPrice * SelectedUnit.Conversion, 2, MidpointRounding.AwayFromZero);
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
        OnPropertyChanged(nameof(BalanceLabel));
    }

    public string Sku { get; init; } = string.Empty;

    public string Barcode => Sku;

    private int _lineNumber;

    public int LineNumber
    {
        get => _lineNumber;
        set => SetProperty(ref _lineNumber, value);
    }

    public string UnitLabel => SelectedUnit.Name;

    /// <summary>The picker works on names, which render the same in every theme.</summary>
    public IReadOnlyList<string> UnitNames => UnitOptions.Select(option => option.Name).ToList();

    public string SelectedUnitName
    {
        get => SelectedUnit.Name;
        set
        {
            var option = UnitOptions.FirstOrDefault(candidate => candidate.Name == value);
            if (option is not null)
            {
                SelectedUnit = option;
            }
        }
    }

    /// <summary>On-hand in pieces, always: a cashier reading "52" next to "1 Box" needs no arithmetic.</summary>
    public string BalanceLabel => _onHand.ToString("0.###");

    public decimal DiscountPercent => 0m;

    public decimal DiscountValue => 0m;

    public decimal ExtraCostValue => 0m;

    public decimal BonusCostValue => 0m;

    public string MinimumStockLabel => string.Empty;

    /// <summary>True when the item has nothing left on the shelf, so the grid can flag the line.</summary>
    public bool IsOutOfStock => OnHand <= 0;
}
