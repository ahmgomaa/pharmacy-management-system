using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Prescriptions;

/// <summary>
/// The dialog that records a prescription: who it is for, who wrote it, and the items with their
/// prescribed quantities. Nothing is written until Save, and the server issues the prescription number.
/// </summary>
public sealed class PrescriptionEditViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private string _customerQuery = string.Empty;
    private CustomerDto? _selectedCustomer;
    private string _patientName = string.Empty;
    private string _prescriberName = string.Empty;
    private string _prescriberLicense = string.Empty;
    private string _issueDateText = CairoTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _validUntilText = CairoTime.Today.AddDays(30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private int _refillsAllowed;
    private string _medicineQuery = string.Empty;
    private string? _statusMessage;
    private string _number = string.Empty;
    private PrescriptionLineEdit? _selectedLine;
    private bool _isPatientFixed;
    private Guid? _fixedCustomerId;

    private readonly Pharmacy.Desktop.Core.Data.PrescriptionGateway? _prescriptions;
    private readonly Pharmacy.Desktop.Core.Data.CatalogueGateway? _catalogue;

    public PrescriptionEditViewModel(IApiClient apiClient, Loc loc,
        Pharmacy.Desktop.Core.Data.PrescriptionGateway? prescriptions = null,
        Pharmacy.Desktop.Core.Data.CatalogueGateway? catalogue = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _prescriptions = prescriptions;
        _catalogue = catalogue;

        Customers = new ObservableCollection<CustomerDto>();
        Items = new ObservableCollection<PrescriptionLineEdit>();

        SearchCustomersCommand = new AsyncRelayCommand(SearchCustomersAsync);
        AddMedicineCommand = new AsyncRelayCommand(AddMedicineAsync);
        RemoveLineCommand = new RelayCommand(RemoveSelectedLine, () => _selectedLine is not null);
        SaveCommand = new AsyncRelayCommand(() => SaveAsync());
        CancelCommand = new RelayCommand(Cancel);
    }

    public event Action<PrescriptionDto>? Saved;

    public event Action? Cancelled;

    /// <summary>True when the card opened the dialog: the patient is the one the card shows.</summary>
    public bool IsPatientFixed => _isPatientFixed;

    public bool IsPatientEditable => !_isPatientFixed;

    /// <summary>The patient card hands the dialog its patient, so nobody can type over it.</summary>
    public void FixPatient(string patientName, Guid? customerId)
    {
        PatientName = patientName;
        _fixedCustomerId = customerId;
        _isPatientFixed = true;
        OnPropertyChanged(nameof(IsPatientFixed));
        OnPropertyChanged(nameof(IsPatientEditable));
    }

    public ObservableCollection<CustomerDto> Customers { get; }

    public ObservableCollection<PrescriptionLineEdit> Items { get; }

    public AsyncRelayCommand SearchCustomersCommand { get; }

    public AsyncRelayCommand AddMedicineCommand { get; }

    public RelayCommand RemoveLineCommand { get; }

    public AsyncRelayCommand SaveCommand { get; }

    public RelayCommand CancelCommand { get; }

    public string Title => _loc["prescription.new"];

    public string CustomerQuery
    {
        get => _customerQuery;
        set => SetProperty(ref _customerQuery, value);
    }

    public CustomerDto? SelectedCustomer
    {
        get => _selectedCustomer;
        set
        {
            if (SetProperty(ref _selectedCustomer, value) && value is not null && string.IsNullOrWhiteSpace(PatientName))
            {
                PatientName = value.FullName;
            }
        }
    }

    public string PatientName
    {
        get => _patientName;
        set => SetProperty(ref _patientName, value);
    }

    public string PrescriberName
    {
        get => _prescriberName;
        set => SetProperty(ref _prescriberName, value);
    }

    public string PrescriberLicense
    {
        get => _prescriberLicense;
        set => SetProperty(ref _prescriberLicense, value);
    }

    public string IssueDateText
    {
        get => _issueDateText;
        set => SetProperty(ref _issueDateText, value);
    }

    public string ValidUntilText
    {
        get => _validUntilText;
        set => SetProperty(ref _validUntilText, value);
    }

    public int RefillsAllowed
    {
        get => _refillsAllowed;
        set => SetProperty(ref _refillsAllowed, value < 0 ? 0 : value);
    }

    public string MedicineQuery
    {
        get => _medicineQuery;
        set => SetProperty(ref _medicineQuery, value);
    }

    public PrescriptionLineEdit? SelectedLine
    {
        get => _selectedLine;
        set
        {
            if (SetProperty(ref _selectedLine, value))
            {
                RemoveLineCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Number
    {
        get => _number;
        private set => SetProperty(ref _number, value);
    }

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

    /// <summary>One item is "1 item", not "1 items": the frame read "1 items" and nobody had to guess.</summary>
    public string ItemsLabel => _loc.Counted(Items.Count, "prescription.itemsUnit", "prescription.itemsUnitOne");

    public async Task SearchCustomersAsync()
    {
        // The terminal's own customers first: this dialog has to work with no server.
        ApiResult<IReadOnlyList<CustomerDto>> result;
        if (_catalogue is { } catalogue
            && await catalogue.SearchCustomersAsync(CustomerQuery, 50, CancellationToken.None) is { } found)
        {
            result = ApiResult<IReadOnlyList<CustomerDto>>.Ok(found
                .Select(row => new CustomerDto(row.Id, row.CustomerCode, row.FullName, row.Phone, row.Address,
                    row.CreditLimit, row.IsActive, row.RowVersion, row.IsBlacklisted))
                .ToList(), 200);
        }
        else
        {
            result = await _apiClient.GetCustomersAsync(CustomerQuery, CancellationToken.None);
        }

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
    }

    public async Task AddMedicineAsync()
    {
        var term = MedicineQuery.Trim();
        if (string.IsNullOrWhiteSpace(term))
        {
            StatusMessage = _loc["prescription.medicineRequired"];
            return;
        }

        var local = _catalogue is { } catalogue
            ? await catalogue.SearchProductsAsync(term, 5, CancellationToken.None)
            : null;

        Guid? medicineId;
        string? sku, nameAr, nameEn, controlled;
        bool requiresRx;
        if (local is not null)
        {
            var first = local.FirstOrDefault();
            medicineId = first?.Id;
            sku = first?.Sku;
            nameAr = first?.NameAr;
            nameEn = first?.NameEn;
            controlled = first?.ControlSchedule;
            requiresRx = first?.RequiresRx ?? false;
        }
        else
        {
            var page = await _apiClient.GetPageAsync(term, 1, 5, CancellationToken.None);
            var medicine = page.IsSuccess ? page.Value?.Items.FirstOrDefault() : null;
            medicineId = medicine?.Id;
            sku = medicine?.Sku;
            nameAr = medicine?.NameAr;
            nameEn = medicine?.NameEn;
            controlled = medicine?.ControlledClass;
            requiresRx = medicine?.PrescriptionRequired ?? false;
        }

        if (medicineId is not { } foundId)
        {
            StatusMessage = _loc["prescription.medicineNotFound"];
            return;
        }

        var existing = Items.FirstOrDefault(line => line.MedicineId == foundId);
        if (existing is not null)
        {
            existing.Quantity += 1;
            SelectedLine = existing;
            MedicineQuery = string.Empty;
            StatusMessage = null;
            RaiseItemLabels();
            return;
        }

        Items.Add(new PrescriptionLineEdit(foundId, sku ?? string.Empty, nameAr ?? string.Empty,
            nameEn ?? string.Empty, controlled ?? "NONE", requiresRx));
        SelectedLine = Items[^1];
        MedicineQuery = string.Empty;
        StatusMessage = null;
        RaiseItemLabels();
    }

    public void RemoveSelectedLine()
    {
        if (_selectedLine is null)
        {
            return;
        }

        Items.Remove(_selectedLine);
        SelectedLine = Items.LastOrDefault();
        RaiseItemLabels();
    }

    public async Task<bool> SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(PatientName))
        {
            StatusMessage = _loc["prescription.patientRequired"];
            return false;
        }

        if (string.IsNullOrWhiteSpace(PrescriberName))
        {
            StatusMessage = _loc["prescription.prescriberRequired"];
            return false;
        }

        if (!TryParse(IssueDateText, out var issueDate))
        {
            StatusMessage = _loc["prescription.dateInvalid"];
            return false;
        }

        if (!TryParse(ValidUntilText, out var validUntil))
        {
            StatusMessage = _loc["prescription.dateInvalid"];
            return false;
        }

        if (validUntil < issueDate)
        {
            StatusMessage = _loc["prescription.validityOrder"];
            return false;
        }

        if (Items.Count == 0)
        {
            StatusMessage = _loc["prescription.itemsRequired"];
            return false;
        }

        if (Items.Any(line => line.Quantity <= 0))
        {
            StatusMessage = _loc["prescription.quantityRequired"];
            return false;
        }

        if (RefillsAllowed is < 0 or > 99)
        {
            StatusMessage = _loc["prescription.refillRange"];
            return false;
        }

        // The register row records the licence, so a controlled line needs one before it can be saved.
        if (string.IsNullOrWhiteSpace(PrescriberLicense) && Items.Any(line => line.IsControlled))
        {
            StatusMessage = _loc["prescription.licenseRequired"];
            return false;
        }

        var write = new PrescriptionWrite(
            SelectedCustomer?.Id ?? _fixedCustomerId,
            PatientName.Trim(),
            PrescriberName.Trim(),
            string.IsNullOrWhiteSpace(PrescriberLicense) ? null : PrescriberLicense.Trim(),
            issueDate,
            validUntil,
            RefillsAllowed,
            Items.Select(line => new PrescriptionItemWrite(line.MedicineId, line.Quantity, Blank(line.Instructions),
                Blank(line.Dose), Blank(line.Frequency), Blank(line.Duration))).ToList());

        // The prescription is written into the terminal's own tables when there is a database to write to.
        var result = _prescriptions is { } prescriptions
            ? AsWriteResult(await prescriptions.CreateAsync(write, CancellationToken.None))
            : await _apiClient.CreatePrescriptionAsync(write, CancellationToken.None);
        if (!result.IsSuccess || result.Value is null)
        {
            StatusMessage = DescribeError(result.Error);
            return false;
        }

        Number = result.Value.PrescriptionNumber;
        StatusMessage = _loc["prescription.saved"];
        StatusTone = StatusToneOf.Saved;
        Saved?.Invoke(result.Value);
        return true;
    }

    private static ApiResult<PrescriptionDto> AsWriteResult(ApiResult<PrescriptionDetailDto> detail) =>
        detail.IsSuccess && detail.Value is { } written
            ? ApiResult<PrescriptionDto>.Ok(written.Header, detail.StatusCode)
            : ApiResult<PrescriptionDto>.Fail(detail.Error!, detail.StatusCode);

    public void Cancel() => Cancelled?.Invoke();

    private void RaiseItemLabels() => OnPropertyChanged(nameof(ItemsLabel));

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool TryParse(string text, out DateOnly date) =>
        DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private string DescribeError(ApiErrorBody? error)
    {
        if (error is null)
        {
            return _loc["prescription.failed"];
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? _loc["prescription.failed"] : error.Message!;
    }
}

public sealed class PrescriptionLineEdit : ObservableObject
{
    private decimal _quantity = 1m;
    private string? _instructions;
    private string? _dose;
    private string? _frequency;
    private string? _duration;

    public PrescriptionLineEdit(Guid medicineId, string sku, string nameAr, string nameEn, string controlledClass,
        bool requiresPrescription)
    {
        MedicineId = medicineId;
        Sku = sku;
        NameAr = nameAr;
        NameEn = nameEn;
        ControlledClass = controlledClass;
        RequiresPrescription = requiresPrescription;
    }

    public Guid MedicineId { get; }

    public string Sku { get; }

    public string NameAr { get; }

    public string NameEn { get; }

    public string ControlledClass { get; }

    public bool RequiresPrescription { get; }

    public string MedicineName => string.IsNullOrWhiteSpace(NameEn) ? NameAr : NameEn;

    public bool IsControlled => !string.Equals(ControlledClass, "NONE", StringComparison.OrdinalIgnoreCase);

    public string ClassLabel => IsControlled ? ControlledClass : "-";

    public decimal Quantity
    {
        get => _quantity;
        set => SetProperty(ref _quantity, value);
    }

    public string? Instructions
    {
        get => _instructions;
        set => SetProperty(ref _instructions, value);
    }

    public string? Dose
    {
        get => _dose;
        set => SetProperty(ref _dose, value);
    }

    public string? Frequency
    {
        get => _frequency;
        set => SetProperty(ref _frequency, value);
    }

    public string? Duration
    {
        get => _duration;
        set => SetProperty(ref _duration, value);
    }
}
