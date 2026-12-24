using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Customers;

public sealed class CustomerEditViewModel : ObservableObject
{
    private static readonly string[] TabNames = ["general", "discounts", "contracts", "extra"];

    private readonly IApiClient _apiClient;
    // The terminal's own tables, when this copy of the program sits on one: the statement is three reads of
    // the customer ledger, and asking a server for them is the debt the capture counts.
    private readonly Pharmacy.Desktop.Core.Data.CatalogueGateway? _catalogue;
    // The customer's own write, in process: a save that cannot be written here is refused rather than sent to
    // a server this shop cannot read.
    private readonly Pharmacy.Desktop.Core.Data.CustomerGateway _customers;
    private readonly Loc _loc;
    private string _code = string.Empty;
    private string _name = string.Empty;
    private string _phone = string.Empty;
    private string _address = string.Empty;
    private decimal _creditLimit;
    private bool _isActive = true;
    private string? _statusMessage;
    private string? _nameError;
    private string _selectedTab = "general";
    private int _tabIndex;
    private readonly ObservableCollection<StatementEntryRow> _statementLines = new();
    private string _fromText = CairoTime.Today.AddDays(-30).ToString("yyyy-MM-dd");
    private string _toText = CairoTime.Today.ToString("yyyy-MM-dd");
    private CustomerStatementDto? _statement;
    private string? _statementError;
    private bool _statementBusy;
    private Guid? _id;
    private int? _rowVersion;
    private bool _isBusy;

    public CustomerEditViewModel(IApiClient apiClient, Loc loc, CustomerDto? customer = null,
        Pharmacy.Desktop.Core.Data.CatalogueGateway? catalogue = null,
        Pharmacy.Desktop.Core.Data.CustomerGateway? gateway = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _catalogue = catalogue;
        _customers = gateway ?? new Pharmacy.Desktop.Core.Data.CustomerGateway(apiClient, null,
            Pharmacy.Desktop.Core.Data.SessionContext.Current);

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsBusy);
        CancelCommand = new RelayCommand(() => Cancelled?.Invoke());
        LoadStatementCommand = new AsyncRelayCommand(LoadStatementAsync, () => !StatementBusy);

        if (customer is not null)
        {
            Load(customer);
        }
    }

    public event Action<CustomerDto>? Saved;

    public event Action? Cancelled;

    public AsyncRelayCommand SaveCommand { get; }

    public RelayCommand CancelCommand { get; }

    public AsyncRelayCommand LoadStatementCommand { get; }

    public ObservableCollection<StatementEntryRow> StatementLines => _statementLines;

    public string FromText
    {
        get => _fromText;
        set
        {
            if (SetProperty(ref _fromText, value))
            {
                StatementError = null;
            }
        }
    }

    public string ToText
    {
        get => _toText;
        set
        {
            if (SetProperty(ref _toText, value))
            {
                StatementError = null;
            }
        }
    }

    public bool StatementBusy
    {
        get => _statementBusy;
        private set
        {
            if (SetProperty(ref _statementBusy, value))
            {
                LoadStatementCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? StatementError
    {
        get => _statementError;
        private set
        {
            if (SetProperty(ref _statementError, value))
            {
                OnPropertyChanged(nameof(HasStatementError));
            }
        }
    }

    public bool HasStatementError => !string.IsNullOrWhiteSpace(StatementError);

    public bool HasStatement => _statement is not null;

    public bool StatementIsEmpty => _statement is not null && _statementLines.Count == 0;

    public string OpeningLabel => _statement is null ? string.Empty : _loc.FormatMoney(_statement.OpeningBalance);

    public string ClosingLabel => _statement is null ? string.Empty : _loc.FormatMoney(_statement.ClosingBalance);

    public string DebitTotalLabel => _statement is null ? string.Empty : _loc.FormatMoney(_statement.TotalDebit);

    public string CreditTotalLabel => _statement is null ? string.Empty : _loc.FormatMoney(_statement.TotalCredit);

    public string StatementPeriodLabel => _statement is null
        ? string.Empty
        : _statement.From.ToString("yyyy-MM-dd") + " - " + _statement.To.ToString("yyyy-MM-dd");

    public string Title => _id is null ? _loc["customer.new"] : _loc["customer.edit"];

    public Guid? Id => _id;

    public int? RowVersion => _rowVersion;

    public string Code
    {
        get => _code;
        set => SetProperty(ref _code, value);
    }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value) && !string.IsNullOrWhiteSpace(value))
            {
                NameError = null;
            }
        }
    }

    public string Phone
    {
        get => _phone;
        set => SetProperty(ref _phone, value);
    }

    public string Address
    {
        get => _address;
        set => SetProperty(ref _address, value);
    }

    public decimal CreditLimit
    {
        get => _creditLimit;
        set => SetProperty(ref _creditLimit, value < 0 ? 0 : value);
    }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    public string SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (SetProperty(ref _selectedTab, value))
            {
                var index = Array.IndexOf(TabNames, value);
                if (index >= 0 && index != _tabIndex)
                {
                    _tabIndex = index;
                    OnPropertyChanged(nameof(TabIndex));
                }
            }
        }
    }

    public int TabIndex
    {
        get => _tabIndex;
        set
        {
            if (SetProperty(ref _tabIndex, value) && value >= 0 && value < TabNames.Length)
            {
                SelectedTab = TabNames[value];
            }

            if (value == 4)
            {
                _ = LoadStatementAsync();
            }
        }
    }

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

    public string? StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                // A new line starts as a refusal again: a success followed by a refusal must not paint the
                // refusal green.
                StatusTone = StatusToneOf.Refused;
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

    public void Load(CustomerDto customer)
    {
        _id = customer.Id;
        _rowVersion = customer.RowVersion;
        Code = customer.CustomerCode;
        Name = customer.FullName;
        Phone = customer.Phone ?? string.Empty;
        Address = customer.Address ?? string.Empty;
        CreditLimit = customer.CreditLimit;
        IsActive = customer.IsActive;
        OnPropertyChanged(nameof(Title));
    }

    public async Task LoadStatementAsync()
    {
        if (_id is not { } id)
        {
            StatementError = _loc["statement.noCustomer"];
            return;
        }

        if (!DateOnly.TryParseExact(FromText, "yyyy-MM-dd", out var from)
            || !DateOnly.TryParseExact(ToText, "yyyy-MM-dd", out var to)
            || to < from)
        {
            StatementError = _loc["statement.invalidDate"];
            return;
        }

        StatementBusy = true;
        try
        {
            // The terminal's own ledger first: a statement is rows this machine already holds. The server is
            // the fallback for a copy with no database of its own.
            var catalogue = _catalogue;
            var local = catalogue is { BranchId: { } branchId }
                ? await catalogue.GetStatementAsync(id, from, to, branchId, CancellationToken.None)
                : null;
            if (local is null && catalogue?.Refusal is { } refused)
            {
                _statement = null;
                _statementLines.Clear();
                StatementError = refused;
                NotifyStatement();
                return;
            }

            var result = local is not null
                ? ApiResult<CustomerStatementDto>.Ok(local, 200)
                : await _apiClient.GetCustomerStatementAsync(id, from, to, CancellationToken.None);
            _statementLines.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                _statement = null;
                StatementError = DescribeError(result.Error);
                NotifyStatement();
                return;
            }

            foreach (var line in result.Value.Items)
            {
                _statementLines.Add(new StatementEntryRow(line, _loc));
            }

            _statement = result.Value;
            StatementError = null;
            NotifyStatement();
        }
        finally
        {
            StatementBusy = false;
        }
    }

    private void NotifyStatement()
    {
        OnPropertyChanged(nameof(HasStatement));
        OnPropertyChanged(nameof(StatementIsEmpty));
        OnPropertyChanged(nameof(OpeningLabel));
        OnPropertyChanged(nameof(ClosingLabel));
        OnPropertyChanged(nameof(DebitTotalLabel));
        OnPropertyChanged(nameof(CreditTotalLabel));
        OnPropertyChanged(nameof(StatementPeriodLabel));
    }

    public async Task<bool> SaveAsync()
    {
        // F9 reaches SaveAsync directly, so the command's can-execute guard does not cover it: a second press
        // (or key auto-repeat) while the first save is in flight would POST the same new customer twice.
        if (IsBusy)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            NameError = _loc["customer.nameRequired"];
            StatusMessage = NameError;
            SelectedTab = "general";
            return false;
        }

        IsBusy = true;
        try
        {
            var write = new CustomerWrite(_id, string.IsNullOrWhiteSpace(Code) ? null : Code.Trim(), Name.Trim(),
                string.IsNullOrWhiteSpace(Phone) ? null : Phone.Trim(),
                string.IsNullOrWhiteSpace(Address) ? null : Address.Trim(),
                CreditLimit, IsActive, _rowVersion);

            var result = await _customers.SaveAsync(write, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error);
                return false;
            }

            NameError = null;
            Load(result.Value);
            StatusMessage = _loc["customer.saved"];
            StatusTone = StatusToneOf.Saved;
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
            return _loc["customer.failed"];
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? _loc["customer.failed"] : error.Message!;
    }
}
