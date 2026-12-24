using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Receivables;

public sealed record ReceivableRowDto(Guid CustomerId, string CustomerCode, string FullName, string? Phone,
    decimal Balance, decimal CreditLimit, decimal CreditAvailable, bool IsBlacklisted,
    DateTimeOffset OldestOpenDate, int DaysOutstanding, decimal Current, decimal Days31To60, decimal Days61To90,
    decimal Over90);

public sealed record ReceivablesPageDto(decimal TotalOwed, int Count, IReadOnlyList<ReceivableRowDto> Customers);

public sealed record CustomerPaymentResultDto(Guid PaymentId, string PaymentNumber, Guid CustomerId,
    string CustomerName, decimal Amount, string Method, decimal BalanceBefore, decimal BalanceAfter, Guid? ShiftId);

public sealed class ReceivableRow
{
    private readonly Loc _loc;

    public ReceivableRow(ReceivableRowDto row, Loc loc)
    {
        Row = row;
        _loc = loc;
    }

    public ReceivableRowDto Row { get; }

    public Guid CustomerId => Row.CustomerId;

    public string Code => Row.CustomerCode;

    public string Name => Row.FullName;

    public string Mobile => Row.Phone ?? string.Empty;

    public decimal Balance => Row.Balance;

    public string BalanceLabel => _loc.FormatMoney(Row.Balance);

    public string CreditLimitLabel => _loc.FormatMoney(Row.CreditLimit);

    public string AvailableLabel => _loc.FormatMoney(Row.CreditAvailable);

    public string CurrentLabel => Row.Current == 0 ? string.Empty : _loc.FormatMoney(Row.Current);

    public string Days31To60Label => Row.Days31To60 == 0 ? string.Empty : _loc.FormatMoney(Row.Days31To60);

    public string Days61To90Label => Row.Days61To90 == 0 ? string.Empty : _loc.FormatMoney(Row.Days61To90);

    public string Over90Label => Row.Over90 == 0 ? string.Empty : _loc.FormatMoney(Row.Over90);

    public string DaysLabel => Row.DaysOutstanding.ToString(CultureInfo.InvariantCulture);

    public string StateLabel => Row.IsBlacklisted ? _loc["receivables.blacklisted"] : string.Empty;
}

public sealed class ReceivablesViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly CatalogueGateway? _catalogue;
    // The receipt is written in process; a terminal with no database refuses it rather than posting it.
    private readonly Pharmacy.Desktop.Core.Data.CustomerGateway? _gateway;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private string? _statusMessage;
    private bool _isBusy;
    private ReceivableRow? _selected;
    private decimal _totalOwed;
    private int _count;

    public ReceivablesViewModel(IApiClient apiClient, Loc loc, CatalogueGateway? catalogue = null,
        Pharmacy.Desktop.Core.Data.CustomerGateway? gateway = null)
    {
        _apiClient = apiClient;
        _catalogue = catalogue;
        _gateway = gateway;
        _loc = loc;

        AllRows = new ObservableCollection<ReceivableRow>();
        Customers = new ObservableCollection<ReceivableRow>();
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        PayCommand = new RelayCommand(OpenPayment, () => _selected is not null);
    }

    public event Action<CustomerPaymentViewModel>? PaymentRequested;

    public ObservableCollection<ReceivableRow> AllRows { get; }

    public ObservableCollection<ReceivableRow> Customers { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand PayCommand { get; }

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

    public ReceivableRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                PayCommand.RaiseCanExecuteChanged();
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
            }
        }
    }

    public string CountLabel => _count.ToString(CultureInfo.InvariantCulture);

    public string TotalOwedLabel => _loc.FormatMoney(_totalOwed);

    public bool IsEmpty => Customers.Count == 0;

    public string EmptyMessage => _loc["receivables.empty"];

    public string PayLabel => _loc["receivables.pay"] + " (F9)";

    public string RefreshLabel => _loc["medicines.refresh"] + " (F5)";

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            // The terminal's own ledger first: a pharmacy chases what its own counter sold, and this screen has
            // to answer on an install with no server.
            ReceivablesPageDto? local = null;
            var catalogue = _catalogue;
            if (catalogue is { BranchId: { } branchId }
                && await catalogue.GetReceivablesAsync(branchId, CancellationToken.None) is { } owed)
            {
                var rows = owed.Select(row => new ReceivableRowDto(row.CustomerId, row.CustomerCode, row.FullName,
                    row.Phone, row.Balance, row.CreditLimit,
                    Pharmacy.Application.Abstractions.CreditPolicy.Available(row.CreditLimit, row.Balance),
                    row.IsBlacklisted,
                    row.OldestOpenDate, row.DaysOutstanding, row.Current, row.Days31To60, row.Days61To90,
                    row.Over90)).ToList();
                local = new ReceivablesPageDto(rows.Sum(row => row.Balance), rows.Count, rows);
            }

            // A refusal is the screen's answer: the list stays empty with the reason on it, and the server is
            // not asked for the same rows.
            if (local is null && catalogue is not null && catalogue.Refusal is { } refused)
            {
                AllRows.Clear();
                StatusMessage = refused;
                ApplyFilter();
                return;
            }

            var result = local is not null
                ? ApiResult<ReceivablesPageDto>.Ok(local, 200)
                : await _apiClient.GetReceivablesAsync(CancellationToken.None);
            AllRows.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                // status-tone: refusals only - every message this screen writes is a refusal or a warning, which is the
                // tone these have always been drawn in; a save or a note must name its tone instead of relying on this.
                StatusMessage = DescribeError(result.Error);
                ApplyFilter();
                return;
            }

            foreach (var row in result.Value.Customers)
            {
                AllRows.Add(new ReceivableRow(row, _loc));
            }

            _totalOwed = result.Value.TotalOwed;
            _count = result.Value.Count;
            StatusMessage = null;
            Selected = null;
            ApplyFilter();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void OpenPayment()
    {
        if (_selected is null)
        {
            return;
        }

        var editor = new CustomerPaymentViewModel(_apiClient, _loc, _selected, _gateway);
        editor.Saved += saved => { _ = LoadAsync(); };
        PaymentRequested?.Invoke(editor);
    }

    private void ApplyFilter()
    {
        var term = SearchText.Trim();
        Customers.Clear();

        foreach (var row in AllRows)
        {
            if (term.Length == 0
                || row.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                || row.Code.Contains(term, StringComparison.OrdinalIgnoreCase)
                || row.Mobile.Contains(term, StringComparison.Ordinal))
            {
                Customers.Add(row);
            }
        }

        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(TotalOwedLabel));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyMessage));
    }

    private string DescribeError(ApiErrorBody? error)
    {
        if (error is null)
        {
            return _loc["receivables.failed"];
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? _loc["receivables.failed"] : error.Message!;
    }
}

public sealed class CustomerPaymentViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Pharmacy.Desktop.Core.Data.CustomerGateway _customers;
    private readonly Loc _loc;
    private readonly ReceivableRow _row;
    private decimal _amount;
    private string _method = "CASH";

    /// <summary>
    /// One id for this dialog, minted when it opens and sent with every press. A press whose answer was lost is
    /// pressed again with the same id, and the receipt already written comes back instead of a second one.
    /// </summary>
    private readonly Guid _requestId = Guid.NewGuid();
    private string? _statusMessage;
    private bool _isBusy;

    public CustomerPaymentViewModel(IApiClient apiClient, Loc loc, ReceivableRow row,
        Pharmacy.Desktop.Core.Data.CustomerGateway? gateway = null)
    {
        _apiClient = apiClient;
        _customers = gateway ?? new Pharmacy.Desktop.Core.Data.CustomerGateway(apiClient, null,
            Pharmacy.Desktop.Core.Data.SessionContext.Current);
        _loc = loc;
        _row = row;
        _amount = row.Balance;

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsBusy);
        CancelCommand = new RelayCommand(() => Cancelled?.Invoke());
    }

    public event Action<CustomerPaymentResultDto>? Saved;

    public event Action? Cancelled;

    public AsyncRelayCommand SaveCommand { get; }

    public RelayCommand CancelCommand { get; }

    public string Title => _loc["receivables.payment"];

    public string CustomerName => _row.Name;

    public string CustomerCode => _row.Code;

    public string BalanceLabel => _row.BalanceLabel;

    public decimal Amount
    {
        get => _amount;
        set => SetProperty(ref _amount, value < 0 ? 0 : value);
    }

    public string Method
    {
        get => _method;
        set
        {
            if (SetProperty(ref _method, value))
            {
                OnPropertyChanged(nameof(IsCash));
                OnPropertyChanged(nameof(IsInstaPay));
                OnPropertyChanged(nameof(IsWallet));
            }
        }
    }

    public bool IsCash
    {
        get => _method == "CASH";
        set
        {
            if (value)
            {
                Method = "CASH";
            }
        }
    }

    public bool IsInstaPay
    {
        get => _method == "INSTAPAY";
        set
        {
            if (value)
            {
                Method = "INSTAPAY";
            }
        }
    }

    public bool IsWallet
    {
        get => _method == "WALLET";
        set
        {
            if (value)
            {
                Method = "WALLET";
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
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public async Task<bool> SaveAsync()
    {
        if (Amount <= 0)
        {
            StatusMessage = _loc["receivables.amountRequired"];
            return false;
        }

        if (Amount > _row.Balance)
        {
            StatusMessage = _loc["receivables.amountTooLarge"];
            return false;
        }

        IsBusy = true;
        try
        {
            var result = await _customers.TakePaymentAsync(_row.CustomerId, Amount, Method, CancellationToken.None,
                _requestId);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error);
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

    private string DescribeError(ApiErrorBody? error)
    {
        if (error is null)
        {
            return _loc["receivables.paymentFailed"];
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? _loc["receivables.paymentFailed"] : error.Message!;
    }
}
