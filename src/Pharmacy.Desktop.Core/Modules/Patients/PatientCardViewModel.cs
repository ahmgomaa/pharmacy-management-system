using System.Collections.ObjectModel;
using System.ComponentModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Prescriptions;

namespace Pharmacy.Desktop.Core.Modules.Patients;

/// <summary>
/// The patient card: who the person is, the prescriptions written for them with their dates and doctors,
/// what was dispensed with quantities, the controlled register entries against those prescriptions, and the
/// note the pharmacy keeps. Everything is read from the prescriptions and sales; only the note is written.
/// </summary>
public sealed class PatientCardViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Pharmacy.Desktop.Core.Data.SaleGateway? _sales;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private PatientSummaryDto? _selectedPatient;
    private PatientDetailDto? _patient;
    private PatientPrescriptionDto? _selectedPrescription;
    private string _note = string.Empty;
    private string? _statusMessage;
    private bool _statusIsError;
    private bool _isBusy;
    private string _receiptNo = string.Empty;

    private readonly Pharmacy.Desktop.Core.Data.PatientsGateway? _patients;

    public PatientCardViewModel(IApiClient apiClient, Loc loc, Pharmacy.Desktop.Core.Data.SaleGateway? sales = null,
        Pharmacy.Desktop.Core.Data.PatientsGateway? patients = null)
    {
        _apiClient = apiClient;
        _patients = patients;
        _loc = loc;
        _sales = sales;

        Patients = new ObservableCollection<PatientSummaryDto>();
        Prescriptions = new ObservableCollection<PatientPrescriptionDto>();
        Dispensed = new ObservableCollection<PatientDispensedDto>();
        Controlled = new ObservableCollection<PatientControlledDto>();

        SearchCommand = new AsyncRelayCommand(SearchAsync, () => !IsBusy);
        OpenCommand = new AsyncRelayCommand(OpenAsync, () => SelectedPatient is not null);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => _patient is not null && !IsBusy);
        SaveNoteCommand = new AsyncRelayCommand(SaveNoteAsync, () => _patient is not null && !IsBusy);
        NewPrescriptionCommand = new RelayCommand(NewPrescription);
        DispenseRefillCommand = new AsyncRelayCommand(DispenseRefillAsync,
            () => _patient is not null && SelectedPrescription is not null && !IsBusy);

        _loc.PropertyChanged += OnLanguageChanged;
    }

    public ObservableCollection<PatientSummaryDto> Patients { get; }

    public ObservableCollection<PatientPrescriptionDto> Prescriptions { get; }

    public ObservableCollection<PatientDispensedDto> Dispensed { get; }

    public ObservableCollection<PatientControlledDto> Controlled { get; }

    public AsyncRelayCommand SearchCommand { get; }

    public AsyncRelayCommand OpenCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand SaveNoteCommand { get; }

    public RelayCommand NewPrescriptionCommand { get; }

    public AsyncRelayCommand DispenseRefillCommand { get; }

    /// <summary>The card asks the shell to show the entry dialog, the same one the prescriptions screen uses.</summary>
    public event Action<PrescriptionEditViewModel>? EditRequested;

    public string ReceiptNo
    {
        get => _receiptNo;
        set => SetProperty(ref _receiptNo, value);
    }

    public string Title => _loc["patient.title"];

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public PatientSummaryDto? SelectedPatient
    {
        get => _selectedPatient;
        set
        {
            if (SetProperty(ref _selectedPatient, value))
            {
                OpenCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public PatientDetailDto? Patient
    {
        get => _patient;
        private set
        {
            if (SetProperty(ref _patient, value))
            {
                OnPropertyChanged(nameof(PatientName));
                OnPropertyChanged(nameof(PhoneLabel));
                OnPropertyChanged(nameof(CodeLabel));
                OnPropertyChanged(nameof(AddressLabel));
                OnPropertyChanged(nameof(HasPatient));
                RefreshCommand.RaiseCanExecuteChanged();
                SaveNoteCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public PatientPrescriptionDto? SelectedPrescription
    {
        get => _selectedPrescription;
        set
        {
            if (SetProperty(ref _selectedPrescription, value))
            {
                DispenseRefillCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Note
    {
        get => _note;
        set => SetProperty(ref _note, value);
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

    public bool StatusIsError
    {
        get => _statusIsError;
        private set => SetProperty(ref _statusIsError, value);
    }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);

    public bool HasPatient => _patient is not null;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                SearchCommand.RaiseCanExecuteChanged();
                RefreshCommand.RaiseCanExecuteChanged();
                SaveNoteCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string PatientName => _patient?.DisplayName ?? _loc["patient.none"];

    public string PhoneLabel => _patient?.PhoneLabel ?? "—";

    public string CodeLabel => _patient?.CodeLabel ?? "—";

    public string AddressLabel => _patient?.AddressLabel ?? "—";

    public string PrescriptionsTabLabel => _loc["patient.tab.prescriptions"] + " (" + Prescriptions.Count + ")";

    public string DispensedTabLabel => _loc["patient.tab.dispensed"] + " (" + Dispensed.Count + ")";

    public string ControlledTabLabel => _loc["patient.tab.controlled"] + " (" + Controlled.Count + ")";

    public async Task SearchAsync()
    {
        IsBusy = true;
        try
        {
            // The terminal's own people: customers and the patients prescriptions were written for.
            var result = _patients is { } patients
                ? await patients.SearchAsync(SearchText, 100, CancellationToken.None)
                : await _apiClient.SearchPatientsAsync(SearchText, CancellationToken.None);
            Patients.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                SetError(DescribeError(result.Error));
                return;
            }

            foreach (var patient in result.Value)
            {
                Patients.Add(patient);
            }

            SelectedPatient = Patients.FirstOrDefault();
            StatusMessage = null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task OpenAsync()
    {
        if (SelectedPatient is not { } summary)
        {
            SetError(_loc["patient.selectFirst"]);
            return;
        }

        await OpenKeyAsync(summary.Key);
    }

    public async Task OpenKeyAsync(string key)
    {
        IsBusy = true;
        try
        {
            // The card's four reads are the terminal's own tables; a copy with no database asks the server.
            var result = _patients is { } patients
                ? await patients.GetCardAsync(key, CancellationToken.None)
                : await _apiClient.GetPatientCardAsync(key, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                SetError(DescribeError(result.Error));
                return;
            }

            Patient = result.Value.Patient;
            Note = result.Value.Patient.Note ?? string.Empty;

            Prescriptions.Clear();
            foreach (var prescription in result.Value.Prescriptions)
            {
                Prescriptions.Add(prescription);
            }

            Dispensed.Clear();
            foreach (var line in result.Value.Dispensed)
            {
                Dispensed.Add(line);
            }

            Controlled.Clear();
            foreach (var entry in result.Value.Controlled)
            {
                Controlled.Add(entry);
            }

            SelectedPrescription = Prescriptions.FirstOrDefault();
            StatusMessage = null;
            OnPropertyChanged(nameof(PrescriptionsTabLabel));
            OnPropertyChanged(nameof(DispensedTabLabel));
            OnPropertyChanged(nameof(ControlledTabLabel));
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Opens the entry dialog with this patient fixed. The prescription is recorded against the patient the
    /// card shows, and the card reloads once it is saved.
    /// </summary>
    public void NewPrescription()
    {
        if (_patient is null)
        {
            SetError(_loc["patient.selectFirst"]);
            return;
        }

        var editor = new PrescriptionEditViewModel(_apiClient, _loc);
        editor.FixPatient(_patient.DisplayName, _patient.CustomerId);
        editor.Saved += saved => { _ = RefreshAsync(); };
        EditRequested?.Invoke(editor);
    }

    /// <summary>
    /// A refill is a dispense against the receipt that sold it, so the register keeps its sale, its line and
    /// its batch. The server counts the refill and refuses when there are none left.
    /// </summary>
    public async Task DispenseRefillAsync()
    {
        if (_patient is null)
        {
            SetError(_loc["patient.selectFirst"]);
            return;
        }

        if (SelectedPrescription is not { } prescription)
        {
            SetError(_loc["patient.selectPrescription"]);
            return;
        }

        if (string.IsNullOrWhiteSpace(ReceiptNo))
        {
            SetError(_loc["prescription.receiptRequired"]);
            return;
        }

        // The terminal's own database first: this is the receipt a pharmacist is holding, and a terminal with
        // no server must still be able to find the sale it is about to link a prescription to.
        IReadOnlyList<SaleSummaryDto>? found = null;
        if (_sales is { } gateway && _sales.BranchId is { } branchId)
        {
            var local = await gateway.SearchSalesAsync(branchId, ReceiptNo.Trim(), null, 10, CancellationToken.None);
            if (local is null)
            {
                // On a terminal the search is this database's, and it stays that way: falling through to a
                // server that is not there would report the patient's receipt as missing when the truth is
                // that this terminal could not read its own sales.
                SetError("This terminal could not read its own sales to find receipt " + ReceiptNo.Trim() + ": " +
                    (gateway.UnavailableReason ?? "the database did not answer") + ". Nothing was dispensed.");
                return;
            }

            found = local.Select(row => new SaleSummaryDto(row.Id, row.InvoiceNumber, row.SaleDate, row.TotalAmount,
                "PAID", row.Status)).ToList();
        }

        var sales = found is not null
            ? ApiResult<IReadOnlyList<SaleSummaryDto>>.Ok(found, 200)
            : await _apiClient.FindSalesAsync(ReceiptNo.Trim(), CancellationToken.None);
        if (!sales.IsSuccess || sales.Value is null || sales.Value.Count == 0)
        {
            SetError(_loc["prescription.receiptNotFound"]);
            return;
        }

        var result = await _apiClient.DispensePrescriptionAsync(prescription.Id, sales.Value[0].Id, CancellationToken.None);
        if (!result.IsSuccess)
        {
            SetError(DescribeError(result.Error));
            return;
        }

        ReceiptNo = string.Empty;
        await OpenKeyAsync(_patient.Key);
        StatusTone = StatusToneOf.Saved;
        StatusMessage = _loc["patient.refillDispensed"];
        StatusIsError = false;
    }

    public async Task RefreshAsync()
    {
        if (_patient is not null)
        {
            await OpenKeyAsync(_patient.Key);
        }
    }

    public async Task SaveNoteAsync()
    {
        if (_patient is null)
        {
            SetError(_loc["patient.selectFirst"]);
            return;
        }

        ApiErrorBody? failure = null;
        if (_patients is { } patients)
        {
            var saved = await patients.SaveNoteAsync(_patient.Key, Note, CancellationToken.None);
            if (!saved.IsSuccess)
            {
                failure = saved.Error;
            }
        }
        else
        {
            var saved = await _apiClient.SavePatientNoteAsync(_patient.Key, Note, CancellationToken.None);
            if (!saved.IsSuccess)
            {
                failure = saved.Error;
            }
        }

        if (failure is not null)
        {
            SetError(DescribeError(failure));
            return;
        }

        Patient = _patient with { Note = Note };
        StatusTone = StatusToneOf.Saved;
        StatusMessage = _loc["patient.noteSaved"];
        StatusIsError = false;
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Loc.IsArabic) or "Item[]")
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(PatientName));
            OnPropertyChanged(nameof(PrescriptionsTabLabel));
            OnPropertyChanged(nameof(DispensedTabLabel));
            OnPropertyChanged(nameof(ControlledTabLabel));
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
            return _loc["patient.failed"];
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? _loc["patient.failed"] : error.Message!;
    }
}
