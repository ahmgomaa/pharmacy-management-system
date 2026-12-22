using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Patients;

/// <summary>
/// The patient card: who the person is, the prescriptions written for them with their dates and doctors,
/// what was dispensed with quantities, the controlled register entries against those prescriptions, and the
/// note the pharmacy keeps. Everything is read from the prescriptions and sales; only the note is written.
/// </summary>
public sealed class PatientCardViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private PatientSummaryDto? _selectedPatient;
    private PatientDetailDto? _patient;
    private PatientPrescriptionDto? _selectedPrescription;
    private string _note = string.Empty;
    private string? _statusMessage;
    private bool _statusIsError;
    private bool _isBusy;

    public PatientCardViewModel(IApiClient apiClient, Loc loc)
    {
        _apiClient = apiClient;
        _loc = loc;

        Patients = new ObservableCollection<PatientSummaryDto>();
        Prescriptions = new ObservableCollection<PatientPrescriptionDto>();
        Dispensed = new ObservableCollection<PatientDispensedDto>();
        Controlled = new ObservableCollection<PatientControlledDto>();

        SearchCommand = new AsyncRelayCommand(SearchAsync, () => !IsBusy);
        OpenCommand = new AsyncRelayCommand(OpenAsync, () => SelectedPatient is not null);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => _patient is not null && !IsBusy);
        SaveNoteCommand = new AsyncRelayCommand(SaveNoteAsync, () => _patient is not null && !IsBusy);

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
        set => SetProperty(ref _selectedPrescription, value);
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
            var result = await _apiClient.SearchPatientsAsync(SearchText, CancellationToken.None);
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
            var result = await _apiClient.GetPatientCardAsync(key, CancellationToken.None);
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

        var result = await _apiClient.SavePatientNoteAsync(_patient.Key, Note, CancellationToken.None);
        if (!result.IsSuccess)
        {
            SetError(DescribeError(result.Error));
            return;
        }

        Patient = _patient with { Note = Note };
        StatusMessage = _loc["patient.noteSaved"];
        StatusIsError = false;
    }

    /// <summary>
    /// The prescription as it is printed from the card: the patient, the doctor, the date and the items with
    /// their prescribed quantities, read fresh so the print always matches the server.
    /// </summary>
    public async Task<string?> BuildPrescriptionTextAsync()
    {
        if (_patient is null || SelectedPrescription is not { } prescription)
        {
            SetError(_loc["patient.selectPrescription"]);
            return null;
        }

        var detail = await _apiClient.GetPrescriptionAsync(prescription.Id, CancellationToken.None);
        var builder = new StringBuilder();
        builder.AppendLine(_loc["receipt.header"]);
        builder.AppendLine(_loc["patient.title"] + ": " + _patient.DisplayName);
        builder.AppendLine(_loc["prescription.issueDate"] + ": " + prescription.IssueDate.ToString("yyyy-MM-dd")
                           + "    " + _loc["prescription.validUntil"] + ": " + prescription.ValidUntil.ToString("yyyy-MM-dd"));
        builder.AppendLine(_loc["prescription.prescriber"] + ": " + prescription.PrescriberName
                           + (string.IsNullOrWhiteSpace(prescription.PrescriberLicense)
                               ? string.Empty
                               : " (" + prescription.PrescriberLicense + ")"));
        builder.AppendLine(_loc["column.rxNumber"] + ": " + prescription.PrescriptionNumber);
        builder.AppendLine(new string('-', 48));

        if (detail.IsSuccess && detail.Value is not null)
        {
            foreach (var item in detail.Value.Items)
            {
                builder.AppendLine(item.MedicineName + "   " + item.PrescribedQuantity?.ToString("0.###")
                                   + (string.IsNullOrWhiteSpace(item.Instructions) ? string.Empty : "   " + item.Instructions));
            }
        }

        builder.AppendLine(new string('-', 48));
        builder.AppendLine(_loc["patient.note"] + ": " + Note);
        return builder.ToString();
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
