using System.Collections.ObjectModel;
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
    private CustomerDto? _selected;

    public CustomersViewModel(IApiClient apiClient, Loc loc)
    {
        _apiClient = apiClient;
        _loc = loc;

        Customers = new ObservableCollection<CustomerDto>();
        SearchCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        NewCommand = new RelayCommand(NewCustomer);
        EditCommand = new RelayCommand(EditSelected, () => _selected is not null);
    }

    public event Action<CustomerEditViewModel>? EditRequested;

    public ObservableCollection<CustomerDto> Customers { get; }

    public AsyncRelayCommand SearchCommand { get; }
    public RelayCommand NewCommand { get; }
    public RelayCommand EditCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public CustomerDto? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                EditCommand.RaiseCanExecuteChanged();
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
                SearchCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string CountLabel => Customers.Count + " " + _loc["customer.count"];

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
                return;
            }

            foreach (var customer in result.Value)
            {
                Customers.Add(customer);
            }

            StatusMessage = null;
            OnPropertyChanged(nameof(CountLabel));
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void NewCustomer()
    {
        var editor = new CustomerEditViewModel(_apiClient, _loc);
        editor.Saved += savedCustomer => { _ = LoadAsync(); };
        EditRequested?.Invoke(editor);
    }

    public void EditSelected()
    {
        if (_selected is null)
        {
            return;
        }

        var editor = new CustomerEditViewModel(_apiClient, _loc, _selected);
        editor.Saved += savedCustomer => { _ = LoadAsync(); };
        EditRequested?.Invoke(editor);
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
