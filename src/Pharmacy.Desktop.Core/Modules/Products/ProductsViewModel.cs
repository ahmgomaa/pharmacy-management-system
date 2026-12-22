using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Printing;

namespace Pharmacy.Desktop.Core.Modules.Products;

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

    public ProductsViewModel(IApiClient apiClient, Loc loc)
    {
        _apiClient = apiClient;
        _loc = loc;

        Products = new ObservableCollection<ConsumptionDto>();
        SelectedProducts = new ObservableCollection<ConsumptionDto>();
        Batches = new ObservableCollection<BatchDto>();
        SearchCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        SortCommand = new RelayCommand(() => { SortByConsumption = !SortByConsumption; _ = LoadAsync(); });
    }

    public ObservableCollection<ConsumptionDto> Products { get; }

    /// <summary>The rows the operator picked, so a batch of labels can be printed in one go.</summary>
    public ObservableCollection<ConsumptionDto> SelectedProducts { get; }
    public ObservableCollection<BatchDto> Batches { get; }

    public AsyncRelayCommand SearchCommand { get; }
    public RelayCommand SortCommand { get; }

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

    public ConsumptionDto? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                _ = LoadBatchesAsync();
            }
        }
    }

    public bool HasSelection => _selected is not null;

    public string SelectedTitle
    {
        get => _selectedTitle;
        private set => SetProperty(ref _selectedTitle, value);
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
            }
        }
    }

    public void SetSelection(IEnumerable<ConsumptionDto> products)
    {
        SelectedProducts.Clear();
        foreach (var product in products)
        {
            SelectedProducts.Add(product);
        }

        OnPropertyChanged(nameof(SelectionLabel));
    }

    /// <summary>The earliest batch expiry on the item card, which is what a shelf label carries.</summary>
    private DateOnly? EarliestExpiry() =>
        Batches.Count == 0 ? null : Batches.Min(batch => batch.ExpiryDate);

    private string? ExpiryFor(LabelProductDto product, DateOnly? fallback)
    {
        if (product.ProductId != _selected?.ProductId || fallback is null)
        {
            return null;
        }

        return fallback.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    }

    public string SelectionLabel => SelectedProducts.Count == 0
        ? _loc["label.none"]
        : SelectedProducts.Count + " " + _loc["medicines.items"];

    /// <summary>
    /// The labels for the chosen items, with the barcode each one prints. An item without a barcode gets
    /// an internal one from the server on this call, and the item keeps it from then on.
    /// </summary>
    public async Task<IReadOnlyList<BarcodeLabel>> PrepareLabelsAsync(IEnumerable<ConsumptionDto> products)
    {
        var ids = products.Select(product => product.ProductId).Distinct().ToList();
        if (ids.Count == 0)
        {
            StatusMessage = _loc["label.none"];
            return [];
        }

        IsBusy = true;
        try
        {
            var result = await _apiClient.GetLabelProductsAsync(ids, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = _loc["label.failed"];
                return [];
            }

            StatusMessage = null;
            var expiry = EarliestExpiry();
            return result.Value
                .Select(product => BarcodeLabelFactory.From(product, _loc, ExpiryFor(product, expiry)))
                .ToList();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public string CountLabel => Products.Count + " " + _loc["medicines.items"];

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
                return;
            }

            foreach (var product in result.Value)
            {
                Products.Add(product);
            }

            StatusMessage = null;
            OnPropertyChanged(nameof(CountLabel));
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
            return;
        }

        SelectedTitle = _selected.NameEn + " — " + _selected.Sku;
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
}
