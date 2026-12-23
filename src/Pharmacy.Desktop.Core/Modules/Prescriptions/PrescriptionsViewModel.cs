using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Prescriptions;

/// <summary>
/// The prescriptions and controlled-register screen. The left tab records prescriptions and dispenses them
/// against a receipt; the right tab is the append-only MED-014 register the dispense writes into.
/// </summary>
public sealed class PrescriptionsViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private string _statusFilter = string.Empty;
    private string _receiptNo = string.Empty;
    private string _registerQuery = string.Empty;
    private string _registerFromText = string.Empty;
    private string _registerToText = string.Empty;
    private string? _statusMessage;
    private bool _statusIsError;
    private bool _isBusy;
    private PrescriptionDto? _selected;
    private StatusOption? _selectedStatus;
    private Guid? _itemsFor;

    private readonly Pharmacy.Desktop.Core.Data.PrescriptionGateway? _prescriptions;
    private readonly Pharmacy.Desktop.Core.Data.CatalogueGateway? _catalogue;

    public PrescriptionsViewModel(IApiClient apiClient, Loc loc,
        Pharmacy.Desktop.Core.Data.PrescriptionGateway? prescriptions = null,
        Pharmacy.Desktop.Core.Data.CatalogueGateway? catalogue = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _prescriptions = prescriptions;
        _catalogue = catalogue;

        Prescriptions = new ObservableCollection<PrescriptionDto>();
        Items = new ObservableCollection<PrescriptionItemDto>();
        Register = new ObservableCollection<ControlledRegisterEntryDto>();
        StatusOptions = new ObservableCollection<StatusOption>();
        BuildStatusOptions();

        SearchCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        NewCommand = new RelayCommand(NewPrescription);
        DispenseCommand = new AsyncRelayCommand(DispenseAsync, CanDispense);
        LoadRegisterCommand = new AsyncRelayCommand(LoadRegisterAsync, () => !IsBusy);

        _loc.PropertyChanged += OnLanguageChanged;
    }

    public event Action<PrescriptionEditViewModel>? EditRequested;

    public ObservableCollection<PrescriptionDto> Prescriptions { get; }

    public ObservableCollection<PrescriptionItemDto> Items { get; }

    public ObservableCollection<ControlledRegisterEntryDto> Register { get; }

    public ObservableCollection<StatusOption> StatusOptions { get; }

    public AsyncRelayCommand SearchCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand NewCommand { get; }

    public AsyncRelayCommand DispenseCommand { get; }

    public AsyncRelayCommand LoadRegisterCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public StatusOption? SelectedStatus
    {
        get => _selectedStatus;
        set
        {
            if (SetProperty(ref _selectedStatus, value))
            {
                StatusFilter = value?.Code ?? string.Empty;
            }
        }
    }

    public string StatusFilter
    {
        get => _statusFilter;
        private set => SetProperty(ref _statusFilter, value);
    }

    public string ReceiptNo
    {
        get => _receiptNo;
        set
        {
            if (SetProperty(ref _receiptNo, value))
            {
                DispenseCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string RegisterQuery
    {
        get => _registerQuery;
        set => SetProperty(ref _registerQuery, value);
    }

    public string RegisterFromText
    {
        get => _registerFromText;
        set => SetProperty(ref _registerFromText, value);
    }

    public string RegisterToText
    {
        get => _registerToText;
        set => SetProperty(ref _registerToText, value);
    }

    public PrescriptionDto? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(SelectedTitle));
                OnPropertyChanged(nameof(RefillsLabel));
                DispenseCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string SelectedTitle => _selected is null
        ? _loc["prescription.none"]
        : _selected.PrescriptionNumber + " · " + _selected.PatientName;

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

    public bool StatusIsError
    {
        get => _statusIsError;
        private set => SetProperty(ref _statusIsError, value);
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
                LoadRegisterCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string CountLabel => Prescriptions.Count + " " + _loc["prescription.count"];

    /// <summary>One item is "1 item", not "1 items": the frame read "1 items" and nobody had to guess.</summary>
    public string ItemsLabel => Items.Count + " "
        + _loc[Items.Count == 1 ? "prescription.itemsUnitOne" : "prescription.itemsUnit"];

    public string DispensedLabel => Items.Count(item => item.DispensedQuantity > 0) + "/" + Items.Count;

    public string RemainingLabel => Items.Sum(item => item.Remaining).ToString("0.###");

    public string RefillsLabel => _selected?.Refills ?? "-";

    public string RegisterCountLabel => Register.Count + " " + _loc["prescription.register.count"];

    public string RegisterQuantityLabel => Register.Sum(entry => entry.QuantityDispensed).ToString("0.###");

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var keep = Selected?.Id;
            var result = _prescriptions is null
                ? await _apiClient.GetPrescriptionsAsync(SearchText, StatusFilter, CancellationToken.None)
                : await _prescriptions.SearchAsync(SearchText, StatusFilter, 100, CancellationToken.None);
            Prescriptions.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                SetError(DescribeError(result.Error));
                Items.Clear();
                Selected = null;
                return;
            }

            foreach (var prescription in result.Value)
            {
                Prescriptions.Add(prescription);
            }

            OnPropertyChanged(nameof(CountLabel));
            Selected = (keep is { } id ? Prescriptions.FirstOrDefault(prescription => prescription.Id == id) : null)
                       ?? Prescriptions.FirstOrDefault();
            await LoadItemsAsync(force: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RefreshAsync()
    {
        await LoadAsync();
        await LoadRegisterAsync();
    }

    public async Task LoadItemsAsync(bool force = false)
    {
        if (Selected is null)
        {
            Items.Clear();
            _itemsFor = null;
            RaiseItemLabels();
            return;
        }

        if (!force && _itemsFor == Selected.Id)
        {
            return;
        }

        // The terminal's own copy first: the pane under the list has to fill on an installed machine, where the
        // prescription and its lines are in the database and there is no server to ask.
        var result = _prescriptions is { } prescriptions
            ? await prescriptions.GetDetailAsync(Selected.Id, CancellationToken.None)
            : await _apiClient.GetPrescriptionAsync(Selected.Id, CancellationToken.None);
        Items.Clear();

        if (!result.IsSuccess || result.Value is null)
        {
            SetError(DescribeError(result.Error));
            return;
        }

        foreach (var item in result.Value.Items)
        {
            Items.Add(item);
        }

        _itemsFor = Selected.Id;
        RaiseItemLabels();
    }

    public async Task LoadRegisterAsync()
    {
        IsBusy = true;
        try
        {
            // The register is a legal record kept in the terminal's own table: the screen reads it there.
            var result = _prescriptions is { } prescriptions
                ? await prescriptions.GetRegisterAsync(RegisterQuery, ParseDate(RegisterFromText),
                    ParseDate(RegisterToText), CancellationToken.None)
                : await _apiClient.GetControlledRegisterAsync(RegisterQuery, ParseDate(RegisterFromText),
                    ParseDate(RegisterToText), CancellationToken.None);
            Register.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                SetError(DescribeError(result.Error));
                return;
            }

            foreach (var entry in result.Value)
            {
                Register.Add(entry);
            }

            OnPropertyChanged(nameof(RegisterCountLabel));
            OnPropertyChanged(nameof(RegisterQuantityLabel));
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void NewPrescription()
    {
        // The dialog writes into the terminal's tables: a prescription that can only be read is half a screen.
        var editor = new PrescriptionEditViewModel(_apiClient, _loc, _prescriptions, _catalogue);
        editor.Saved += saved =>
        {
            StatusMessage = _loc["prescription.savedNumber"] + " " + saved.PrescriptionNumber;
            StatusIsError = false;
            _ = ReloadAndSelectAsync(saved.Id);
        };
        EditRequested?.Invoke(editor);
    }

    public async Task DispenseAsync()
    {
        if (Selected is null)
        {
            SetError(_loc["prescription.selectFirst"]);
            return;
        }

        if (string.IsNullOrWhiteSpace(ReceiptNo))
        {
            SetError(_loc["prescription.receiptRequired"]);
            return;
        }

        if (!Selected.IsDispensable)
        {
            SetError(_loc["prescription.notDispensable"]);
            return;
        }

        var sales = await _apiClient.FindSalesAsync(ReceiptNo.Trim(), CancellationToken.None);
        if (!sales.IsSuccess || sales.Value is null || sales.Value.Count == 0)
        {
            SetError(_loc["prescription.receiptNotFound"]);
            return;
        }

        var result = await _apiClient.DispensePrescriptionAsync(Selected.Id, sales.Value[0].Id, CancellationToken.None);
        if (!result.IsSuccess || result.Value is null)
        {
            SetError(DescribeError(result.Error));
            return;
        }

        ReceiptNo = string.Empty;
        StatusMessage = _loc["prescription.dispensed"];
        StatusIsError = false;
        await LoadAsync();
        await LoadRegisterAsync();
    }

    private async Task ReloadAndSelectAsync(Guid prescriptionId)
    {
        await LoadAsync();
        var created = Prescriptions.FirstOrDefault(prescription => prescription.Id == prescriptionId);
        if (created is not null)
        {
            Selected = created;
            await LoadItemsAsync(force: true);
        }
    }

    private bool CanDispense() => Selected is not null && !string.IsNullOrWhiteSpace(ReceiptNo);

    private void RaiseItemLabels()
    {
        OnPropertyChanged(nameof(ItemsLabel));
        OnPropertyChanged(nameof(DispensedLabel));
        OnPropertyChanged(nameof(RemainingLabel));
        OnPropertyChanged(nameof(RefillsLabel));
    }

    private void BuildStatusOptions()
    {
        var codes = new[] { string.Empty, "PENDING", "VALIDATED", "EXPIRED", "EXHAUSTED", "REJECTED" };
        StatusOptions.Clear();
        foreach (var code in codes)
        {
            StatusOptions.Add(new StatusOption(code, LabelForStatus(code)));
        }

        _selectedStatus = StatusOptions.FirstOrDefault(option => option.Code == _statusFilter) ?? StatusOptions[0];
        OnPropertyChanged(nameof(SelectedStatus));
    }

    private string LabelForStatus(string code) => code switch
    {
        "PENDING" => _loc["prescription.status.pending"],
        "VALIDATED" => _loc["prescription.status.validated"],
        "EXPIRED" => _loc["prescription.status.expired"],
        "EXHAUSTED" => _loc["prescription.status.exhausted"],
        "REJECTED" => _loc["prescription.status.rejected"],
        _ => _loc["prescription.status.all"]
    };

    private static DateOnly? ParseDate(string text) =>
        DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Loc.IsArabic) or "Item[]")
        {
            BuildStatusOptions();
            OnPropertyChanged(nameof(SelectedTitle));
            OnPropertyChanged(nameof(CountLabel));
            OnPropertyChanged(nameof(ItemsLabel));
            OnPropertyChanged(nameof(RegisterCountLabel));
        }
    }

    private void SetError(string message)
    {
        StatusMessage = message;
        StatusIsError = true;
    }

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

public sealed record StatusOption(string Code, string Label);
