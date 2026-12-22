using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Sales;

/// <summary>One row of the point-of-sale entry grid: either a filled sale line or an empty row waiting for a code.</summary>
public sealed class SaleEntryRow : ObservableObject
{
    private string _code = string.Empty;
    private string? _error;
    private SaleLineItem? _line;

    public SaleLineItem? Line
    {
        get => _line;
        private set
        {
            if (SetProperty(ref _line, value))
            {
                RaiseLineChanged();
            }
        }
    }

    public bool IsEmpty => _line is null;

    public string Code
    {
        get => _code;
        set
        {
            if (SetProperty(ref _code, value))
            {
                Error = null;
            }
        }
    }

    public string NameEn => _line?.NameEn ?? string.Empty;
    public string UnitLabel => _line?.UnitLabel ?? string.Empty;
    public string ExpiryLabel => _line?.ExpiryLabel ?? string.Empty;
    public string PriceLabel => _line is null ? string.Empty : _line.UnitPrice.ToString("0.00");
    public string BalanceLabel => _line?.BalanceLabel ?? string.Empty;

    public IReadOnlyList<SaleUnitOption> UnitOptions => _line?.UnitOptions ?? [];

    public IReadOnlyList<string> UnitNames => _line?.UnitNames ?? [];

    public string SelectedUnitName
    {
        get => _line?.SelectedUnitName ?? string.Empty;
        set
        {
            if (_line is null)
            {
                return;
            }

            _line.SelectedUnitName = value;
            RaiseLineChanged();
        }
    }

    public SaleUnitOption? SelectedUnit
    {
        get => _line?.SelectedUnit;
        set
        {
            if (_line is null || value is null)
            {
                return;
            }

            _line.SelectedUnit = value;
            RaiseLineChanged();
        }
    }
    /// <summary>Empty on an empty row, so the grid shows nothing rather than a zero.</summary>
    public string QuantityText
    {
        get => _line is null ? string.Empty : Quantity.ToString("0.###");
        set
        {
            if (_line is null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                Quantity = 0;
                return;
            }

            if (decimal.TryParse(value, out var parsed))
            {
                Quantity = parsed;
            }
        }
    }

    public string TotalLabel => _line is null ? string.Empty : _line.LineTotal.ToString("0.00");

    public decimal Quantity
    {
        get => _line?.Units ?? 0m;
        set
        {
            if (_line is null)
            {
                return;
            }

            _line.Units = value;
            OnPropertyChanged(nameof(Quantity));
        OnPropertyChanged(nameof(QuantityText));
            OnPropertyChanged(nameof(TotalLabel));
            RowChanged?.Invoke();
        }
    }

    public string? Error
    {
        get => _error;
        set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(_error);

    public event Action? RowChanged;

    public void Fill(SaleLineItem line)
    {
        _code = line.Sku;
        OnPropertyChanged(nameof(Code));
        Error = null;
        Line = line;
    }

    public void Clear()
    {
        _code = string.Empty;
        OnPropertyChanged(nameof(Code));
        Error = null;
        Line = null;
    }

    private void RaiseLineChanged()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(NameEn));
        OnPropertyChanged(nameof(UnitLabel));
        OnPropertyChanged(nameof(ExpiryLabel));
        OnPropertyChanged(nameof(PriceLabel));
        OnPropertyChanged(nameof(BalanceLabel));
        OnPropertyChanged(nameof(UnitOptions));
        OnPropertyChanged(nameof(SelectedUnit));
        OnPropertyChanged(nameof(UnitNames));
        OnPropertyChanged(nameof(SelectedUnitName));
        OnPropertyChanged(nameof(TotalLabel));
        OnPropertyChanged(nameof(Quantity));
        // The cell read QuantityText while the row was still empty; without this it keeps the empty string
        // and the counter sees a line with no quantity.
        OnPropertyChanged(nameof(QuantityText));
    }
}
