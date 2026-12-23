using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Customers;

public sealed class CustomersViewModel : ObservableObject, IDisposable
{
    private readonly IApiClient _apiClient;
    private readonly Pharmacy.Desktop.Core.Data.CatalogueGateway? _catalogue;
    // The customer's write, in process: a save that cannot be written here is refused.
    private readonly Pharmacy.Desktop.Core.Data.CustomerGateway? _gateway;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private string? _statusMessage;
    private bool _isBusy;
    private CustomerRow? _selected;
    private readonly PropertyChangedEventHandler _languageHandler;

    public CustomersViewModel(IApiClient apiClient, Loc loc, Pharmacy.Desktop.Core.Data.CatalogueGateway? catalogue = null,
        Pharmacy.Desktop.Core.Data.CustomerGateway? gateway = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _catalogue = catalogue;
        _gateway = gateway;

        Customers = new ObservableCollection<CustomerRow>();
        // The labels come out of Loc, so a language switch has to re-raise them; the rows carry their own.
        _languageHandler = (_, _) => NotifyLanguage();
        _loc.PropertyChanged += _languageHandler;

        SearchCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        NewCommand = new RelayCommand(NewCustomer);
        EditCommand = new RelayCommand(EditSelected, () => _selected is not null);
    }

    public event Action<CustomerEditViewModel>? EditRequested;

    public ObservableCollection<CustomerRow> Customers { get; }

    public AsyncRelayCommand SearchCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand NewCommand { get; }

    public RelayCommand EditCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                OnPropertyChanged(nameof(EmptyMessage));
            }
        }
    }

    public CustomerRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                EditCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public bool HasSelection => _selected is not null;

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
            }
        }
    }

    public int Count => Customers.Count;

    public int ActiveCount => Customers.Count(row => row.IsActive);

    public decimal CreditTotal => Customers.Sum(row => row.CreditLimit);

    public string CountLabel => Count.ToString(CultureInfo.InvariantCulture);

    public string ActiveLabel => ActiveCount.ToString(CultureInfo.InvariantCulture);

    public string CreditTotalLabel => _loc.FormatMoney(CreditTotal);

    private bool _loaded;

    /// <summary>Only a load that came back is allowed to say there is no match; a failed load has its own message.</summary>
    public bool IsEmpty => _loaded && Customers.Count == 0;

    /// <summary>
    /// "Match this search" is wrong over an empty search box: on a fresh install nothing has been searched
    /// for, there is simply nobody on file yet.
    /// </summary>
    public string EmptyMessage => string.IsNullOrWhiteSpace(SearchText) ? _loc["customer.none"] : _loc["customer.empty"];

    private int _loadVersion;

    public async Task LoadAsync()
    {
        // Two loads can overlap: F5, the search box and the Loaded handler all call this directly. Only the
        // newest one may touch the grid, otherwise an older response that lands last replaces newer rows.
        var version = ++_loadVersion;
        IsBusy = true;
        try
        {
            var query = SearchText;

            // The terminal's own database first: the customers screen is how a pharmacist looks somebody up at
            // the counter, and it must open on an install with no server.
            IReadOnlyList<CustomerDto>? local = null;
            if (_catalogue is { } catalogue && await catalogue.SearchCustomersAsync(query, 200, CancellationToken.None) is { } rows)
            {
                local = rows.Select(row => new CustomerDto(row.Id, row.CustomerCode, row.FullName, row.Phone,
                    row.Address, row.CreditLimit, row.IsActive, row.RowVersion, row.IsBlacklisted)).ToList();
            }

            var result = local is not null
                ? ApiResult<IReadOnlyList<CustomerDto>>.Ok(local, 200)
                : await _apiClient.GetCustomersAsync(query, CancellationToken.None);

            if (version != _loadVersion)
            {
                return;
            }

            if (!result.IsSuccess || result.Value is null)
            {
                // status-tone: refusals only - every message this screen writes is a refusal or a warning, which is the
                // tone these have always been drawn in; a save or a note must name its tone instead of relying on this.
                StatusMessage = DescribeError(result.Error);
                Selected = null;
                _loaded = false;
                NotifyTotals();
                return;
            }

            Customers.Clear();
            foreach (var customer in result.Value)
            {
                Customers.Add(new CustomerRow(customer, _loc));
            }

            _loaded = true;
            StatusMessage = null;
            Selected = null;
            NotifyTotals();
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsBusy = false;
            }
        }
    }

    public void NewCustomer()
    {
        var editor = new CustomerEditViewModel(_apiClient, _loc, null, _catalogue, _gateway);
        editor.Saved += saved => { _ = LoadAsync(); };
        EditRequested?.Invoke(editor);
    }

    public void EditSelected()
    {
        if (_selected is null)
        {
            return;
        }

        var editor = new CustomerEditViewModel(_apiClient, _loc, _selected.Customer, _catalogue, _gateway);
        editor.Saved += saved => { _ = LoadAsync(); };
        EditRequested?.Invoke(editor);
    }

    /// <summary>
    /// Loc outlives every screen, so a screen that listens to it has to let go when it closes or the closed
    /// view models pile up in its handler list and keep re-raising labels on a grid nobody can see.
    /// </summary>
    public void Dispose() => _loc.PropertyChanged -= _languageHandler;

    private void NotifyLanguage()
    {
        OnPropertyChanged(nameof(EmptyMessage));
        OnPropertyChanged(nameof(ActiveLabel));
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(CreditTotalLabel));
        foreach (var row in Customers)
        {
            row.Refresh();
        }
    }

    private void NotifyTotals()
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(CreditTotal));
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(ActiveLabel));
        OnPropertyChanged(nameof(CreditTotalLabel));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyMessage));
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
