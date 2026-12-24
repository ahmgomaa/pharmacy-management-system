using Pharmacy.Application.Abstractions;
using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Printing;

namespace Pharmacy.Desktop.Core.Modules.Products;

/// <summary>
/// The catalogue and the batches of the selected item. Consumption comes from
/// GET /products/consumption, which computes the 30 and 90 day windows from sale lines net of
/// returns every time it is read, so the screen never shows a cached counter.
/// </summary>
public sealed class ProductsViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly ProductGateway? _productGateway;

    /// <summary>
    /// The expiry screen's gateway, for taking a batch off the shelf. The products screen used to ask a server
    /// for that, on the screen where a stock keeper blocks a batch; it is the same write and the same permission.
    /// </summary>
    private Pharmacy.Desktop.Core.Data.ExpiryGateway? _expiry;

    /// <summary>The expiry screen's gateway, so blocking a batch is one write with one permission behind it.</summary>
    public void AttachExpiry(Pharmacy.Desktop.Core.Data.ExpiryGateway expiry) => _expiry = expiry;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private bool _sortByConsumption;
    private string? _statusMessage;
    private bool _isBusy;
    private ConsumptionDto? _selected;
    private string _selectedTitle = string.Empty;
    private string _selectedPriceChange = string.Empty;
    private BatchDto? _selectedBatch;
    private string _quarantineReason = string.Empty;

    private readonly CatalogueGateway? _catalogue;

    public ProductsViewModel(IApiClient apiClient, Loc loc, CatalogueGateway? catalogue = null,
        ProductGateway? productGateway = null)
    {
        _apiClient = apiClient;
        _productGateway = productGateway;
        _loc = loc;
        _catalogue = catalogue;

        Products = new ObservableCollection<ConsumptionDto>();
        SelectedProducts = new ObservableCollection<ConsumptionDto>();
        Batches = new ObservableCollection<BatchDto>();
        SearchCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        SortCommand = new RelayCommand(() =>
        {
            SortByConsumption = !SortByConsumption;
            _ = LoadAsync();
        });
        EditCommand = new AsyncRelayCommand(EditSelectedAsync, () => _selected is not null && !IsBusy);
        QuarantineCommand = new AsyncRelayCommand(QuarantineAsync, () => CanQuarantine);
        NewCommand = new AsyncRelayCommand(NewProductAsync, () => !IsBusy);
    }

    /// <summary>Raised with a prepared editor; the view shows it as a modal dialog.</summary>
    public event Action<ProductEditViewModel>? EditRequested;

    public ObservableCollection<ConsumptionDto> Products { get; }

    /// <summary>The rows the operator picked, so a batch of labels can be printed in one go.</summary>
    public ObservableCollection<ConsumptionDto> SelectedProducts { get; }

    public ObservableCollection<BatchDto> Batches { get; }

    /// <summary>The movements behind the selected item's shelf: the ledger row a sale, a receipt or a count left.</summary>
    public ObservableCollection<CatalogueMovement> Movements { get; } = new();

    public AsyncRelayCommand SearchCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand SortCommand { get; }

    public AsyncRelayCommand EditCommand { get; }

    public AsyncRelayCommand NewCommand { get; }

    public AsyncRelayCommand QuarantineCommand { get; }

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
                OnPropertyChanged(nameof(HasSelection));
                EditCommand.RaiseCanExecuteChanged();

                if (value is null)
                {
                    // The batches of the row that was selected a moment ago must not stay under a hint
                    // that says to select one; the picture showed exactly that, rows and hint at once.
                    Batches.Clear();
                    SelectedTitle = string.Empty;
                    SelectedPriceChange = string.Empty;
                    NotifyBatchHint();

                    // Nothing is selected, so there is nothing to read. Starting a read here anyway raced the
                    // one already in flight and dereferenced the cleared row: the products frame in the capture
                    // threw and drew blank.
                    return;
                }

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

        // The terminal's own history answers this. It is the line under the grid, and it used to be a server
        // read on a screen that otherwise reads its database.
        if (_catalogue is { } catalogue
            && await catalogue.GetLastPriceChangeAsync(productId, CancellationToken.None) is { } answered)
        {
            // A null Change here is the database saying the price has never moved, which is an answer the screen
            // prints. Going to the server for it made every item with no price history a server call.
            if (answered.Change is not { } change)
            {
                SelectedPriceChange = _loc["products.lastPriceNone"];
                return;
            }

            SelectedPriceChange = string.Format(_loc["products.lastPrice"], change.LastPrice.ToString("0.00"),
                (change.PreviousPrice ?? change.LastPrice).ToString("0.00"),
                change.ChangedAt?.ToLocalTime().ToString("yyyy-MM-dd") ?? "-",
                change.Reason ?? "-");
            return;
        }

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
                QuarantineCommand.RaiseCanExecuteChanged();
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

        return fallback.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public string SelectionLabel => SelectedProducts.Count == 0
        ? _loc["label.none"]
        : _loc.Counted(SelectedProducts.Count, "medicines.items", "medicines.itemsOne");

    /// <summary>
    /// The labels for the chosen items, with the barcode each one prints. An item without a barcode gets
    /// an internal one from the server on this call, and the item keeps it from then on.
    /// </summary>
    public async Task<IReadOnlyList<BarcodeLabel>> PrepareLabelsAsync(IEnumerable<ConsumptionDto> products)
    {
        var ids = products.Select(product => product.ProductId).Distinct().ToList();
        if (ids.Count == 0)
        {
            // status-tone: refusals only - every message this screen writes is a refusal or a warning, which is the
            // tone these have always been drawn in; a save or a note must name its tone instead of relying on this.
            StatusMessage = _loc["label.none"];
            return [];
        }

        IsBusy = true;
        try
        {
            var expiry = EarliestExpiry();

            // The labels come from this terminal's catalogue, and the code an item did not have is made and
            // stored here: a label printed from a terminal with no server still carries a code the till reads.
            if (_catalogue is { } catalogue)
            {
                var local = await catalogue.GetLabelProductsAsync(ids, CancellationToken.None);
                if (local is not null)
                {
                    StatusMessage = null;
                    return local
                        .Select(product => BarcodeLabelFactory.From(product, _loc, ExpiryFor(product, expiry)))
                        .ToList();
                }

                if (catalogue.Refusal is { } refusal)
                {
                    StatusMessage = refusal;
                    return [];
                }

                if (catalogue.Failure is { } failure)
                {
                    StatusMessage = _loc["label.failed"] + " " + failure;
                    return [];
                }
            }

            var result = await _apiClient.GetLabelProductsAsync(ids, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = _loc["label.failed"];
                return [];
            }

            StatusMessage = null;
            return result.Value
                .Select(product => BarcodeLabelFactory.From(product, _loc, ExpiryFor(product, expiry)))
                .ToList();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The strip already carries the caption, so the value is the number alone.</summary>
    public string CountLabel => Products.Count.ToString("N0", CultureInfo.InvariantCulture);

    public string TotalOnHandLabel => Quantity(Products.Sum(product => product.OnHand));

    public string TotalUnits30Label => Quantity(Products.Sum(product => product.Units30));

    public string TotalUnits90Label => Quantity(Products.Sum(product => product.Units90));

    public bool IsEmpty => Products.Count == 0;

    public bool HasSelection => _selected is not null;

    public string EmptyMessage => _loc["medicines.empty"];

    public string BatchHint => ShowBatchHint ? _loc["products.noBatch"] : string.Empty;

    public bool ShowBatchHint => _selected is null && Batches.Count == 0;

    /// <summary>The batch the operator picked; quarantine acts on this row.</summary>
    public BatchDto? SelectedBatch
    {
        get => _selectedBatch;
        set
        {
            if (SetProperty(ref _selectedBatch, value))
            {
                OnPropertyChanged(nameof(CanQuarantine));
                OnPropertyChanged(nameof(SelectedBatchBlocked));
                OnPropertyChanged(nameof(ShowQuarantineReason));
                QuarantineCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string QuarantineReason
    {
        get => _quarantineReason;
        set
        {
            if (SetProperty(ref _quarantineReason, value))
            {
                OnPropertyChanged(nameof(CanQuarantine));
                QuarantineCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>A reason is required, and a batch that is already quarantined or recalled cannot be blocked twice.</summary>
    public bool CanQuarantine =>
        _selectedBatch is not null && !IsBlocked(_selectedBatch) && !string.IsNullOrWhiteSpace(QuarantineReason);

    public bool SelectedBatchBlocked => _selectedBatch is not null && IsBlocked(_selectedBatch);

    /// <summary>The reason belongs to a batch that can still be blocked, so it is hidden the rest of the time.</summary>
    public bool ShowQuarantineReason => _selectedBatch is not null && !IsBlocked(_selectedBatch);

    public string QuarantineLabel => _loc["products.quarantine"] + " (F7)";

    public string BatchHintKey => _loc["products.batchHint"];

    public string QuarantineHint => _loc["products.quarantineHint"];

    /// <summary>
    /// Blocks the selected batch through POST /traceability/batches/{id}/quarantine. The API has no
    /// release route, so the screen never offers one.
    /// </summary>
    public async Task QuarantineAsync()
    {
        if (_selectedBatch is not { } batch || IsBusy)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(QuarantineReason))
        {
            StatusMessage = _loc["products.quarantineReasonRequired"];
            return;
        }

        IsBusy = true;
        try
        {
            var result = _expiry is { } expiry
                ? await expiry.QuarantineAsync(batch.Id, QuarantineReason.Trim(), CancellationToken.None)
                : await _apiClient.QuarantineBatchAsync(batch.Id, QuarantineReason.Trim(), CancellationToken.None);
            if (!result.IsSuccess)
            {
                StatusMessage = string.Equals(result.Error?.Code, "BATCH_BLOCKED", StringComparison.OrdinalIgnoreCase)
                    ? _loc["products.quarantineBlocked"]
                    : result.Error?.Message ?? _loc["products.quarantineFailed"];
                return;
            }

            StatusMessage = null;
            QuarantineReason = string.Empty;
            var blocked = batch;
            await LoadBatchesAsync();
            SelectedBatch = Batches.FirstOrDefault(row => row.Id == blocked.Id) ?? Batches.FirstOrDefault();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            // The terminal's own database first: this screen is the first thing after sign-in, and a read that
            // needs a server is what closed the program on an install that has none.
            if (_catalogue?.BranchId is { } branchId
                && await _catalogue.GetConsumptionAsync(branchId, SearchText, 200, CancellationToken.None) is { } local)
            {
                Products.Clear();
                foreach (var row in local)
                {
                    Products.Add(new ConsumptionDto(row.ProductId, row.Sku, row.NameAr, row.NameEn, row.Units30,
                        row.Units90, row.PerDay30, row.PerDay90, row.LastSaleDate, row.OnHand, row.Sold30,
                        row.Returned30));
                }

                StatusMessage = string.Empty;
                NotifyTotals();
                return;
            }

            // A refusal is not a reason to ask the server for the same numbers: the person in front of the screen
            // is being told no, and the list stays empty with that sentence on it.
            if (_catalogue?.Refusal is { } refusal)
            {
                Products.Clear();
                StatusMessage = refusal;
                NotifyTotals();
                return;
            }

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

    /// <summary>
    /// Which batch load owns the grid. Selecting a product starts one from the selection itself and a screen
    /// may ask for another; when two run at once, both clear the grid and both fill it, and the slower one can
    /// leave it empty or list the same batch twice - the capture showed a shelf with one batch drawn twice, and
    /// later a product with stock and no batches at all. The load that started last owns the grid; an older one
    /// that finishes late writes nothing.
    /// </summary>
    private int _batchLoadGeneration;

    public async Task LoadBatchesAsync()
    {
        var generation = Interlocked.Increment(ref _batchLoadGeneration);
        Batches.Clear();
        // Held in a local for the whole read: the grid can clear the selection while the reads are in flight,
        // and re-reading the field after an await dereferenced nothing - the products screen in the capture
        // threw on this line and drew blank.
        var selected = _selected;
        if (selected is null)
        {
            SelectedTitle = string.Empty;
            SelectedPriceChange = string.Empty;
            NotifyBatchHint();
            return;
        }

        SelectedTitle = selected.NameEn + " — " + selected.Sku;
        NotifyBatchHint();

        await LoadLastPriceChangeAsync(selected.ProductId);

        IReadOnlyList<BatchDto>? localBatches = null;
        if (_catalogue is { } catalogue && _catalogue.BranchId is { } branchId
            && await catalogue.GetBatchesAsync(selected.ProductId, branchId, CancellationToken.None) is { } rows)
        {
            localBatches = rows.Select(row => new BatchDto(row.Id, row.ProductId, row.BatchNumber, row.ExpiryDate,
                row.Status, row.OnHand, row.UnitCost)).ToList();
        }

        if (generation != Volatile.Read(ref _batchLoadGeneration))
        {
            return;
        }

        var result = localBatches is not null
            ? ApiResult<IReadOnlyList<BatchDto>>.Ok(localBatches, 200)
            : await _apiClient.GetBatchesAsync(selected.ProductId, CancellationToken.None);
        if (!result.IsSuccess || result.Value is null)
        {
            return;
        }

        // A newer load started while this one was reading: it owns the grid, and adding these rows now
        // would put the same batch on the screen twice.
        if (generation != Volatile.Read(ref _batchLoadGeneration))
        {
            return;
        }


        foreach (var batch in result.Value.OrderBy(batch => batch.ExpiryDate))
        {
            Batches.Add(batch);
        }

        // The hint was decided while the list was still empty; the rows have arrived since, so it is
        // asked again here or it stays drawn across them.
        NotifyBatchHint();

        // Nothing is preselected: quarantine acts on a row the operator picked, so an empty selection
        // offers neither the reason box nor the button.
        var keep = SelectedBatch?.Id;
        SelectedBatch = keep is null ? null : Batches.FirstOrDefault(row => row.Id == keep);

        await LoadMovementsAsync(selected.ProductId);
    }

    /// <summary>
    /// The item's ledger: what took stock or brought it, newest first. A shelf that changed and cannot say why
    /// is the thing a pharmacist cannot answer for, and until now nothing in the program showed it.
    /// </summary>
    public async Task LoadMovementsAsync(Guid productId)
    {
        Movements.Clear();
        if (_catalogue is { } catalogue && _catalogue.BranchId is { } branchId
            && await catalogue.GetMovementsAsync(productId, branchId, 20, CancellationToken.None) is { } rows)
        {
            foreach (var row in rows)
            {
                Movements.Add(row);
            }
        }

        OnPropertyChanged(nameof(HasMovements));
        OnPropertyChanged(nameof(MovementsSummary));
    }

    public bool HasMovements => Movements.Count > 0;

    public string MovementsSummary => Movements.Count == 0
        ? string.Empty
        : _loc.Counted(Movements.Count, "products.movements", "products.movementsOne");

    /// <summary>Reads the full product so the dialog starts from the server's copy, not the grid row.</summary>
    /// <summary>Opens a blank editor with the code the API says is next.</summary>
    public async Task NewProductAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var code = _catalogue is null ? null : await _catalogue.NextProductCodeAsync(CancellationToken.None);
            if (string.IsNullOrWhiteSpace(code))
            {
                StatusMessage = _loc["products.newFailed"];
                return;
            }

            EditRequested?.Invoke(ProductEditViewModel.ForNew(_apiClient, _loc, code));
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task EditSelectedAsync()
    {
        var selected = _selected;
        if (selected is null || IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            // The editor opens from the terminal's database: this is the screen a pharmacist edits stock from,
            // and an install with no server must still open it.
            ApiResult<ProductEditDto> result;
            if (_catalogue is { } catalogue
                && await catalogue.GetProductAsync(selected.ProductId, CancellationToken.None) is { } local)
            {
                result = ApiResult<ProductEditDto>.Ok(new ProductEditDto(local.Id, local.Sku, local.NameEn,
                    local.NameAr, local.GenericName, local.DosageForm, local.UnitsPerPack, local.SellingPrice,
                    local.RequiresRx, local.ControlSchedule, local.IsActive, local.RowVersion), 200);
            }
            else
            {
                result = await _apiClient.GetProductAsync(selected.ProductId, CancellationToken.None);
            }

            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = _loc["products.editFailed"];
                return;
            }

            var editor = new ProductEditViewModel(_apiClient, _loc, result.Value, _productGateway);
            editor.Saved += saved => { _ = LoadAsync(); };
            EditRequested?.Invoke(editor);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static bool IsBlocked(BatchDto batch) =>
        string.Equals(batch.Status, "QUARANTINED", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(batch.Status, "RECALLED", StringComparison.OrdinalIgnoreCase);

    private void NotifyTotals()
    {
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(TotalOnHandLabel));
        OnPropertyChanged(nameof(TotalUnits30Label));
        OnPropertyChanged(nameof(TotalUnits90Label));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void NotifyBatchHint()
    {
        OnPropertyChanged(nameof(ShowBatchHint));
        OnPropertyChanged(nameof(BatchHint));
    }

    private static string Quantity(decimal value) => value.ToString("#,##0.###", CultureInfo.InvariantCulture);
}
