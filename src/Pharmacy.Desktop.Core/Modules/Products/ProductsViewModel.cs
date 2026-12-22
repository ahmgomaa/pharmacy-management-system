using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Products;

/// <summary>
/// The catalogue and the batches of the selected item. Consumption comes from
/// GET /products/consumption, which computes the 30 and 90 day windows from sale lines net of
/// returns every time it is read, so the screen never shows a cached counter.
/// </summary>
public sealed class ProductsViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private bool _sortByConsumption;
    private string? _statusMessage;
    private bool _isBusy;
    private ConsumptionDto? _selected;
    private string _selectedTitle = string.Empty;
    private string _selectedPriceChange = string.Empty;

    public ProductsViewModel(IApiClient apiClient, Loc loc)
    {
        _apiClient = apiClient;
        _loc = loc;

        Products = new ObservableCollection<ConsumptionDto>();
        Batches = new ObservableCollection<BatchDto>();
        SearchCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        SortCommand = new RelayCommand(() =>
        {
            SortByConsumption = !SortByConsumption;
            _ = LoadAsync();
        });
        EditCommand = new AsyncRelayCommand(EditSelectedAsync, () => _selected is not null && !IsBusy);
    }

    /// <summary>Raised with a prepared editor; the view shows it as a modal dialog.</summary>
    public event Action<ProductEditViewModel>? EditRequested;

    public ObservableCollection<ConsumptionDto> Products { get; }

    public ObservableCollection<BatchDto> Batches { get; }

    public AsyncRelayCommand SearchCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand SortCommand { get; }

    public AsyncRelayCommand EditCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public bool SortByConsumption
    {
        get => _sortByConsumption;
        private set
        {
            if (SetProperty(ref _sortByConsumption, value))
            {
                OnPropertyChanged(nameof(SortLabel));
            }
        }
    }

    public string SortLabel => _sortByConsumption ? _loc["products.sorted"] : _loc["products.sort"];

    // WPF drops StringFormat when the target is Content, so the key map is built here.
    public string EditLabel => _loc["products.rail.edit"] + " (F4)";

    public string SortButtonLabel => _loc["products.sort"] + " (F3)";

    public string RefreshLabel => _loc["medicines.refresh"] + " (F5)";

    public ConsumptionDto? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                EditCommand.RaiseCanExecuteChanged();
                _ = LoadBatchesAsync();
            }
        }
    }

    public string SelectedTitle
    {
        get => _selectedTitle;
        private set => SetProperty(ref _selectedTitle, value);
    }

    /// <summary>The card line for the newest price change: new price, previous price, date and reason.</summary>
    public string SelectedPriceChange
    {
        get => _selectedPriceChange;
        private set => SetProperty(ref _selectedPriceChange, value);
    }

    private async Task LoadLastPriceChangeAsync(Guid productId)
    {
        SelectedPriceChange = string.Empty;
        var result = await _apiClient.GetProductAsync(productId, CancellationToken.None);
        if (!result.IsSuccess || result.Value is not { } product)
        {
            return;
        }

        SelectedPriceChange = product.LastPrice is { } last
            ? string.Format(_loc["products.lastPrice"], last.ToString("0.00"),
                (product.PreviousPrice ?? last).ToString("0.00"),
                product.LastPriceChangedAt?.ToLocalTime().ToString("yyyy-MM-dd") ?? "-",
                product.LastPriceReason ?? "-")
            : _loc["products.lastPriceNone"];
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

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                SearchCommand.RaiseCanExecuteChanged();
                RefreshCommand.RaiseCanExecuteChanged();
                EditCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string CountLabel => Products.Count.ToString(CultureInfo.InvariantCulture) + " " + _loc["medicines.items"];

    public string TotalOnHandLabel => Quantity(Products.Sum(product => product.OnHand));

    public string TotalUnits30Label => Quantity(Products.Sum(product => product.Units30));

    public string TotalUnits90Label => Quantity(Products.Sum(product => product.Units90));

    public bool IsEmpty => Products.Count == 0;

    public string EmptyMessage => _loc["medicines.empty"];

    public string BatchHint => _selected is null ? _loc["products.noBatch"] : string.Empty;

    public bool ShowBatchHint => _selected is null;

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var result = await _apiClient.GetConsumptionAsync(SearchText, SortByConsumption, CancellationToken.None);
            Products.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = _loc["medicines.failed"];
                NotifyTotals();
                return;
            }

            foreach (var product in result.Value)
            {
                Products.Add(product);
            }

            StatusMessage = null;
            NotifyTotals();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoadBatchesAsync()
    {
        Batches.Clear();
        if (_selected is null)
        {
            SelectedTitle = string.Empty;
            SelectedPriceChange = string.Empty;
            NotifyBatchHint();
            return;
        }

        SelectedTitle = _selected.NameEn + " — " + _selected.Sku;
        NotifyBatchHint();

        await LoadLastPriceChangeAsync(_selected.ProductId);

        var result = await _apiClient.GetBatchesAsync(_selected.ProductId, CancellationToken.None);
        if (!result.IsSuccess || result.Value is null)
        {
            return;
        }

        foreach (var batch in result.Value.OrderBy(batch => batch.ExpiryDate))
        {
            Batches.Add(batch);
        }
    }

    /// <summary>Reads the full product so the dialog starts from the server's copy, not the grid row.</summary>
    public async Task EditSelectedAsync()
    {
        if (_selected is null || IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _apiClient.GetProductAsync(_selected.ProductId, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = _loc["products.editFailed"];
                return;
            }

            var editor = new ProductEditViewModel(_apiClient, _loc, result.Value);
            editor.Saved += saved => { _ = LoadAsync(); };
            EditRequested?.Invoke(editor);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void NotifyTotals()
    {
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(TotalOnHandLabel));
        OnPropertyChanged(nameof(TotalUnits30Label));
        OnPropertyChanged(nameof(TotalUnits90Label));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void NotifyBatchHint() => OnPropertyChanged(nameof(ShowBatchHint));

    private static string Quantity(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
