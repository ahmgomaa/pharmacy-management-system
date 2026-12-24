using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

using Pharmacy.Desktop.Core.Data;

namespace Pharmacy.Desktop.Core.Modules.Delivery;

public sealed class DeliveryOrderRow
{
    private readonly Loc _loc;

    public DeliveryOrderRow(DeliveryOrderRowDto row, Loc loc)
    {
        Row = row;
        _loc = loc;
    }

    public DeliveryOrderRowDto Row { get; }

    public Guid Id => Row.Id;

    public string InvoiceNumber => Row.InvoiceNumber;

    public string Address => Row.DeliveryAddress;

    public string SaleDateLabel => Row.SaleDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public string SaleTotalLabel => _loc.FormatMoney(Row.SaleTotal);

    public string FeeLabel => _loc.FormatMoney(Row.DeliveryFee);

    public string CodLabel => _loc.FormatMoney(Row.CodAmount);

    public string CourierLabel => string.IsNullOrWhiteSpace(Row.CourierName) ? "-" : Row.CourierName;

    public string StatusLabel => Row.Status switch
    {
        "PENDING" => _loc["delivery.status.pending"],
        "ASSIGNED" => _loc["delivery.status.assigned"],
        "OUT_FOR_DELIVERY" => _loc["delivery.status.out"],
        "DELIVERED" => _loc["delivery.status.delivered"],
        _ => Row.Status
    };

    public bool CanDispatch => Row.CanDispatch;

    public bool CanDeliver => Row.CanDeliver;
}

public sealed class DeliveryOrdersViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    // The terminal's own database, when this copy of the program sits on one. Null on a machine that only
    // talks to a server, and then the board asks the server as it always did.
    private readonly Pharmacy.Desktop.Core.Data.DeliveryOrdersGateway? _local;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private string _statusFilter = "ALL";
    private string? _statusMessage;
    private bool _isBusy;
    private DeliveryOrderRow? _selected;
    private DeliveryOrderCountsDto _counts = new(0, 0, 0);

    public DeliveryOrdersViewModel(IApiClient apiClient, Loc loc,
        Pharmacy.Desktop.Core.Data.DeliveryOrdersGateway? local = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _local = local;

        AllRows = new ObservableCollection<DeliveryOrderRow>();
        Orders = new ObservableCollection<DeliveryOrderRow>();
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        DispatchCommand = new RelayCommand(OpenDispatch, () => _selected is { CanDispatch: true });
        DeliverCommand = new AsyncRelayCommand(DeliverAsync, () => !IsBusy && _selected is { CanDeliver: true });
    }

    public event Action<DeliveryDispatchViewModel>? DispatchRequested;

    public ObservableCollection<DeliveryOrderRow> AllRows { get; }

    public ObservableCollection<DeliveryOrderRow> Orders { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand DispatchCommand { get; }

    public AsyncRelayCommand DeliverCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                ApplyFilter();
            }
        }
    }

    public string StatusFilter
    {
        get => _statusFilter;
        set
        {
            if (SetProperty(ref _statusFilter, value))
            {
                OnPropertyChanged(nameof(IsAll));
                OnPropertyChanged(nameof(IsPending));
                OnPropertyChanged(nameof(IsOut));
                OnPropertyChanged(nameof(IsDelivered));
                ApplyFilter();
            }
        }
    }

    public bool IsAll
    {
        get => _statusFilter == "ALL";
        set
        {
            if (value)
            {
                StatusFilter = "ALL";
            }
        }
    }

    public bool IsPending
    {
        get => _statusFilter == "PENDING";
        set
        {
            if (value)
            {
                StatusFilter = "PENDING";
            }
        }
    }

    public bool IsOut
    {
        get => _statusFilter == "OUT_FOR_DELIVERY";
        set
        {
            if (value)
            {
                StatusFilter = "OUT_FOR_DELIVERY";
            }
        }
    }

    public bool IsDelivered
    {
        get => _statusFilter == "DELIVERED";
        set
        {
            if (value)
            {
                StatusFilter = "DELIVERED";
            }
        }
    }

    public DeliveryOrderRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                DispatchCommand.RaiseCanExecuteChanged();
                DeliverCommand.RaiseCanExecuteChanged();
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
                DeliverCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string PendingLabel => _counts.Pending.ToString(CultureInfo.InvariantCulture);

    public string OutLabel => _counts.OutForDelivery.ToString(CultureInfo.InvariantCulture);

    public string DeliveredLabel => _counts.Delivered.ToString(CultureInfo.InvariantCulture);

    public bool IsEmpty => Orders.Count == 0;

    public string EmptyMessage => _loc["delivery.empty"];

    public string DispatchLabel => _loc["delivery.dispatch"] + " (F9)";

    public string DeliverLabel => _loc["delivery.deliver"] + " (F10)";

    public string RefreshLabel => _loc["medicines.refresh"] + " (F5)";

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            // The board is rows in the terminal's own database - the orders and the branch's counts by state -
            // so it is read from here first. A copy with no database asks the server, as it always did.
            var localCounts = _local is null ? null : await _local.GetCountsAsync(CancellationToken.None);
            var localOrders = localCounts is null || _local is null
                ? null
                : await _local.GetOrdersAsync(null, 200, CancellationToken.None);
            if (localCounts is not null && localOrders is not null)
            {
                AllRows.Clear();
                foreach (var summary in localOrders)
                {
                    AllRows.Add(new DeliveryOrderRow(ToDto(summary), _loc));
                }

                _counts = new DeliveryOrderCountsDto(localCounts.Pending, localCounts.OutForDelivery,
                    localCounts.Delivered);
                // status-tone: refusals only - every message this screen writes is a refusal or a warning, which is the
                // tone these have always been drawn in; a save or a note must name its tone instead of relying on this.
                StatusMessage = null;
                Selected = null;
                OnPropertyChanged(nameof(PendingLabel));
                OnPropertyChanged(nameof(OutLabel));
                OnPropertyChanged(nameof(DeliveredLabel));
                ApplyFilter();
                return;
            }

            var result = await _apiClient.GetDeliveryOrdersAsync(null, CancellationToken.None);
            AllRows.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, "delivery.failed");
                ApplyFilter();
                return;
            }

            foreach (var row in result.Value.Items)
            {
                AllRows.Add(new DeliveryOrderRow(row, _loc));
            }

            _counts = result.Value.Counts;
            StatusMessage = null;
            Selected = null;
            OnPropertyChanged(nameof(PendingLabel));
            OnPropertyChanged(nameof(OutLabel));
            OnPropertyChanged(nameof(DeliveredLabel));
            ApplyFilter();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static DeliveryOrderRowDto ToDto(DeliveryOrderSummary row) => new(row.Id, row.SaleId,
        row.InvoiceNumber, row.SaleTotal, row.DeliveryAddress, row.DeliveryFee, row.CodAmount, row.Status,
        row.CourierId, row.CourierName, row.DispatchedAt, row.DeliveredAt, row.SaleDate);

    public void OpenDispatch()
    {
        if (_selected is not { CanDispatch: true })
        {
            return;
        }

        var editor = new DeliveryDispatchViewModel(_apiClient, _loc, _selected, _local);
        editor.Saved += () => { _ = LoadAsync(); };
        DispatchRequested?.Invoke(editor);
    }

    public async Task DeliverAsync()
    {
        if (_selected is not { CanDeliver: true } row)
        {
            return;
        }

        IsBusy = true;
        try
        {
            // The terminal's own tables answer first; a copy with no database keeps asking its server, which is
            // how that copy has always worked.
            var local = _local is null ? null : await _local.DeliverAsync(row.Id, CancellationToken.None);
            if (local is not null && !local.IsSuccess)
            {
                StatusMessage = DescribeError(local.Error, "delivery.deliverFailed");
                return;
            }

            if (local is null)
            {
                var delivered = await _apiClient.MarkDeliveryOrderDeliveredAsync(row.Id, CancellationToken.None);
                if (!delivered.IsSuccess)
                {
                    StatusMessage = DescribeError(delivered.Error, "delivery.deliverFailed");
                    return;
                }
            }

            StatusMessage = null;
            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyFilter()
    {
        var term = SearchText.Trim();
        Orders.Clear();

        foreach (var row in AllRows)
        {
            if (_statusFilter != "ALL" && row.Row.Status != _statusFilter)
            {
                continue;
            }

            if (term.Length > 0
                && !row.InvoiceNumber.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !row.Address.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !row.CourierLabel.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Orders.Add(row);
        }

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyMessage));
    }

    private string DescribeError(ApiErrorBody? error, string fallbackKey)
    {
        if (error is null)
        {
            return _loc[fallbackKey];
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? _loc[fallbackKey] : error.Message!;
    }
}

public sealed class DeliveryDispatchViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private readonly DeliveryOrderRow _row;
    private CourierDto? _selectedCourier;
    private string? _statusMessage;
    private bool _isBusy;

    private readonly DeliveryOrdersGateway? _local;

    public DeliveryDispatchViewModel(IApiClient apiClient, Loc loc, DeliveryOrderRow row,
        DeliveryOrdersGateway? local = null)
    {
        _apiClient = apiClient;
        _local = local;
        _loc = loc;
        _row = row;

        Couriers = new ObservableCollection<CourierDto>();
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsBusy);
        CancelCommand = new RelayCommand(() => Cancelled?.Invoke());
    }

    public event Action? Saved;

    public event Action? Cancelled;

    public ObservableCollection<CourierDto> Couriers { get; }

    public AsyncRelayCommand SaveCommand { get; }

    public RelayCommand CancelCommand { get; }

    public string Title => _loc["delivery.dispatchTitle"];

    public string InvoiceNumber => _row.InvoiceNumber;

    public string Address => _row.Address;

    public string CodLabel => _row.CodLabel;

    public CourierDto? SelectedCourier
    {
        get => _selectedCourier;
        set => SetProperty(ref _selectedCourier, value);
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
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public async Task LoadCouriersAsync()
    {
        // The terminal's own couriers first: a terminal whose database answers has them, and a copy with no
        // database keeps asking its server the way it always has.
        var local = _local is null ? null : await _local.GetCouriersAsync(CancellationToken.None);
        IReadOnlyList<CourierDto>? couriers = local;
        ApiErrorBody? error = null;
        if (couriers is null)
        {
            var result = await _apiClient.GetCouriersAsync(CancellationToken.None);
            couriers = result.Value;
            error = result.Error;
        }

        Couriers.Clear();

        if (couriers is null)
        {
            StatusMessage = DescribeError(error, "delivery.courierFailed");
            return;
        }

        foreach (var courier in couriers.Where(x => x.IsActive))
        {
            Couriers.Add(courier);
        }

        SelectedCourier = Couriers.FirstOrDefault(x => x.Id == _row.Row.CourierId) ?? Couriers.FirstOrDefault();
    }

    public async Task<bool> SaveAsync()
    {
        if (SelectedCourier is null)
        {
            StatusMessage = _loc["delivery.noCourier"];
            return false;
        }

        IsBusy = true;
        try
        {
            var local = _local is null
                ? null
                : await _local.DispatchAsync(_row.Id, SelectedCourier.Id, CancellationToken.None);
            if (local is not null && !local.IsSuccess)
            {
                StatusMessage = DescribeError(local.Error, "delivery.dispatchFailed");
                return false;
            }

            if (local is null)
            {
                var sent = await _apiClient.DispatchDeliveryOrderAsync(_row.Id, SelectedCourier.Id,
                    CancellationToken.None);
                if (!sent.IsSuccess || sent.Value is null)
                {
                    StatusMessage = DescribeError(sent.Error, "delivery.dispatchFailed");
                    return false;
                }
            }

            StatusMessage = null;
            Saved?.Invoke();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string DescribeError(ApiErrorBody? error, string fallbackKey)
    {
        if (error is null)
        {
            return _loc[fallbackKey];
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? _loc[fallbackKey] : error.Message!;
    }
}
