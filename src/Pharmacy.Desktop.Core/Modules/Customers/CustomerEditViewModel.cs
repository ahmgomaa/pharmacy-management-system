using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Customers;

public sealed class CustomerEditViewModel : ObservableObject
{
    private static readonly string[] TabNames = ["general", "discounts", "contracts", "extra"];

    private readonly IApiClient _apiClient;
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
    private Guid? _id;
    private int? _rowVersion;
    private bool _isBusy;

    public CustomerEditViewModel(IApiClient apiClient, Loc loc, CustomerDto? customer = null)
    {
        _apiClient = apiClient;
        _loc = loc;

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsBusy);
        CancelCommand = new RelayCommand(() => Cancelled?.Invoke());

        if (customer is not null)
        {
            Load(customer);
        }
    }

    public event Action<CustomerDto>? Saved;

    public event Action? Cancelled;

    public AsyncRelayCommand SaveCommand { get; }

    public RelayCommand CancelCommand { get; }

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

            var result = await _apiClient.SaveCustomerAsync(write, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error);
                return false;
            }

            NameError = null;
            Load(result.Value);
            StatusMessage = _loc["customer.saved"];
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
