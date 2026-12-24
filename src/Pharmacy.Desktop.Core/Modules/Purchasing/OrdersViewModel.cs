using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Purchasing;

/// <summary>
/// The orders and suppliers screen: the purchase orders the pharmacy raised, the lines of the selected one,
/// receiving it into batches, returning stock to a supplier and the balance each supplier is owed.
/// One screen with four tabs so the keyboard stays on one window the way the counter staff work.
/// </summary>
public sealed class OrdersViewModel : ObservableObject
{
    private readonly IPurchasingGateway _gateway;

    /// <summary>
    /// The terminal's own catalogue, for the two reads a buyer makes every time an order is raised: the product
    /// search and the batches a return is drawn from. Both used to be requests to a server, on the screen that
    /// decides what the pharmacy spends. It is optional so a copy with no database behind it still asks the
    /// server; when it answers, its answer is the one used.
    /// </summary>
    private readonly Pharmacy.Desktop.Core.Data.CatalogueGateway? _catalogue;
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private readonly List<PurchaseOrderDto> _loadedOrders = [];
    private readonly List<SupplierReturnDto> _loadedReturns = [];

    private PurchaseOrderDto? _selectedOrder;
    private SupplierDto? _selectedNewSupplier;
    private SupplierOption? _selectedSupplierFilter;
    private SupplierDto? _selectedReturnSupplier;
    private SupplierReturnDto? _selectedReturn;
    private Guid? _editingReturnId;
    private string? _statusMessage;
    private bool _isBusy;
    private int _selectedTab;
    private string _statusFilter = string.Empty;
    private string _searchText = string.Empty;
    private string _productSearchText = string.Empty;
    private string _returnSearchText = string.Empty;
    private string _expectedDateText = CairoTime.Today.AddDays(3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _notes = string.Empty;
    private string _returnReason = string.Empty;
    private string _returnType = "STANDARD";
    private string _supplierInvoiceNumber = string.Empty;
    private string _supplierInvoiceDateText = string.Empty;
    private string _fromDateText = string.Empty;
    private string _toDateText = string.Empty;

    public OrdersViewModel(IPurchasingGateway gateway, IApiClient apiClient, Loc loc,
        Pharmacy.Desktop.Core.Data.CatalogueGateway? catalogue = null)
    {
        _gateway = gateway;
        _apiClient = apiClient;
        _loc = loc;
        _catalogue = catalogue;

        Suppliers = new ObservableCollection<SupplierDto>();
        SupplierFilterOptions = new ObservableCollection<SupplierOption>();
        Orders = new ObservableCollection<PurchaseOrderDto>();
        SelectedLines = new ObservableCollection<PurchaseOrderLineDto>();
        ReceiveLines = new ObservableCollection<ReceiveLineItem>();
        Returns = new ObservableCollection<SupplierReturnDto>();
        Balances = new ObservableCollection<SupplierDto>();
        NewOrderLines = new ObservableCollection<NewOrderLine>();
        ReturnLines = new ObservableCollection<ReturnLineItem>();
        ProductResults = new ObservableCollection<MedicineDto>();
        ReturnProductResults = new ObservableCollection<MedicineDto>();
        ReorderGroups = new ObservableCollection<ReorderGroup>();

        SupplierFilterOptions.Add(new SupplierOption(null, _loc["orders.allSuppliers"]));

        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        SearchProductsCommand = new AsyncRelayCommand(SearchProductsAsync, () => !IsBusy);
        SearchReturnProductsCommand = new AsyncRelayCommand(SearchReturnProductsAsync, () => !IsBusy);
        AddProductCommand = new RelayCommand<MedicineDto>(AddProduct);
        AddReturnProductCommand = new RelayCommand<MedicineDto>(product => _ = AddReturnProductAsync(product));
        RemoveNewLineCommand = new RelayCommand<NewOrderLine>(RemoveNewLine);
        RemoveReturnLineCommand = new RelayCommand<ReturnLineItem>(RemoveReturnLine);
        PostOrderCommand = new AsyncRelayCommand(PostOrderAsync, () => !IsBusy && NewOrderLines.Count > 0);
        ReceiveCommand = new AsyncRelayCommand(ReceiveAsync, () => !IsBusy && SelectedOrder?.CanReceive == true);
        PostReturnCommand = new AsyncRelayCommand(PostReturnAsync, () => !IsBusy && ReturnLines.Count > 0);
        SaveDraftCommand = new AsyncRelayCommand(SaveDraftAsync, () => !IsBusy && ReturnLines.Count > 0);
        DeleteDraftCommand = new AsyncRelayCommand(DeleteDraftAsync, () => !IsBusy && SelectedReturn?.IsDraft == true);
        NewReturnCommand = new RelayCommand(ClearReturnEditor);
        NewOrderCommand = new RelayCommand(StartNewOrder);
        ClearCommand = new RelayCommand(ClearDraft);
        ApplyFiltersCommand = new AsyncRelayCommand(ApplyFiltersAsync, () => !IsBusy);
        LoadReorderCommand = new AsyncRelayCommand(LoadReorderAsync, () => !IsBusy);
        CreateReorderOrderCommand = new AsyncRelayCommand(CreateReorderOrderAsync,
            () => !IsBusy && SelectedReorderGroup is { LineCount: > 0 });
        SelectStatusCommand = new RelayCommand<string>(SelectStatus);
        SelectReturnTypeCommand = new RelayCommand<string>(SelectReturnType);

        NewOrderLines.CollectionChanged += (_, _) => RaiseTotals();
        ReturnLines.CollectionChanged += (_, _) => RaiseTotals();
        ReturnProductResults.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasReturnProductResults));
        Orders.CollectionChanged += (_, _) => RaiseTotals();
        Returns.CollectionChanged += (_, _) => RaiseTotals();
        ReceiveLines.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ReceiveQuantity));
    }

    public ObservableCollection<SupplierDto> Suppliers { get; }
    public ObservableCollection<SupplierOption> SupplierFilterOptions { get; }
    public ObservableCollection<PurchaseOrderDto> Orders { get; }
    public ObservableCollection<PurchaseOrderLineDto> SelectedLines { get; }
    public ObservableCollection<ReceiveLineItem> ReceiveLines { get; }
    public ObservableCollection<SupplierReturnDto> Returns { get; }
    public ObservableCollection<SupplierDto> Balances { get; }
    public ObservableCollection<NewOrderLine> NewOrderLines { get; }
    public ObservableCollection<ReturnLineItem> ReturnLines { get; }
    public ObservableCollection<MedicineDto> ProductResults { get; }
    public ObservableCollection<MedicineDto> ReturnProductResults { get; }
    public ObservableCollection<ReorderGroup> ReorderGroups { get; }

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand SearchProductsCommand { get; }
    public AsyncRelayCommand SearchReturnProductsCommand { get; }
    public RelayCommand<MedicineDto> AddProductCommand { get; }
    public RelayCommand<MedicineDto> AddReturnProductCommand { get; }
    public RelayCommand<NewOrderLine> RemoveNewLineCommand { get; }
    public RelayCommand<ReturnLineItem> RemoveReturnLineCommand { get; }
    public AsyncRelayCommand PostOrderCommand { get; }
    public AsyncRelayCommand ReceiveCommand { get; }
    public AsyncRelayCommand PostReturnCommand { get; }
    public AsyncRelayCommand SaveDraftCommand { get; }
    public AsyncRelayCommand DeleteDraftCommand { get; }
    public RelayCommand NewReturnCommand { get; }
    public RelayCommand NewOrderCommand { get; }
    public RelayCommand ClearCommand { get; }
    public AsyncRelayCommand ApplyFiltersCommand { get; }
    public AsyncRelayCommand LoadReorderCommand { get; }
    public AsyncRelayCommand CreateReorderOrderCommand { get; }
    public RelayCommand<string> SelectStatusCommand { get; }
    public RelayCommand<string> SelectReturnTypeCommand { get; }

    public string Title => _loc["orders.title"];

    public int SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (SetProperty(ref _selectedTab, value))
            {
                OnPropertyChanged(nameof(IsTabNew));
                OnPropertyChanged(nameof(IsTabOrder));
                OnPropertyChanged(nameof(IsTabReturns));
                OnPropertyChanged(nameof(IsTabBalances));
                OnPropertyChanged(nameof(IsTabReorder));
                OnPropertyChanged(nameof(IsSectionsVisible));
                OnPropertyChanged(nameof(IsOrdersListVisible));
                OnPropertyChanged(nameof(OrderTotalLabel));
                OnPropertyChanged(nameof(LineCountLabel));
                OnPropertyChanged(nameof(PrimaryActionLabel));

                if (value == 4 && ReorderGroups.Count == 0 && !IsBusy)
                {
                    _ = LoadReorderAsync();
                }
            }
        }
    }

    public bool IsTabNew
    {
        get => _selectedTab == 0;
        set
        {
            if (value)
            {
                SelectedTab = 0;
            }
        }
    }

    public bool IsTabOrder
    {
        get => _selectedTab == 1;
        set
        {
            if (value)
            {
                SelectedTab = 1;
            }
        }
    }

    public bool IsTabReturns
    {
        get => _selectedTab == 2;
        set
        {
            if (value)
            {
                SelectedTab = 2;
            }
        }
    }

    /// <summary>The order list and the four sections share the width; the reorder section takes all of it.</summary>
    public bool IsSectionsVisible => _selectedTab != 4;

    public bool IsOrdersListVisible => _selectedTab != 2 && _selectedTab != 4;


    public bool IsTabReorder
    {
        get => _selectedTab == 4;
        set
        {
            if (value)
            {
                SelectedTab = 4;
            }
        }
    }

    public bool IsTabBalances
    {
        get => _selectedTab == 3;
        set
        {
            if (value)
            {
                SelectedTab = 3;
            }
        }
    }

    public string PrimaryActionLabel => SelectedTab switch
    {
        1 => _loc["orders.receive"],
        2 => _loc["orders.postReturn"],
        4 => _loc["orders.createFromSuggestions"],
        _ => _loc["orders.postOrder"]
    };

    public PurchaseOrderDto? SelectedOrder
    {
        get => _selectedOrder;
        set
        {
            if (!SetProperty(ref _selectedOrder, value))
            {
                return;
            }

            OnPropertyChanged(nameof(HasSelectedOrder));
            OnPropertyChanged(nameof(OrderTotalLabel));
            OnPropertyChanged(nameof(SelectedOrderTitle));
            OnPropertyChanged(nameof(LineCountLabel));
            ReceiveCommand.RaiseCanExecuteChanged();
            _ = LoadSelectedOrderAsync();
        }
    }

    public bool HasSelectedOrder => _selectedOrder is not null;

    public string SelectedOrderTitle => _selectedOrder is null
        ? _loc["orders.selectOrder"]
        : _selectedOrder.Number + " · " + _selectedOrder.SupplierLabel + " · " + _selectedOrder.StatusLabel;

    public SupplierDto? SelectedNewSupplier
    {
        get => _selectedNewSupplier;
        set => SetProperty(ref _selectedNewSupplier, value);
    }

    public SupplierOption? SelectedSupplierFilter
    {
        get => _selectedSupplierFilter;
        set
        {
            if (SetProperty(ref _selectedSupplierFilter, value))
            {
                OnPropertyChanged(nameof(BalanceLabel));
                _ = LoadOrdersAsync();
                _ = LoadReturnsAsync();
            }
        }
    }

    public SupplierDto? SelectedReturnSupplier
    {
        get => _selectedReturnSupplier;
        set => SetProperty(ref _selectedReturnSupplier, value);
    }

    public SupplierReturnDto? SelectedReturn
    {
        get => _selectedReturn;
        set
        {
            if (SetProperty(ref _selectedReturn, value))
            {
                OnPropertyChanged(nameof(IsEditingDraft));
                OnPropertyChanged(nameof(ReturnEditorTitle));
                OnPropertyChanged(nameof(ReturnEditorHint));
                DeleteDraftCommand.RaiseCanExecuteChanged();
                if (value is { IsDraft: true })
                {
                    _ = LoadReturnEditorAsync(value);
                }
            }
        }
    }

    public bool IsEditingDraft => _editingReturnId is not null;

    public bool HasReturnProductResults => ReturnProductResults.Count > 0;

    public string ReturnEditorTitle => _editingReturnId is null
        ? _loc["orders.newReturn"]
        : _loc["orders.editingDraft"] + " " + (SelectedReturn?.Number ?? string.Empty)
          + (string.IsNullOrWhiteSpace(SelectedReturn?.SupplierName) ? string.Empty : " · " + SelectedReturn!.SupplierName);

    public string ReturnEditorHint => _editingReturnId is null
        ? _loc["orders.newReturnHint"]
        : _loc["orders.editingDraftHint"];

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                OnPropertyChanged(nameof(VisibleOrders));
            }
        }
    }

    /// <summary>The order rows the grid shows: the server page, narrowed by the search box.</summary>
    public IEnumerable<PurchaseOrderDto> VisibleOrders => string.IsNullOrWhiteSpace(SearchText)
        ? Orders
        : Orders.Where(order =>
            order.Number.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
            order.SupplierLabel.Contains(SearchText, StringComparison.OrdinalIgnoreCase));

    public string SupplierInvoiceNumber
    {
        get => _supplierInvoiceNumber;
        set => SetProperty(ref _supplierInvoiceNumber, value);
    }

    public string SupplierInvoiceDateText
    {
        get => _supplierInvoiceDateText;
        set => SetProperty(ref _supplierInvoiceDateText, value);
    }

    public string FromDateText
    {
        get => _fromDateText;
        set => SetProperty(ref _fromDateText, value);
    }

    public string ToDateText
    {
        get => _toDateText;
        set => SetProperty(ref _toDateText, value);
    }

    public string ProductSearchText
    {
        get => _productSearchText;
        set => SetProperty(ref _productSearchText, value);
    }

    public string ReturnSearchText
    {
        get => _returnSearchText;
        set => SetProperty(ref _returnSearchText, value);
    }

    public string ExpectedDateText
    {
        get => _expectedDateText;
        set => SetProperty(ref _expectedDateText, value);
    }

    public string Notes
    {
        get => _notes;
        set => SetProperty(ref _notes, value);
    }

    public string ReturnReason
    {
        get => _returnReason;
        set => SetProperty(ref _returnReason, value);
    }

    public string ReturnType
    {
        get => _returnType;
        private set
        {
            if (SetProperty(ref _returnType, value))
            {
                OnPropertyChanged(nameof(IsStandardReturn));
                OnPropertyChanged(nameof(IsExpiryReturn));
            }
        }
    }

    public bool IsStandardReturn
    {
        get => _returnType == "STANDARD";
        set
        {
            if (value && _returnType != "STANDARD")
            {
                SelectReturnType("STANDARD");
            }
        }
    }

    public bool IsExpiryReturn
    {
        get => _returnType == "EXPIRY";
        set
        {
            if (value && _returnType != "EXPIRY")
            {
                SelectReturnType("EXPIRY");
            }
        }
    }

    public string StatusFilter => _statusFilter;

    public bool IsStatusAll
    {
        get => string.IsNullOrEmpty(_statusFilter);
        set
        {
            if (value && !string.IsNullOrEmpty(_statusFilter))
            {
                SelectStatus(null);
            }
        }
    }

    public bool IsStatusApproved
    {
        get => _statusFilter == "APPROVED";
        set
        {
            if (value && _statusFilter != "APPROVED")
            {
                SelectStatus("APPROVED");
            }
        }
    }

    public bool IsStatusPartlyReceived
    {
        get => _statusFilter == "PARTIALLY_RECEIVED";
        set
        {
            if (value && _statusFilter != "PARTIALLY_RECEIVED")
            {
                SelectStatus("PARTIALLY_RECEIVED");
            }
        }
    }

    public bool IsStatusReceived
    {
        get => _statusFilter == "RECEIVED";
        set
        {
            if (value && _statusFilter != "RECEIVED")
            {
                SelectStatus("RECEIVED");
            }
        }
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
                RefreshCommand.RaiseCanExecuteChanged();
                ApplyFiltersCommand.RaiseCanExecuteChanged();
                PostOrderCommand.RaiseCanExecuteChanged();
                ReceiveCommand.RaiseCanExecuteChanged();
                PostReturnCommand.RaiseCanExecuteChanged();
                SaveDraftCommand.RaiseCanExecuteChanged();
                DeleteDraftCommand.RaiseCanExecuteChanged();
                SearchProductsCommand.RaiseCanExecuteChanged();
                SearchReturnProductsCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public decimal NewOrderTotal => Math.Round(NewOrderLines.Sum(line => line.LineTotal), 2, MidpointRounding.AwayFromZero);

    public decimal ReceiveTotal => Math.Round(ReceiveLines.Sum(line => line.LineTotal), 2, MidpointRounding.AwayFromZero);

    public decimal ReturnCredit => Math.Round(ReturnLines.Sum(line => line.Credit), 2, MidpointRounding.AwayFromZero);

    public decimal ReturnedCredit => Math.Round(Returns.Sum(item => item.TotalCredit), 2, MidpointRounding.AwayFromZero);

    public decimal SelectedSupplierBalance => _selectedSupplierFilter?.Id is { } supplierId
        ? Balances.FirstOrDefault(supplier => supplier.Id == supplierId)?.Balance ?? 0m
        : Balances.Sum(supplier => supplier.Balance);

    public string OrderCountLabel => Orders.Count.ToString(CultureInfo.InvariantCulture);

    public string LineCountLabel => (SelectedTab == 0 ? NewOrderLines.Count : SelectedLines.Count).ToString(CultureInfo.InvariantCulture);

    public string OrderTotalLabel => _loc.FormatMoney(SelectedTab == 0 ? NewOrderTotal : _selectedOrder?.Total ?? 0m);

    public string ReturnsLabel => _loc.FormatMoney(ReturnedCredit);

    public string BalanceLabel => _loc.FormatMoney(SelectedSupplierBalance);

    public string ReceiveQuantity => ReceiveLines.Sum(line => line.Quantity).ToString("0.###", CultureInfo.InvariantCulture);

    public string ReceiveTotalLabel => _loc.FormatMoney(ReceiveTotal);

    public string ReturnCreditLabel => _loc.FormatMoney(ReturnCredit);

    public string Hint => _loc["orders.hint"];

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            await LoadSuppliersAsync();
            await LoadOrdersAsync();
            await LoadReturnsAsync();
            // Opened from the shortage list, the screen lands on the reorder tab with the suggestions read,
            // so a shortage is one click from the quantities that turn it into an order.
            if (OpenOnReorder)
            {
                SelectedTab = 4;
            }

            if (SelectedTab == 4)
            {
                await FetchReorderAsync();
            }

            StatusMessage = null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>True when the screen was opened from the shortage list rather than the order list.</summary>
    public bool OpenOnReorder { get; init; }

    public async Task LoadOrdersAsync()
    {
        var filter = new OrderFilter(string.IsNullOrEmpty(_statusFilter) ? null : _statusFilter,
            _selectedSupplierFilter?.Id, ParseDate(FromDateText), ParseDate(ToDateText), 1, 200);

        var result = await _gateway.GetOrdersAsync(filter, CancellationToken.None);
        var previous = _selectedOrder?.Id;

        Orders.Clear();

        if (result.IsSuccess && result.Value is not null)
        {
            _loadedOrders.Clear();
            _loadedOrders.AddRange(result.Value);
            foreach (var order in result.Value)
            {
                Orders.Add(order);
            }
        }
        else
        {
            foreach (var order in _loadedOrders.Where(Matches))
            {
                Orders.Add(order);
            }

            StatusMessage = DescribeError(result.Error, _loc["orders.failed"]);
        }

        OnPropertyChanged(nameof(VisibleOrders));
        SelectedOrder = Orders.FirstOrDefault(order => order.Id == previous) ?? Orders.FirstOrDefault();
        RaiseTotals();
    }

    public async Task LoadSelectedOrderAsync()
    {
        SelectedLines.Clear();
        ReceiveLines.Clear();

        if (_selectedOrder is not { } order)
        {
            OnPropertyChanged(nameof(LineCountLabel));
            return;
        }

        if (!order.HasLines)
        {
            var detail = await _gateway.GetOrderAsync(order.Id, CancellationToken.None);
            if (detail.IsSuccess && detail.Value is { } loaded)
            {
                order = loaded;
                var index = Orders.IndexOf(Orders.FirstOrDefault(row => row.Id == loaded.Id)!);
                if (index >= 0)
                {
                    Orders[index] = loaded;
                }

                _selectedOrder = loaded;
                OnPropertyChanged(nameof(SelectedOrder));
                OnPropertyChanged(nameof(SelectedOrderTitle));
            }
        }

        foreach (var line in order.Lines)
        {
            SelectedLines.Add(line);
            if (order.CanReceive && line.Remaining > 0)
            {
                ReceiveLines.Add(new ReceiveLineItem(line));
            }
        }

        OnPropertyChanged(nameof(LineCountLabel));
        OnPropertyChanged(nameof(OrderTotalLabel));
        OnPropertyChanged(nameof(ReceiveQuantity));
        OnPropertyChanged(nameof(ReceiveTotalLabel));
        ReceiveCommand.RaiseCanExecuteChanged();
    }

    public async Task SearchProductsAsync()
    {
        ProductResults.Clear();
        if (string.IsNullOrWhiteSpace(ProductSearchText))
        {
            return;
        }

        IsBusy = true;
        try
        {
            // The terminal's own catalogue first: the same search the buyer would make on a machine with no
            // server. The server is asked only when there is no database behind this copy.
            var local = _catalogue is { } catalogue
                ? await catalogue.SearchProductsAsync(ProductSearchText, 15, CancellationToken.None)
                : null;

            if (local is not null)
            {
                foreach (var product in local)
                {
                    ProductResults.Add(ToMedicine(product));
                }
            }
            else
            {
                var result = await _apiClient.GetPageAsync(ProductSearchText, 1, 15, CancellationToken.None);
                if (!result.IsSuccess || result.Value is null)
                {
                    StatusMessage = _loc["medicines.failed"];
                    return;
                }

                foreach (var product in result.Value.Items)
                {
                    ProductResults.Add(product);
                }
            }

            if (ProductResults.Count == 0)
            {
                StatusMessage = _loc["sale.noResults"];
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SearchReturnProductsAsync()
    {
        ReturnProductResults.Clear();
        if (string.IsNullOrWhiteSpace(ReturnSearchText))
        {
            return;
        }

        IsBusy = true;
        try
        {
            // The same search as the order side, and the same reason: a return written at a terminal with no
            // server has to be able to find the item it is sending back. The server answers only when this
            // copy has no database behind it.
            var local = _catalogue is { } catalogue
                ? await catalogue.SearchProductsAsync(ReturnSearchText, 15, CancellationToken.None)
                : null;

            if (local is not null)
            {
                foreach (var product in local)
                {
                    ReturnProductResults.Add(ToMedicine(product));
                }
            }
            else
            {
                var result = await _apiClient.GetPageAsync(ReturnSearchText, 1, 15, CancellationToken.None);
                if (!result.IsSuccess || result.Value is null)
                {
                    StatusMessage = _loc["medicines.failed"];
                    return;
                }

                foreach (var product in result.Value.Items)
                {
                    ReturnProductResults.Add(product);
                }
            }

            if (ReturnProductResults.Count == 0)
            {
                StatusMessage = _loc["sale.noResults"];
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void AddProduct(MedicineDto? product)
    {
        if (product is null)
        {
            return;
        }

        var existing = NewOrderLines.FirstOrDefault(line => line.ProductId == product.Id);
        if (existing is not null)
        {
            existing.Quantity += 1;
        }
        else
        {
            NewOrderLines.Add(new NewOrderLine(product));
        }

        StatusMessage = null;
        ProductResults.Clear();
        ProductSearchText = string.Empty;
        RaiseTotals();
    }

    public async Task AddReturnProductAsync(MedicineDto? product)
    {
        if (product is null)
        {
            return;
        }

        // The batches on the terminal's own shelf, so a return is drawn from what is actually in the branch.
        IReadOnlyList<BatchDto>? localBatches = _catalogue is { BranchId: { } branchId } shelf
            ? (await shelf.GetBatchesAsync(product.Id, branchId, CancellationToken.None))?
                .Select(batch => new BatchDto(batch.Id, batch.ProductId, batch.BatchNumber, batch.ExpiryDate,
                    batch.Status, batch.OnHand, batch.UnitCost))
                .ToList()
            : null;

        var batches = localBatches is not null
            ? ApiResult<IReadOnlyList<BatchDto>>.Ok(localBatches, 200)
            : await _apiClient.GetBatchesAsync(product.Id, CancellationToken.None);
        var sellable = batches.Value?.Where(batch => batch.OnHand > 0).ToList() ?? [];
        if (sellable.Count == 0)
        {
            StatusMessage = _loc["orders.noBatches"];
            return;
        }

        ReturnLines.Add(new ReturnLineItem(product, sellable));
        StatusMessage = null;
        ReturnProductResults.Clear();
        ReturnSearchText = string.Empty;
        RaiseTotals();
    }

    public void RemoveNewLine(NewOrderLine? line)
    {
        if (line is not null)
        {
            NewOrderLines.Remove(line);
            RaiseTotals();
        }
    }

    public void RemoveReturnLine(ReturnLineItem? line)
    {
        if (line is not null)
        {
            ReturnLines.Remove(line);
            RaiseTotals();
        }
    }

    public void StartNewOrder()
    {
        SelectedTab = 0;
        StatusMessage = null;
    }

    public void ClearDraft()
    {
        NewOrderLines.Clear();
        ProductResults.Clear();
        ProductSearchText = string.Empty;
        Notes = string.Empty;
        ExpectedDateText = CairoTime.Today.AddDays(3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        RaiseTotals();
    }

    public async Task<bool> PostOrderAsync()
    {
        if (NewOrderLines.Count == 0)
        {
            StatusMessage = _loc["orders.linesRequired"];
            return false;
        }

        if (NewOrderLines.Any(line => line.Quantity <= 0))
        {
            StatusMessage = _loc["orders.quantityRequired"];
            return false;
        }

        var expected = ParseDate(ExpectedDateText);
        if (!string.IsNullOrWhiteSpace(ExpectedDateText) && expected is null)
        {
            StatusMessage = _loc["orders.dateInvalid"];
            return false;
        }

        // Read what the draft holds before the screen goes busy: a grid that re-renders while IsBusy is
        // set can write its cells back, and the order must be the one the operator saw when they pressed
        // F9. The same reasoning the till's tender follows.
        var supplierId = _selectedNewSupplier?.Id;
        var notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim();
        var draftLines = NewOrderLines
            .Select(line => new PurchaseOrderLineInput(line.ProductId, line.Quantity, line.UnitCost))
            .ToList();

        IsBusy = true;
        try
        {
            var input = new PurchaseOrderInput(supplierId, expected, notes, draftLines);

            var result = await _gateway.CreateOrderAsync(input, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, _loc["orders.failed"]);
                return false;
            }

            var created = ComposeCreatedOrder(result.Value, input);
            _loadedOrders.Insert(0, created);
            Orders.Insert(0, created);
            OnPropertyChanged(nameof(VisibleOrders));
            SelectedTab = 1;
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["orders.created"] + " " + created.Number;
            ClearDraft();
            SelectedOrder = created;
            RaiseTotals();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> ReceiveAsync()
    {
        if (_selectedOrder is not { } order)
        {
            StatusMessage = _loc["orders.selectOrder"];
            return false;
        }

        if (!order.CanReceive)
        {
            StatusMessage = _loc["orders.notReceivable"];
            return false;
        }

        var lines = ReceiveLines.Where(line => line.Quantity > 0 || line.BonusQuantity > 0).ToList();
        if (lines.Count == 0)
        {
            StatusMessage = _loc["orders.quantityRequired"];
            return false;
        }

        if (lines.Any(line => string.IsNullOrWhiteSpace(line.BatchNumber)))
        {
            StatusMessage = _loc["receiving.batchRequired"];
            return false;
        }

        if (lines.Any(line => line.Expiry < CairoTime.Today))
        {
            StatusMessage = _loc["orders.expiryPassed"];
            return false;
        }

        if (lines.Any(line => line.Quantity > line.Remaining))
        {
            StatusMessage = _loc["orders.overReceipt"];
            return false;
        }

        if (!string.IsNullOrWhiteSpace(SupplierInvoiceDateText) && ParseDate(SupplierInvoiceDateText) is null)
        {
            StatusMessage = _loc["orders.dateInvalid"];
            return false;
        }

        // Pinned before the screen goes busy, for the same reason as the draft above: the quantities and
        // costs the receipt carries are the ones that were on screen when the operator pressed receive.
        Guid? supplierId = order.SupplierId == Guid.Empty ? null : order.SupplierId;
        var orderNumber = order.Number;
        var supplierInvoiceNumber = string.IsNullOrWhiteSpace(SupplierInvoiceNumber) ? null : SupplierInvoiceNumber.Trim();
        var supplierInvoiceDate = ParseDate(SupplierInvoiceDateText);
        var receiptLines = lines
            .Select(line => new PurchaseReceiptLineInput(line.ProductId, line.BatchNumber.Trim(), line.Expiry,
                line.Quantity, line.UnitCost, line.BonusQuantity,
                string.IsNullOrWhiteSpace(line.ShelfLocation) ? null : line.ShelfLocation.Trim()))
            .ToList();

        IsBusy = true;
        try
        {
            var input = new PurchaseReceiptInput(supplierId, orderNumber, supplierInvoiceNumber, supplierInvoiceDate,
                receiptLines);

            var result = await _gateway.PostGoodsReceiptAsync(input, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, _loc["orders.failed"]);
                return false;
            }

            // The received quantities and the order status are the server's, not the screen's: the posted receipt
            // is what moves them. A row this screen updated by itself went back to outstanding on the next refresh
            // and could be received a second time.
            await ReloadOrderAsync(order.Id);

            await LoadSelectedOrderAsync();
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["orders.receivedMessage"] + " " + result.Value.ReceiptNumber;
            SupplierInvoiceNumber = string.Empty;
            SupplierInvoiceDateText = string.Empty;
            RaiseTotals();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> PostReturnAsync()
    {
        if (ReturnLines.Count == 0)
        {
            StatusMessage = _loc["orders.linesRequired"];
            return false;
        }

        if (string.IsNullOrWhiteSpace(ReturnReason))
        {
            StatusMessage = _loc["orders.reasonRequired"];
            return false;
        }

        var missingBatch = ReturnLines.FirstOrDefault(line => line.SelectedBatch is null);
        if (missingBatch is not null)
        {
            StatusMessage = _loc["orders.batchRequired"];
            return false;
        }

        var over = ReturnLines.FirstOrDefault(line => line.Quantity > line.OnHand);
        if (over is not null)
        {
            StatusMessage = _loc["orders.returnExceeds"] + " " + over.OnHand.ToString("0.###", CultureInfo.InvariantCulture);
            return false;
        }

        if (_editingReturnId is { } draftId)
        {
            IsBusy = true;
            try
            {
                var posted = await _gateway.PostReturnDraftAsync(draftId, CancellationToken.None);
                if (!posted.IsSuccess || posted.Value is null)
                {
                    StatusMessage = DescribeError(posted.Error, _loc["orders.failed"]);
                    return false;
                }

                var postedRow = ComposeCreatedReturn(posted.Value, new SupplierReturnInput(
                    _selectedReturnSupplier?.Id, ReturnReason.Trim(), _returnType, [])) with { Status = "POSTED" };
                ReplaceReturn(postedRow);
                StatusTone = StatusToneOf.Saved;
                StatusMessage = _loc["orders.returned"] + " " + postedRow.Number + " · " + _loc.FormatMoney(postedRow.TotalCredit);
                ClearReturnEditor();
                return true;
            }
            finally
            {
                IsBusy = false;
            }
        }

        IsBusy = true;
        try
        {
            var input = new SupplierReturnInput(_selectedReturnSupplier?.Id ?? _selectedNewSupplier?.Id,
                ReturnReason.Trim(), _returnType,
                ReturnLines.Select(line => new SupplierReturnLineInput(line.SelectedBatch!.Id, line.Quantity)).ToList());

            var result = await _gateway.CreateReturnAsync(input, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, _loc["orders.failed"]);
                return false;
            }

            var created = ComposeCreatedReturn(result.Value, input);
            _loadedReturns.Insert(0, created);
            Returns.Insert(0, created);
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["orders.returned"] + " " + created.Number + " · " + _loc.FormatMoney(created.TotalCredit);
            ReturnLines.Clear();
            ReturnReason = string.Empty;
            RaiseTotals();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoadReturnEditorAsync(SupplierReturnDto draft)
    {
        var result = await _gateway.GetReturnAsync(draft.Id, CancellationToken.None);
        var header = result.IsSuccess && result.Value is not null ? result.Value : draft;

        ReturnLines.Clear();
        foreach (var line in header.Lines)
        {
            var batch = new BatchDto(line.BatchId, line.ProductId, line.BatchNumber, CairoTime.Today,
                "ACTIVE", line.Quantity, line.Quantity > 0 ? Math.Round(line.Credit / line.Quantity, 2) : 0m);
            ReturnLines.Add(new ReturnLineItem(line.Sku, line.ProductName, batch, line.Quantity));
        }

        ReturnReason = header.Reason;
        ReturnType = string.Equals(header.ReturnType, "EXPIRY", StringComparison.OrdinalIgnoreCase) ? "EXPIRY" : "STANDARD";
        _selectedReturnSupplier = null;
        OnPropertyChanged(nameof(SelectedReturnSupplier));
        _editingReturnId = header.Id;
        OnPropertyChanged(nameof(IsEditingDraft));
        OnPropertyChanged(nameof(ReturnEditorTitle));
        OnPropertyChanged(nameof(ReturnEditorHint));
        RaiseTotals();
    }

    public void ClearReturnEditor()
    {
        ReturnLines.Clear();
        ReturnReason = string.Empty;
        _editingReturnId = null;
        _selectedReturn = null;
        OnPropertyChanged(nameof(SelectedReturn));
        OnPropertyChanged(nameof(IsEditingDraft));
        OnPropertyChanged(nameof(ReturnEditorTitle));
        OnPropertyChanged(nameof(ReturnEditorHint));
        DeleteDraftCommand.RaiseCanExecuteChanged();
        RaiseTotals();
    }

    public async Task<bool> SaveDraftAsync()
    {
        if (ReturnLines.Count == 0)
        {
            StatusMessage = _loc["orders.linesRequired"];
            return false;
        }

        var missingBatch = ReturnLines.FirstOrDefault(line => line.SelectedBatch is null);
        if (missingBatch is not null)
        {
            StatusMessage = _loc["orders.batchRequired"];
            return false;
        }

        IsBusy = true;
        try
        {
            var lines = ReturnLines.Select(line => new SupplierReturnLineInput(line.SelectedBatch!.Id, line.Quantity)).ToList();
            var reason = string.IsNullOrWhiteSpace(ReturnReason) ? _loc["orders.draftReason"] : ReturnReason.Trim();

            if (_editingReturnId is { } id)
            {
                var updated = await _gateway.UpdateReturnAsync(id, reason, lines, CancellationToken.None);
                if (!updated.IsSuccess || updated.Value is null)
                {
                    StatusMessage = DescribeError(updated.Error, _loc["orders.failed"]);
                    return false;
                }

                ReplaceReturn(updated.Value);
                StatusTone = StatusToneOf.Saved;
                StatusMessage = _loc["orders.draftSaved"] + " " + updated.Value.Number;
                return true;
            }

            var input = new SupplierReturnInput(_selectedReturnSupplier?.Id, reason, _returnType, lines, true);
            var result = await _gateway.CreateReturnAsync(input, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, _loc["orders.failed"]);
                return false;
            }

            var created = ComposeCreatedReturn(result.Value, input) with { Status = "DRAFT" };
            _loadedReturns.Insert(0, created);
            Returns.Insert(0, created);
            _editingReturnId = created.Id;
            _selectedReturn = created;
            OnPropertyChanged(nameof(SelectedReturn));
            OnPropertyChanged(nameof(IsEditingDraft));
            OnPropertyChanged(nameof(ReturnEditorTitle));
            OnPropertyChanged(nameof(ReturnEditorHint));
            DeleteDraftCommand.RaiseCanExecuteChanged();
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["orders.draftSaved"] + " " + created.Number;
            RaiseTotals();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> DeleteDraftAsync()
    {
        if (_editingReturnId is not { } id)
        {
            StatusMessage = _loc["orders.selectDraft"];
            return false;
        }

        IsBusy = true;
        try
        {
            var result = await _gateway.DeleteReturnAsync(id, CancellationToken.None);
            if (!result.IsSuccess)
            {
                StatusMessage = DescribeError(result.Error, _loc["orders.failed"]);
                return false;
            }

            var removed = _loadedReturns.FirstOrDefault(item => item.Id == id);
            _loadedReturns.RemoveAll(item => item.Id == id);
            var row = Returns.FirstOrDefault(item => item.Id == id);
            if (row is not null)
            {
                Returns.Remove(row);
            }

            ClearReturnEditor();
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["orders.draftDeleted"] + " " + (removed?.Number ?? string.Empty);
            RaiseTotals();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ReplaceReturn(SupplierReturnDto updated)
    {
        for (var index = 0; index < Returns.Count; index++)
        {
            if (Returns[index].Id == updated.Id)
            {
                Returns[index] = updated;
                break;
            }
        }

        for (var index = 0; index < _loadedReturns.Count; index++)
        {
            if (_loadedReturns[index].Id == updated.Id)
            {
                _loadedReturns[index] = updated;
                break;
            }
        }

        _selectedReturn = updated;
        OnPropertyChanged(nameof(SelectedReturn));
        DeleteDraftCommand.RaiseCanExecuteChanged();
        RaiseTotals();
    }

    /// <summary>The F9 action of whichever tab is open, so the key and the button run the same code.</summary>
    public Task<bool> PrimaryActionAsync() => SelectedTab switch
    {
        1 => ReceiveAsync(),
        2 => PostReturnAsync(),
        4 => CreateReorderOrderAsync(),
        _ => PostOrderAsync()
    };

    /// <summary>Re-reads the lists with the date window the user typed, refusing a date it cannot parse.</summary>
    public async Task ApplyFiltersAsync()
    {
        if ((!string.IsNullOrWhiteSpace(FromDateText) && ParseDate(FromDateText) is null) ||
            (!string.IsNullOrWhiteSpace(ToDateText) && ParseDate(ToDateText) is null))
        {
            StatusMessage = _loc["orders.dateInvalid"];
            return;
        }

        await LoadOrdersAsync();
        await LoadReturnsAsync();
        StatusMessage = null;
    }

    public void SelectStatus(string? status)
    {
        _statusFilter = status ?? string.Empty;
        OnPropertyChanged(nameof(StatusFilter));
        OnPropertyChanged(nameof(IsStatusAll));
        OnPropertyChanged(nameof(IsStatusApproved));
        OnPropertyChanged(nameof(IsStatusPartlyReceived));
        OnPropertyChanged(nameof(IsStatusReceived));
        _ = LoadOrdersAsync();
    }

    public void SelectReturnType(string? returnType) =>
        ReturnType = string.Equals(returnType, "EXPIRY", StringComparison.OrdinalIgnoreCase) ? "EXPIRY" : "STANDARD";

    private ReorderGroup? _selectedReorderGroup;

    public ReorderGroup? SelectedReorderGroup
    {
        get => _selectedReorderGroup;
        set
        {
            if (SetProperty(ref _selectedReorderGroup, value))
            {
                OnPropertyChanged(nameof(ReorderLines));
                OnPropertyChanged(nameof(ReorderTotalLabel));
                CreateReorderOrderCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public IReadOnlyList<ReorderSuggestion> ReorderLines => _selectedReorderGroup?.Lines ?? [];

    public decimal ReorderTotal => _selectedReorderGroup?.Value ?? 0m;

    public string ReorderTotalLabel => _loc.FormatMoney(ReorderTotal);

    public int ReorderItemCount => ReorderGroups.Sum(group => group.LineCount);

    public string ReorderCountLabel => ReorderItemCount.ToString(CultureInfo.InvariantCulture);

    /// <summary>Reads the items under their minimum and groups the suggestions by the supplier who last supplied them.</summary>
    public async Task LoadReorderAsync()
    {
        IsBusy = true;
        try
        {
            await FetchReorderAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Reads the suggestions without touching the busy flag, so a reload can run inside another action.</summary>
    private async Task FetchReorderAsync()
    {
        {
            var result = await _gateway.GetReorderSuggestionsAsync(null, CancellationToken.None);
            ReorderGroups.Clear();
            SelectedReorderGroup = null;

            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, _loc["orders.reorderFailed"]);
                return;
            }

            foreach (var group in result.Value
                         .GroupBy(item => (item.LastSupplierId, Name: string.IsNullOrWhiteSpace(item.LastSupplierName)
                             ? _loc["orders.noSupplier"]
                             : item.LastSupplierName))
                         .OrderBy(group => group.Key.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var lines = group.Select(item => new ReorderSuggestion(item)).ToList();
                var suggestion = new ReorderGroup(group.Key.LastSupplierId, group.Key.Name, lines);

                // A quantity he changes has to move the supplier's value and the order total with it: a value
                // left at the suggested figure while the quantity says otherwise is the number he would trust.
                foreach (var line in lines)
                {
                    line.PropertyChanged += (_, changed) =>
                    {
                        if (changed.PropertyName is nameof(ReorderSuggestion.Quantity))
                        {
                            suggestion.RefreshTotals();
                            OnPropertyChanged(nameof(ReorderTotalLabel));
                        }
                    };
                }

                ReorderGroups.Add(suggestion);
            }

            SelectedReorderGroup = ReorderGroups.FirstOrDefault();
            StatusMessage = ReorderItemCount == 0 ? _loc["orders.reorderEmpty"] : null;
            OnPropertyChanged(nameof(ReorderItemCount));
            OnPropertyChanged(nameof(ReorderCountLabel));
            OnPropertyChanged(nameof(ReorderLines));
            OnPropertyChanged(nameof(ReorderTotalLabel));
        }
    }

    /// <summary>Turns the selected supplier's suggestions into a purchase order, keeping whatever quantities he left.</summary>
    public async Task<bool> CreateReorderOrderAsync()
    {
        if (_selectedReorderGroup is not { } group || group.LineCount == 0)
        {
            StatusMessage = _loc["orders.selectSuggestion"];
            return false;
        }

        var lines = group.Lines.Where(line => line.Quantity > 0).ToList();
        if (lines.Count == 0)
        {
            StatusMessage = _loc["orders.linesRequired"];
            return false;
        }

        IsBusy = true;
        try
        {
            var input = new PurchaseOrderInput(group.SupplierId, CairoTime.Today.AddDays(3),
                _loc["orders.reorderNote"] + " · " + group.SupplierName,
                lines.Select(line => new PurchaseOrderLineInput(line.ProductId, line.Quantity, line.LastCost)).ToList());

            var result = await _gateway.CreateOrderAsync(input, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, _loc["orders.failed"]);
                return false;
            }

            var created = ComposeSuggestionOrder(result.Value, input, group, lines);
            _loadedOrders.Insert(0, created);
            Orders.Insert(0, created);
            OnPropertyChanged(nameof(VisibleOrders));

            // The suggestion list is re-read before the confirmation is written, so the buyer sees the order
            // number and the group he just ordered is gone from the list instead of inviting a second order.
            await FetchReorderAsync();
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["orders.created"] + " " + created.Number;
            SelectedTab = 1;
            SelectedOrder = created;
            RaiseTotals();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private PurchaseOrderDto ComposeSuggestionOrder(PurchaseOrderDto response, PurchaseOrderInput input,
        ReorderGroup group, IReadOnlyList<ReorderSuggestion> lines)
    {
        var supplier = Suppliers.FirstOrDefault(candidate => candidate.Id == group.SupplierId);
        var mapped = lines.Select(line => new PurchaseOrderLineDto(Guid.NewGuid(), line.ProductId, line.Name,
            Guid.Empty, line.Quantity, line.LastCost, 0m, line.Quantity)).ToList();
        var total = Math.Round(mapped.Sum(line => line.LineTotal), 2, MidpointRounding.AwayFromZero);

        return new PurchaseOrderDto(response.Id,
            string.IsNullOrWhiteSpace(response.Number) ? "-" : response.Number,
            group.SupplierId ?? supplier?.Id ?? Guid.Empty,
            supplier?.Name ?? group.SupplierName,
            CairoTime.Today, input.ExpectedDate,
            string.IsNullOrWhiteSpace(response.Status) ? "APPROVED" : response.Status,
            input.Notes, response.Total > 0 ? response.Total : total, 0m, mapped);
    }

    private async Task LoadSuppliersAsync()
    {
        var result = await _gateway.GetSuppliersAsync(null, CancellationToken.None);
        Suppliers.Clear();
        Balances.Clear();
        SupplierFilterOptions.Clear();
        SupplierFilterOptions.Add(new SupplierOption(null, _loc["orders.allSuppliers"]));

        if (result.IsSuccess && result.Value is not null)
        {
            foreach (var supplier in result.Value)
            {
                Suppliers.Add(supplier);
                Balances.Add(supplier);
                SupplierFilterOptions.Add(new SupplierOption(supplier.Id, supplier.Name));
            }

            _selectedNewSupplier ??= Suppliers.FirstOrDefault();
            _selectedReturnSupplier ??= Suppliers.FirstOrDefault();
            OnPropertyChanged(nameof(SelectedNewSupplier));
            OnPropertyChanged(nameof(SelectedReturnSupplier));
            OnPropertyChanged(nameof(BalanceLabel));
            return;
        }

        StatusMessage = DescribeError(result.Error, _loc["orders.failed"]);
    }

    private async Task LoadReturnsAsync()
    {
        var filter = new OrderFilter(null, _selectedSupplierFilter?.Id, ParseDate(FromDateText), ParseDate(ToDateText),
            1, 200);
        var result = await _gateway.GetReturnsAsync(filter, CancellationToken.None);
        Returns.Clear();

        if (result.IsSuccess && result.Value is not null)
        {
            _loadedReturns.Clear();
            _loadedReturns.AddRange(result.Value);
            foreach (var item in result.Value)
            {
                Returns.Add(item);
            }

            return;
        }

        foreach (var item in _loadedReturns)
        {
            Returns.Add(item);
        }
    }

    private bool Matches(PurchaseOrderDto order)
    {
        if (!string.IsNullOrEmpty(_statusFilter) &&
            !string.Equals(order.Status, _statusFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (_selectedSupplierFilter?.Id is { } supplierId && order.SupplierId != supplierId)
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(SearchText) ||
               order.Number.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
               order.SupplierLabel.Contains(SearchText, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Fills in what the create response leaves out: the server answers with ids, the number and the total,
    /// while the supplier name and the product names are known here from the draft the user typed.
    /// </summary>
    private PurchaseOrderDto ComposeCreatedOrder(PurchaseOrderDto response, PurchaseOrderInput input)
    {
        var supplier = Suppliers.FirstOrDefault(candidate => candidate.Id == response.SupplierId)
                       ?? Suppliers.FirstOrDefault(candidate => candidate.Id == input.SupplierId)
                       ?? _selectedNewSupplier;

        var lines = response.Lines.Count > 0 && response.Lines.All(line => !string.IsNullOrWhiteSpace(line.ProductName))
            ? response.Lines
            : NewOrderLines.Select(line => new PurchaseOrderLineDto(Guid.NewGuid(), line.ProductId, line.NameEn,
                Guid.Empty, line.Quantity, line.UnitCost, 0m, line.Quantity)).ToList();

        var total = response.Total > 0
            ? response.Total
            : Math.Round(lines.Sum(line => line.LineTotal), 2, MidpointRounding.AwayFromZero);

        return new PurchaseOrderDto(response.Id, string.IsNullOrWhiteSpace(response.Number) ? "-" : response.Number,
            response.SupplierId == Guid.Empty ? supplier?.Id ?? Guid.Empty : response.SupplierId,
            string.IsNullOrWhiteSpace(response.SupplierName) ? supplier?.Name ?? string.Empty : response.SupplierName,
            response.OrderDate, input.ExpectedDate, string.IsNullOrWhiteSpace(response.Status) ? "APPROVED" : response.Status,
            input.Notes, total, response.ReceivedTotal, lines);
    }

    /// <summary>Applies a posted receipt to the order in hand, so the row reflects it even if the reload lags.</summary>
    /// <summary>
    /// Replaces the row with the server's copy. Used after a receipt so the screen shows the quantities and the
    /// status the server wrote, and cannot re-receive an order it only thinks is outstanding.
    /// </summary>
    private async Task ReloadOrderAsync(Guid orderId)
    {
        var detail = await _gateway.GetOrderAsync(orderId, CancellationToken.None);
        if (!detail.IsSuccess || detail.Value is not { } loaded)
        {
            return;
        }

        var index = Orders.IndexOf(Orders.FirstOrDefault(row => row.Id == loaded.Id)!);
        if (index >= 0)
        {
            Orders[index] = loaded;
        }

        var loadedIndex = _loadedOrders.FindIndex(row => row.Id == loaded.Id);
        if (loadedIndex >= 0)
        {
            _loadedOrders[loadedIndex] = loaded;
        }

        _selectedOrder = loaded;
        OnPropertyChanged(nameof(SelectedOrder));
        OnPropertyChanged(nameof(SelectedOrderTitle));
        OnPropertyChanged(nameof(VisibleOrders));
    }

    private SupplierReturnDto ComposeCreatedReturn(SupplierReturnDto response, SupplierReturnInput input)
    {
        var supplier = Suppliers.FirstOrDefault(candidate => candidate.Id == response.SupplierId)
                       ?? Suppliers.FirstOrDefault(candidate => candidate.Id == input.SupplierId);

        var lines = response.Lines.Count > 0 && response.Lines.All(line => !string.IsNullOrWhiteSpace(line.ProductName))
            ? response.Lines
            : ReturnLines.Select(line => new SupplierReturnLineDto(Guid.NewGuid(), line.SelectedBatch?.Id ?? Guid.Empty,
                line.SelectedBatch?.BatchNumber ?? string.Empty, line.ProductName, line.Quantity, line.Credit)).ToList();

        var credit = response.TotalCredit > 0
            ? response.TotalCredit
            : Math.Round(lines.Sum(line => line.Credit), 2, MidpointRounding.AwayFromZero);

        return new SupplierReturnDto(response.Id, string.IsNullOrWhiteSpace(response.Number) ? "-" : response.Number,
            input.ReturnType, supplier?.Id ?? response.SupplierId, supplier?.Name ?? response.SupplierName,
            response.ReturnDate, string.IsNullOrWhiteSpace(response.Status) ? "POSTED" : response.Status, credit, lines);
    }

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(NewOrderTotal));
        OnPropertyChanged(nameof(ReceiveTotal));
        OnPropertyChanged(nameof(ReceiveTotalLabel));
        OnPropertyChanged(nameof(ReturnCredit));
        OnPropertyChanged(nameof(ReturnCreditLabel));
        OnPropertyChanged(nameof(ReturnedCredit));
        OnPropertyChanged(nameof(SelectedSupplierBalance));
        OnPropertyChanged(nameof(OrderCountLabel));
        OnPropertyChanged(nameof(LineCountLabel));
        OnPropertyChanged(nameof(OrderTotalLabel));
        OnPropertyChanged(nameof(ReturnsLabel));
        OnPropertyChanged(nameof(BalanceLabel));
        OnPropertyChanged(nameof(ReceiveQuantity));
        PostOrderCommand.RaiseCanExecuteChanged();
        PostReturnCommand.RaiseCanExecuteChanged();
        ReceiveCommand.RaiseCanExecuteChanged();
    }

    private static DateOnly? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return DateOnly.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
    }

    private string DescribeError(ApiErrorBody? error, string fallback)
    {
        if (error is null)
        {
            return fallback;
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? fallback : error.Message!;
    }

    /// <summary>
    /// The catalogue's product as the screens' own item shape. The route has no counterpart in the catalogue
    /// read, so it is left empty rather than invented: an order line does not use it.
    /// </summary>
    private static MedicineDto ToMedicine(Pharmacy.Application.Abstractions.CatalogueProduct product) =>
        new(product.Id, product.Sku, product.NameAr, product.NameEn, product.GenericName, product.DosageForm, null,
            product.UnitsPerPack, product.SellingPrice, product.RequiresRx, product.ControlSchedule ?? string.Empty,
            product.IsActive);
}

/// <summary>One entry of the supplier filter: no id means every supplier.</summary>
public sealed record SupplierOption(Guid? Id, string Name);
