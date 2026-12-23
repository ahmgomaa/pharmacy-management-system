using System.Globalization;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Products;

/// <summary>
/// The product dialog. It edits the fields the API accepts on PUT /products/{id} and sends the
/// row version it was opened with, so a product changed by someone else is refused instead of
/// silently overwritten.
/// </summary>
public sealed class ProductEditViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly ProductGateway? _gateway;
    private readonly Loc _loc;
    private readonly Guid _id;
    private readonly int _rowVersion;
    private readonly decimal _originalPrice;
    private string _priceChangeReason = string.Empty;
    private string _sku = string.Empty;
    private string _nameEn = string.Empty;
    private string _nameAr = string.Empty;
    private string _genericName = string.Empty;
    private string _dosageForm = string.Empty;
    private string _unitsPerPack = string.Empty;
    private string _minimumStock = "0";
    private string? _minimumStockError;
    private string _sellingPrice = string.Empty;
    private bool _requiresRx;
    private string _controlSchedule = "NONE";
    private string _defaultLocationCode = string.Empty;
    private bool _isActive = true;
    private string? _statusMessage;
    private string? _skuError;
    private string? _nameError;
    private string? _nameArError;
    private string? _priceError;
    private string? _unitsError;
    private bool _isBusy;

    public ProductEditViewModel(IApiClient apiClient, Loc loc, ProductEditDto product,
        ProductGateway? gateway = null)
    {
        _apiClient = apiClient;
        _gateway = gateway;
        _loc = loc;
        _id = product.Id;
        _rowVersion = product.RowVersion;
        _originalPrice = product.SellingPrice;

        ControlScheduleOptions = BuildControlScheduleOptions(loc);

        _sku = product.Sku;
        _nameEn = product.NameEn;
        _nameAr = product.NameAr;
        _genericName = product.GenericName ?? string.Empty;
        _dosageForm = product.DosageForm ?? string.Empty;
        _unitsPerPack = product.UnitsPerPack?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _minimumStock = product.MinimumStock.ToString("0.###", CultureInfo.InvariantCulture);
        _sellingPrice = product.SellingPrice.ToString("0.00", CultureInfo.InvariantCulture);
        _requiresRx = product.RequiresRx;
        _controlSchedule = string.IsNullOrWhiteSpace(product.ControlSchedule) ? "NONE" : product.ControlSchedule!;
        _isActive = product.IsActive;
        _defaultLocationCode = product.DefaultLocationCode ?? string.Empty;

        SaveCommand = new AsyncRelayCommand(async () => await SaveAsync(), () => !IsBusy);
        CancelCommand = new RelayCommand(() => Cancelled?.Invoke());
    }

    /// <summary>A blank editor for a new item. The code is the one the API says is next, and it prints on the label.</summary>
    public static ProductEditViewModel ForNew(IApiClient apiClient, Loc loc, string suggestedSku) =>
        new(apiClient, loc, suggestedSku);

    private ProductEditViewModel(IApiClient apiClient, Loc loc, string suggestedSku)
    {
        _apiClient = apiClient;
        _loc = loc;
        _id = Guid.Empty;
        _rowVersion = 0;
        _originalPrice = 0m;
        ControlScheduleOptions = BuildControlScheduleOptions(loc);
        _sku = suggestedSku;
        _controlSchedule = "NONE";

        SaveCommand = new AsyncRelayCommand(SaveAsync);
        CancelCommand = new RelayCommand(() => Cancelled?.Invoke());
    }

    /// <summary>True while the dialog is writing a product that does not exist yet.</summary>
    public bool IsNew => _id == Guid.Empty;

    public event Action<ProductEditDto>? Saved;

    public event Action? Cancelled;

    public AsyncRelayCommand SaveCommand { get; }

    public RelayCommand CancelCommand { get; }

    public string Title => IsNew ? _loc["product.new"] : _loc["product.edit"];

    public Guid Id => _id;

    public int RowVersion => _rowVersion;

    /// <summary>The shelf this item lives on by default; the receiving grid prefills it from here.</summary>
    public string DefaultLocationCode
    {
        get => _defaultLocationCode;
        set => SetProperty(ref _defaultLocationCode, value);
    }

    public string Sku
    {
        get => _sku;
        set => SetProperty(ref _sku, value);
    }

    public string NameEn
    {
        get => _nameEn;
        set => SetProperty(ref _nameEn, value);
    }

    public string NameAr
    {
        get => _nameAr;
        set => SetProperty(ref _nameAr, value);
    }

    public string GenericName
    {
        get => _genericName;
        set => SetProperty(ref _genericName, value);
    }

    public string DosageForm
    {
        get => _dosageForm;
        set => SetProperty(ref _dosageForm, value);
    }

    /// <summary>
    /// The level the shortages list watches: an item at or under this number is one the pharmacy has to buy.
    /// It saves with the rest of the product, in the same write, so the field cannot be edited on a screen
    /// whose save goes nowhere.
    /// </summary>
    public string MinimumStock
    {
        get => _minimumStock;
        set
        {
            if (SetProperty(ref _minimumStock, value))
            {
                MinimumStockError = null;
            }
        }
    }

    public string? MinimumStockError
    {
        get => _minimumStockError;
        private set
        {
            if (SetProperty(ref _minimumStockError, value))
            {
                OnPropertyChanged(nameof(HasMinimumStockError));
            }
        }
    }

    public bool HasMinimumStockError => !string.IsNullOrEmpty(_minimumStockError);

    public string UnitsPerPack
    {
        get => _unitsPerPack;
        set => SetProperty(ref _unitsPerPack, value);
    }

    public string SellingPrice
    {
        get => _sellingPrice;
        set
        {
            if (SetProperty(ref _sellingPrice, value))
            {
                OnPropertyChanged(nameof(RequiresPriceReason));
                PriceReasonError = null;
            }
        }
    }

    /// <summary>Why the price is changing. Only asked for, and only required, when the price actually moves.</summary>
    public string PriceChangeReason
    {
        get => _priceChangeReason;
        set
        {
            if (SetProperty(ref _priceChangeReason, value))
            {
                PriceReasonError = null;
                OnPropertyChanged(nameof(HasPriceReasonError));
            }
        }
    }

    /// <summary>Only an edit asks why the price moved; a new item has no earlier price.</summary>
    public bool RequiresPriceReason => !IsNew
                                       && decimal.TryParse(SellingPrice, NumberStyles.Any, CultureInfo.InvariantCulture, out var price)
                                       && price != _originalPrice;

    private string? _priceReasonError;

    public string? PriceReasonError
    {
        get => _priceReasonError;
        private set
        {
            if (SetProperty(ref _priceReasonError, value))
            {
                OnPropertyChanged(nameof(HasPriceReasonError));
            }
        }
    }

    public bool HasPriceReasonError => !string.IsNullOrWhiteSpace(PriceReasonError);

    public bool RequiresRx
    {
        get => _requiresRx;
        set => SetProperty(ref _requiresRx, value);
    }

    /// <summary>
    /// The control schedule as a value and the words a person reads. The raw constant ('SCHEDULE_2')
    /// is what the API stores; it is never what the form shows.
    /// </summary>
    public IReadOnlyList<ControlScheduleOption> ControlScheduleOptions { get; }

    public string ControlSchedule
    {
        get => _controlSchedule;
        set
        {
            if (SetProperty(ref _controlSchedule, value))
            {
                OnPropertyChanged(nameof(SelectedControlSchedule));
            }
        }
    }

    /// <summary>The option the dropdown shows; setting it writes the constant the API expects.</summary>
    public ControlScheduleOption? SelectedControlSchedule
    {
        get => ControlScheduleOptions.FirstOrDefault(option => option.Value == _controlSchedule)
               ?? ControlScheduleOptions[0];
        set
        {
            if (value is not null)
            {
                ControlSchedule = value.Value;
            }
        }
    }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);

    public string? SkuError
    {
        get => _skuError;
        private set
        {
            if (SetProperty(ref _skuError, value))
            {
                OnPropertyChanged(nameof(HasSkuError));
            }
        }
    }

    public bool HasSkuError => !string.IsNullOrWhiteSpace(SkuError);

    public string? NameError
    {
        get => _nameError;
        private set
        {
            if (SetProperty(ref _nameError, value))
            {
                OnPropertyChanged(nameof(HasNameError));
            }
        }
    }

    public bool HasNameError => !string.IsNullOrWhiteSpace(NameError);

    public string? NameArError
    {
        get => _nameArError;
        private set
        {
            if (SetProperty(ref _nameArError, value))
            {
                OnPropertyChanged(nameof(HasNameArError));
            }
        }
    }

    public bool HasNameArError => !string.IsNullOrWhiteSpace(NameArError);

    public string? PriceError
    {
        get => _priceError;
        private set
        {
            if (SetProperty(ref _priceError, value))
            {
                OnPropertyChanged(nameof(HasPriceError));
            }
        }
    }

    public bool HasPriceError => !string.IsNullOrWhiteSpace(PriceError);

    public string? UnitsError
    {
        get => _unitsError;
        private set
        {
            if (SetProperty(ref _unitsError, value))
            {
                OnPropertyChanged(nameof(HasUnitsError));
            }
        }
    }

    public bool HasUnitsError => !string.IsNullOrWhiteSpace(UnitsError);

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Validates the form and, when it is sound, writes the product. True means the dialog can close.</summary>
    public async Task<bool> SaveAsync()
    {
        ClearErrors();
        if (!Validate(out var units, out var price))
        {
            return false;
        }

        if (RequiresPriceReason && string.IsNullOrWhiteSpace(PriceChangeReason))
        {
            PriceReasonError = _loc["product.error.priceReason"];
            return false;
        }

        IsBusy = true;
        try
        {
            var write = new ProductWrite(
                IsNew ? null : _id,
                Sku.Trim(),
                NameEn.Trim(),
                NameAr.Trim(),
                Blank(GenericName),
                Blank(DosageForm),
                units,
                price,
                RequiresRx,
                string.IsNullOrWhiteSpace(ControlSchedule) ? "NONE" : ControlSchedule.Trim(),
                IsActive,
                _rowVersion,
                RequiresPriceReason ? PriceChangeReason.Trim() : null,
                Blank(DefaultLocationCode),
                decimal.TryParse(string.IsNullOrWhiteSpace(MinimumStock) ? "0" : MinimumStock, NumberStyles.Number,
                    CultureInfo.InvariantCulture, out var minimumStock)
                    ? minimumStock
                    : 0m);

            // The database answers this when the terminal has one; the server is only the fallback for a
            // copy that still points at one.
            var result = _gateway is null
                ? await _apiClient.SaveProductAsync(write, CancellationToken.None)
                : await _gateway.SaveAsync(write, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                if (string.Equals(result.Error?.Code, "DUPLICATE_SKU", StringComparison.OrdinalIgnoreCase))
                {
                    SkuError = _loc["product.error.codeTaken"];
                    return false;
                }

                // status-tone: refusals only - every message this screen writes is a refusal or a warning, which is the
                // tone these have always been drawn in; a save or a note must name its tone instead of relying on this.
                StatusMessage = string.Equals(result.Error?.Code, "ROW_VERSION_CONFLICT", StringComparison.OrdinalIgnoreCase)
                    ? _loc["product.error.conflict"]
                    : result.Error?.Message ?? _loc["product.error.save"];
                return false;
            }

            StatusMessage = null;
            Saved?.Invoke(result.Value);
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The four schedules the database accepts, each with the words the form shows.</summary>
    private static IReadOnlyList<ControlScheduleOption> BuildControlScheduleOptions(Loc loc) => new[]
    {
        new ControlScheduleOption("NONE", loc["product.control.none"]),
        new ControlScheduleOption("SCHEDULE_1", loc["product.control.schedule1"]),
        new ControlScheduleOption("SCHEDULE_2", loc["product.control.schedule2"]),
        new ControlScheduleOption("SCHEDULE_3", loc["product.control.schedule3"]),
        new ControlScheduleOption("PSYCHOTROPIC", loc["product.control.psychotropic"])
    };

    private bool Validate(out int? units, out decimal price)
    {
        units = null;
        price = 0m;
        var valid = true;

        if (string.IsNullOrWhiteSpace(Sku))
        {
            SkuError = _loc["product.error.sku"];
            valid = false;
        }

        if (string.IsNullOrWhiteSpace(NameEn))
        {
            NameError = _loc["product.error.name"];
            valid = false;
        }

        if (string.IsNullOrWhiteSpace(NameAr))
        {
            NameArError = _loc["product.error.nameAr"];
            valid = false;
        }

        if (!decimal.TryParse(SellingPrice, NumberStyles.Number, CultureInfo.InvariantCulture, out price) || price < 0)
        {
            PriceError = _loc["product.error.price"];
            valid = false;
        }

        if (!decimal.TryParse(string.IsNullOrWhiteSpace(MinimumStock) ? "0" : MinimumStock, NumberStyles.Number,
                CultureInfo.InvariantCulture, out var minimum) || minimum < 0m)
        {
            MinimumStockError = _loc["product.error.minimum"];
            valid = false;
        }

        if (!string.IsNullOrWhiteSpace(UnitsPerPack))
        {
            if (!int.TryParse(UnitsPerPack, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pack) || pack <= 0)
            {
                UnitsError = _loc["product.error.pack"];
                valid = false;
            }
            else
            {
                units = pack;
            }
        }

        return valid;
    }

    private void ClearErrors()
    {
        StatusMessage = null;
        SkuError = null;
        NameError = null;
        NameArError = null;
        PriceError = null;
        UnitsError = null;
        PriceReasonError = null;
        MinimumStockError = null;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// One row of the control-schedule dropdown: the stored constant and the words beside it. ToString is
/// the words, because the dropdown's closed box renders the item itself, not just its label.
/// </summary>
public sealed record ControlScheduleOption(string Value, string Label)
{
    public override string ToString() => Label;
}
