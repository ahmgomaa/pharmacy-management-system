using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Calendar;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Reports;

/// <summary>
/// The reports screen: one named report per tab, all of them read from GET /reports/{name}.
/// The date range applies to the two reports that are dated; stock on hand is a snapshot.
/// </summary>
public sealed class ReportsViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private readonly Func<DateOnly> _today;
    private string _fromText;
    private string _toText;
    private string? _statusMessage;
    private bool _isBusy;
    private int _selectedTab;
    private ItemSalesViewRow? _selectedItem;
    private string _movementFilter = string.Empty;
    private decimal _openingBalance;
    private string _itemGroupBy = "item";
    private IReadOnlyList<ItemSalesRowDto> _itemSales = Array.Empty<ItemSalesRowDto>();
    private IReadOnlyList<ItemSalesViewRow> _itemGroups = Array.Empty<ItemSalesViewRow>();

    public ReportsViewModel(IApiClient apiClient, Loc loc, Func<DateOnly>? today = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _today = today ?? (() => DateOnly.FromDateTime(DateTime.Today));

        var todayValue = _today();
        _fromText = FormatDate(todayValue.AddDays(-30));
        _toText = FormatDate(todayValue);

        SalesRows = new ObservableCollection<SalesSummaryRowDto>();
        StockRows = new ObservableCollection<StockOnHandRowDto>();
        ProfitRows = new ObservableCollection<ProfitRowDto>();
        Calendar = new SalesCalendar(apiClient, loc, _today, todayValue);
        ItemRows = new ObservableCollection<ItemSalesViewRow>();
        ItemLines = new ObservableCollection<ItemSaleLineDto>();
        MovementRows = new ObservableCollection<StockMovementRowDto>();
        SalesInvoiceRows = new ObservableCollection<SalesInvoiceRowDto>();
        PurchaseInvoiceRows = new ObservableCollection<PurchaseInvoiceRowDto>();
        SetRangeCommand = new AsyncRelayCommand<string>(range => { ApplyRange(range); return LoadAsync(); });
        GroupByCommand = new RelayCommand<string>(mode => ItemGroupBy = string.IsNullOrWhiteSpace(mode) ? "item" : mode);
        ToggleGroupCommand = new RelayCommand<ItemSalesViewRow>(ToggleGroup);
        EditSalesInvoiceCommand = new RelayCommand<SalesInvoiceRowDto>(row =>
        {
            if (row is not null)
            {
                EditSalesInvoiceRequested?.Invoke(row.Id);
            }
        });
        MovementFilterCommand = new AsyncRelayCommand(LoadMovementsAsync, () => !IsBusy);
        RunCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
    }

    public ObservableCollection<SalesSummaryRowDto> SalesRows { get; }

    public ObservableCollection<StockOnHandRowDto> StockRows { get; }

    public ObservableCollection<ProfitRowDto> ProfitRows { get; }

    public SalesCalendar Calendar { get; }

    public ObservableCollection<ItemSalesViewRow> ItemRows { get; }

    public ObservableCollection<ItemSaleLineDto> ItemLines { get; }

    public ItemSalesViewRow? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (SetProperty(ref _selectedItem, value))
            {
                OnPropertyChanged(nameof(ItemLinesTitle));
                _ = value is null || value.IsItem ? LoadItemLinesAsync() : Task.CompletedTask;
            }
        }
    }

    public string ItemGroupBy
    {
        get => _itemGroupBy;
        set
        {
            if (SetProperty(ref _itemGroupBy, value))
            {
                RebuildItemRows();
                OnPropertyChanged(nameof(IsGroupedByItem));
                OnPropertyChanged(nameof(IsGroupedByCategory));
                OnPropertyChanged(nameof(IsGroupedBySupplier));
            }
        }
    }

    public bool IsGroupedByItem => _itemGroupBy == "item";

    public bool IsGroupedByCategory => _itemGroupBy == "category";

    public bool IsGroupedBySupplier => _itemGroupBy == "supplier";

    public RelayCommand<string> GroupByCommand { get; private set; } = default!;

    public RelayCommand<ItemSalesViewRow> ToggleGroupCommand { get; private set; } = default!;

    /// <summary>Set by the shell so an invoice opens in the till it was written on, not in a dialog.</summary>
    public Action<Guid>? EditSalesInvoiceRequested { get; set; }

    public RelayCommand<SalesInvoiceRowDto> EditSalesInvoiceCommand { get; private set; } = default!;

    public string ItemCountLabel => _itemSales.Count.ToString(CultureInfo.InvariantCulture);

    public string ItemQuantityLabel => _itemGroups.Sum(row => row.Quantity).ToString("0.###", CultureInfo.InvariantCulture);

    public string ItemValueLabel => _loc.FormatMoney(_itemGroups.Sum(row => row.Value));

    public string ItemLinesTitle => _selectedItem is null || !_selectedItem.IsItem ? string.Empty : _selectedItem.NameEn;

    public string ItemLinesTotalLabel => _loc.FormatMoney(ItemLines.Sum(line => line.Value));

    public int SelectedTab
    {
        get => _selectedTab;
        set => SetProperty(ref _selectedTab, value);
    }

    public AsyncRelayCommand RunCommand { get; }

    public AsyncRelayCommand<string> SetRangeCommand { get; }

    public AsyncRelayCommand MovementFilterCommand { get; }

    public ObservableCollection<StockMovementRowDto> MovementRows { get; }

    public ObservableCollection<SalesInvoiceRowDto> SalesInvoiceRows { get; }

    public ObservableCollection<PurchaseInvoiceRowDto> PurchaseInvoiceRows { get; }

    public string SalesInvoiceCountLabel => SalesInvoiceRows.Count.ToString(CultureInfo.InvariantCulture);

    public string SalesInvoiceTotalLabel => _loc.FormatMoney(SalesInvoiceRows.Sum(row => row.Total));

    public string SalesInvoiceRemainingLabel => _loc.FormatMoney(SalesInvoiceRows.Sum(row => row.Remaining));

    public string PurchaseInvoiceCountLabel => PurchaseInvoiceRows.Count.ToString(CultureInfo.InvariantCulture);

    public string PurchaseInvoiceTotalLabel => _loc.FormatMoney(PurchaseInvoiceRows.Sum(row => row.Total));

    public string PurchaseInvoiceRemainingLabel => _loc.FormatMoney(PurchaseInvoiceRows.Sum(row => row.Remaining));

    public string MovementFilter
    {
        get => _movementFilter;
        set => SetProperty(ref _movementFilter, value);
    }

    public string OpeningBalanceLabel => _loc.FormatMoney(_openingBalance);

    public bool HasOpeningBalance => !string.IsNullOrWhiteSpace(MovementFilter);

    public string MovementInLabel => MovementRows.Sum(row => row.In).ToString("0.###", CultureInfo.InvariantCulture);

    public string MovementOutLabel => MovementRows.Sum(row => row.Out).ToString("0.###", CultureInfo.InvariantCulture);

    public string MovementCountLabel => MovementRows.Count.ToString(CultureInfo.InvariantCulture);

    public string FromText
    {
        get => _fromText;
        set => SetProperty(ref _fromText, value);
    }

    public string ToText
    {
        get => _toText;
        set => SetProperty(ref _toText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RunCommand.RaiseCanExecuteChanged();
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

    public string SalesReceiptsLabel => SalesRows.Sum(row => row.Receipts).ToString(CultureInfo.InvariantCulture);

    public string SalesTotalLabel => _loc.FormatMoney(SalesRows.Sum(row => row.Total));

    public string StockItemCountLabel => StockRows.Count.ToString(CultureInfo.InvariantCulture);

    public string StockUnitsLabel => StockRows.Sum(row => row.OnHand).ToString("0.###", CultureInfo.InvariantCulture);

    public string StockAvailableLabel => StockRows.Sum(row => row.Available).ToString("0.###", CultureInfo.InvariantCulture);

    public string StockQuarantinedLabel => StockRows.Sum(row => row.Quarantined).ToString("0.###", CultureInfo.InvariantCulture);

    public string StockExpiredLabel => StockRows.Sum(row => row.Expired).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Short of the reorder minimum on what can be sold, which is the figure that costs a sale.</summary>
    public string StockBelowMinimumLabel => StockRows
        .Count(row => row.IsBelowMinimum)
        .ToString(CultureInfo.InvariantCulture);

    public string ProfitRevenueLabel => _loc.FormatMoney(ProfitRows.Sum(row => row.Revenue));

    public string ProfitCostLabel => _loc.FormatMoney(ProfitRows.Sum(row => row.Cost));

    public string ProfitNetLabel => _loc.FormatMoney(ProfitRows.Sum(row => row.Profit));

    public async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (!TryReadRange(out var from, out var to))
        {
            StatusMessage = _loc["reports.badDate"];
            return;
        }

        IsBusy = true;
        var failures = 0;
        try
        {
            var sales = await _apiClient.GetSalesSummaryAsync(from, to, CancellationToken.None);
            SalesRows.Clear();
            if (sales.IsSuccess && sales.Value is not null)
            {
                foreach (var row in sales.Value.OrderBy(row => row.Day))
                {
                    SalesRows.Add(row);
                }
            }
            else
            {
                failures++;
            }

            var stock = await _apiClient.GetStockOnHandAsync(CancellationToken.None);
            StockRows.Clear();
            if (stock.IsSuccess && stock.Value is not null)
            {
                foreach (var row in stock.Value.OrderBy(row => row.NameEn))
                {
                    StockRows.Add(row);
                }
            }
            else
            {
                failures++;
            }

            var profit = await _apiClient.GetProfitAsync(from, to, CancellationToken.None);
            ProfitRows.Clear();
            if (profit.IsSuccess && profit.Value is not null)
            {
                foreach (var row in profit.Value.OrderBy(row => row.Day))
                {
                    ProfitRows.Add(row);
                }
            }
            else
            {
                failures++;
            }

            var items = await _apiClient.GetItemSalesAsync(from, to, CancellationToken.None);
            ItemRows.Clear();
            ItemLines.Clear();
            _selectedItem = null;
            OnPropertyChanged(nameof(SelectedItem));
            OnPropertyChanged(nameof(ItemLinesTitle));
            _itemSales = items.IsSuccess && items.Value is not null ? items.Value : Array.Empty<ItemSalesRowDto>();
            if (!items.IsSuccess)
            {
                failures++;
            }

            RebuildItemRows();

            var salesInvoices = await _apiClient.GetSalesInvoicesAsync(from, to, CancellationToken.None);
            SalesInvoiceRows.Clear();
            if (salesInvoices.IsSuccess && salesInvoices.Value is not null)
            {
                foreach (var row in salesInvoices.Value)
                {
                    SalesInvoiceRows.Add(row);
                }
            }
            else
            {
                failures++;
            }

            var purchaseInvoices = await _apiClient.GetPurchaseInvoicesAsync(from, to, CancellationToken.None);
            PurchaseInvoiceRows.Clear();
            if (purchaseInvoices.IsSuccess && purchaseInvoices.Value is not null)
            {
                foreach (var row in purchaseInvoices.Value)
                {
                    PurchaseInvoiceRows.Add(row);
                }
            }
            else
            {
                failures++;
            }

            await LoadMovementsAsync();
            await Calendar.ShowMonthAsync(to);

            StatusMessage = failures > 0 ? _loc["reports.failed"] : null;
            RaiseTotals();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RebuildItemRows()
    {
        ItemRows.Clear();
        ItemLines.Clear();
        _selectedItem = null;
        OnPropertyChanged(nameof(SelectedItem));
        OnPropertyChanged(nameof(ItemLinesTitle));

        var total = _itemSales.Sum(row => row.Value);
        decimal Share(decimal value) => total <= 0m ? 0m : Math.Round(value * 100m / total, 1, MidpointRounding.AwayFromZero);

        if (_itemGroupBy == "item")
        {
            _itemGroups = _itemSales
                .OrderByDescending(row => row.Quantity)
                .ThenBy(row => row.NameEn)
                .Select(row => new ItemSalesViewRow(row, row.NameEn, row.MedicineId, row.Quantity, row.Value, Share(row.Value)))
                .ToList();
            foreach (var row in _itemGroups)
            {
                ItemRows.Add(row);
            }
        }
        else
        {
            _itemGroups = _itemSales
                .GroupBy(row => _itemGroupBy == "category" ? row.Category : row.Supplier)
                .OrderByDescending(group => group.Sum(row => row.Value))
                .ThenBy(group => group.Key)
                .Select(group =>
                {
                    var children = group
                        .OrderByDescending(row => row.Quantity)
                        .ThenBy(row => row.NameEn)
                        .Select(row => new ItemSalesViewRow(row, row.NameEn, row.MedicineId, row.Quantity, row.Value, Share(row.Value)))
                        .ToList();
                    var quantity = group.Sum(row => row.Quantity);
                    var value = group.Sum(row => row.Value);
                    return new ItemSalesViewRow(null, group.Key, Guid.Empty, quantity, value, Share(value), children);
                })
                .ToList();
            foreach (var row in _itemGroups)
            {
                ItemRows.Add(row);
            }
        }

        OnPropertyChanged(nameof(ItemCountLabel));
        OnPropertyChanged(nameof(ItemQuantityLabel));
        OnPropertyChanged(nameof(ItemValueLabel));
    }

    private void ToggleGroup(ItemSalesViewRow? group)
    {
        if (group is null || !group.IsGroup)
        {
            return;
        }

        var index = ItemRows.IndexOf(group);
        if (index < 0)
        {
            return;
        }

        if (group.IsExpanded)
        {
            foreach (var child in group.Children)
            {
                ItemRows.Remove(child);
            }

            group.IsExpanded = false;
            return;
        }

        var at = index + 1;
        foreach (var child in group.Children)
        {
            ItemRows.Insert(at++, child);
        }

        group.IsExpanded = true;
    }

    private void ApplyRange(string? range)
    {
        var today = _today();
        var (start, end) = (range ?? string.Empty).ToLowerInvariant() switch
        {
            "today" => (today, today),
            "week" => (today.AddDays(-(((int)today.DayOfWeek + 1) % 7)), today),
            "month" => (new DateOnly(today.Year, today.Month, 1), today),
            _ => (today.AddDays(-30), today)
        };

        FromText = FormatDate(start);
        ToText = FormatDate(end);
    }

    public async Task LoadMovementsAsync()
    {
        if (!TryReadRange(out var from, out var to))
        {
            return;
        }

        var movements = await _apiClient.GetStockMovementsAsync(MovementFilter, from, to, CancellationToken.None);
        MovementRows.Clear();
        _openingBalance = 0m;
        if (movements.IsSuccess && movements.Value is not null)
        {
            foreach (var row in movements.Value)
            {
                MovementRows.Add(row);
            }

            if (!string.IsNullOrWhiteSpace(MovementFilter))
            {
                // The first row of a filtered view carries the balance the item started the range with.
                var first = movements.Value.FirstOrDefault();
                if (first is not null)
                {
                    _openingBalance = first.Balance - first.In + first.Out;
                }
            }
        }

        OnPropertyChanged(nameof(OpeningBalanceLabel));
        OnPropertyChanged(nameof(HasOpeningBalance));
        OnPropertyChanged(nameof(MovementInLabel));
        OnPropertyChanged(nameof(MovementOutLabel));
        OnPropertyChanged(nameof(MovementCountLabel));
    }

    public async Task LoadItemLinesAsync()
    {
        ItemLines.Clear();
        OnPropertyChanged(nameof(ItemLinesTitle));
        if (_selectedItem is null || _selectedItem.MedicineId == Guid.Empty)
        {
            OnPropertyChanged(nameof(ItemLinesTotalLabel));
            return;
        }

        if (!TryReadRange(out var from, out var to))
        {
            return;
        }

        var lines = await _apiClient.GetItemSaleLinesAsync(_selectedItem.MedicineId, from, to, CancellationToken.None);
        if (lines.IsSuccess && lines.Value is not null)
        {
            foreach (var line in lines.Value.OrderBy(line => line.Day))
            {
                ItemLines.Add(line);
            }
        }

        OnPropertyChanged(nameof(ItemLinesTotalLabel));
    }

    /// <summary>Opens the calendar tab on a given day with that day's receipts, for a day picked elsewhere.</summary>
    public async Task ShowCalendarAsync(DateOnly day)
    {
        SelectedTab = 6;
        await Calendar.ShowMonthAsync(day);
        var cell = Calendar.Cells.FirstOrDefault(candidate => !candidate.IsEmpty && candidate.Date == day);
        if (cell is not null)
        {
            await Calendar.SelectDayAsync(cell);
        }
    }

    private bool TryReadRange(out DateOnly from, out DateOnly to)
    {
        from = default;
        to = default;

        var hasFrom = DateOnly.TryParseExact(FromText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out from);
        var hasTo = DateOnly.TryParseExact(ToText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out to);

        return hasFrom && hasTo && from <= to;
    }

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(SalesInvoiceCountLabel));
        OnPropertyChanged(nameof(SalesInvoiceTotalLabel));
        OnPropertyChanged(nameof(SalesInvoiceRemainingLabel));
        OnPropertyChanged(nameof(PurchaseInvoiceCountLabel));
        OnPropertyChanged(nameof(PurchaseInvoiceTotalLabel));
        OnPropertyChanged(nameof(PurchaseInvoiceRemainingLabel));
        OnPropertyChanged(nameof(ItemCountLabel));
        OnPropertyChanged(nameof(ItemQuantityLabel));
        OnPropertyChanged(nameof(ItemValueLabel));
        OnPropertyChanged(nameof(SalesReceiptsLabel));
        OnPropertyChanged(nameof(SalesTotalLabel));
        OnPropertyChanged(nameof(StockItemCountLabel));
        OnPropertyChanged(nameof(StockUnitsLabel));
        OnPropertyChanged(nameof(StockAvailableLabel));
        OnPropertyChanged(nameof(StockQuarantinedLabel));
        OnPropertyChanged(nameof(StockExpiredLabel));
        OnPropertyChanged(nameof(StockBelowMinimumLabel));
        OnPropertyChanged(nameof(ProfitRevenueLabel));
        OnPropertyChanged(nameof(ProfitCostLabel));
        OnPropertyChanged(nameof(ProfitNetLabel));
    }

    private static string FormatDate(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
