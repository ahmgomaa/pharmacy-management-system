using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Customers;

public sealed class CustomersViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private string? _statusMessage;
    private bool _isBusy;
    private CustomerRow? _selected;

    public CustomersViewModel(IApiClient apiClient, Loc loc)
    {
        _apiClient = apiClient;
        _loc = loc;

        Customers = new ObservableCollection<CustomerRow>();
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
        set => SetProperty(ref _searchText, value);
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

    public bool IsEmpty => Customers.Count == 0;

    public string EmptyMessage => _loc["customer.empty"];

    public string NewLabel => _loc["customer.new"] + " (F3)";

    public string EditLabel => _loc["customer.rail.edit"] + " (F4)";

    public string RefreshLabel => _loc["medicines.refresh"] + " (F5)";

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var result = await _apiClient.GetCustomersAsync(SearchText, CancellationToken.None);
            Customers.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error);
                Selected = null;
                NotifyTotals();
                return;
            }

            foreach (var customer in result.Value)
            {
                Customers.Add(new CustomerRow(customer, _loc));
            }

            StatusMessage = null;
            Selected = null;
            NotifyTotals();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void NewCustomer()
    {
        var editor = new CustomerEditViewModel(_apiClient, _loc);
        editor.Saved += saved => { _ = LoadAsync(); };
        EditRequested?.Invoke(editor);
    }

    public void EditSelected()
    {
        if (_selected is null)
        {
            return;
        }

        var editor = new CustomerEditViewModel(_apiClient, _loc, _selected.Customer);
        editor.Saved += saved => { _ = LoadAsync(); };
        EditRequested?.Invoke(editor);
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
