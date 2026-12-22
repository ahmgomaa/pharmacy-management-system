using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Patients;

/// <summary>
/// The controlled register over a date range: every entry with its medicine, quantity, patient, doctor and the
/// pharmacist who dispensed it, ready for the local printer.
/// </summary>
public sealed class ControlledReportViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private string _fromText = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)
        .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _toText = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string? _statusMessage;
    private bool _statusIsError;
    private bool _isBusy;

    public ControlledReportViewModel(IApiClient apiClient, Loc loc)
    {
        _apiClient = apiClient;
        _loc = loc;
        Entries = new ObservableCollection<ControlledRegisterEntryDto>();
        LoadCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        _loc.PropertyChanged += OnLanguageChanged;
    }

    public ObservableCollection<ControlledRegisterEntryDto> Entries { get; }

    public AsyncRelayCommand LoadCommand { get; }

    public string Title => _loc["report.controlled.title"];

    public string FromText
    {
        get => _fromText;
        set => SetProperty(ref _fromText, value);
    }

    public string ToText
    {
        get => _toText;
        set => SetProperty(ref _toText, value);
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

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                LoadCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string CountLabel => Entries.Count + " " + _loc["report.count"];

    public string QuantityLabel => Entries.Sum(entry => entry.QuantityDispensed).ToString("0.###");

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var from = ParseDate(FromText);
            var to = ParseDate(ToText);
            if (from is null || to is null)
            {
                SetError(_loc["prescription.dateInvalid"]);
                return;
            }

            if (to < from)
            {
                SetError(_loc["report.rangeInvalid"]);
                return;
            }

            var result = await _apiClient.GetControlledRegisterAsync(null, from, to, CancellationToken.None);
            Entries.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                SetError(DescribeError(result.Error));
                return;
            }

            foreach (var entry in result.Value)
            {
                Entries.Add(entry);
            }

            OnPropertyChanged(nameof(CountLabel));
            OnPropertyChanged(nameof(QuantityLabel));
            StatusMessage = Entries.Count == 0 ? _loc["report.empty"] : null;
            StatusIsError = false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public string BuildPrintText()
    {
        var builder = new StringBuilder();
        builder.AppendLine(_loc["receipt.header"]);
        builder.AppendLine(_loc["report.controlled.title"] + "   " + FromText + " - " + ToText);
        builder.AppendLine(new string('-', 96));
        builder.AppendLine(_loc["column.regSeq"] + "  " + _loc["column.regDate"] + "        " + _loc["column.nameEn"]
                           + "  " + _loc["column.qty"] + "  " + _loc["column.rxPatient"] + "  "
                           + _loc["column.rxPrescriber"] + "  " + _loc["column.regPharmacist"] + "  "
                           + _loc["column.regInvoice"]);

        foreach (var entry in Entries)
        {
            builder.AppendLine(entry.RegisterSeq + "  " + entry.DispensedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                               + "  " + entry.MedicineName + "  " + entry.QuantityDispensed.ToString("0.###")
                               + "  " + entry.PatientName + "  " + entry.PrescriberName + "  "
                               + entry.PharmacistName + "  " + entry.InvoiceNumber);
        }

        builder.AppendLine(new string('-', 96));
        builder.AppendLine(_loc["report.count"] + ": " + Entries.Count + "    " + _loc["report.quantity"] + ": "
                           + QuantityLabel);
        return builder.ToString();
    }

    private static DateOnly? ParseDate(string text) =>
        DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Loc.IsArabic) or "Item[]")
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(CountLabel));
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
