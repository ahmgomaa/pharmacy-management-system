using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Patients;

/// <summary>
/// The controlled register over a date range: every entry with its medicine, quantity, patient, doctor and the
/// pharmacist who dispensed it, with the entry count and the total quantity.
/// </summary>
public sealed class ControlledReportViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private string _fromText = new DateTime(CairoTime.Today.Year, CairoTime.Today.Month, 1)
        .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _toText = CairoTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string? _statusMessage;
    private bool _statusIsError;
    private bool _isBusy;

    private readonly Pharmacy.Desktop.Core.Data.PrescriptionGateway? _register;

    public ControlledReportViewModel(IApiClient apiClient, Loc loc,
        Pharmacy.Desktop.Core.Data.PrescriptionGateway? register = null)
    {
        _apiClient = apiClient;
        _register = register;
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

    public string CountText => Entries.Count.ToString(CultureInfo.InvariantCulture);

    public string QuantityText => Entries.Sum(entry => entry.QuantityDispensed).ToString("0.###");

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

            var result = _register is { } register
                ? await register.GetRegisterAsync(null, from, to, CancellationToken.None)
                : await _apiClient.GetControlledRegisterAsync(null, from, to, CancellationToken.None);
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

            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(QuantityText));
            // status-tone: refusals only - every message this screen writes is a refusal or a warning, which is the
            // tone these have always been drawn in; a save or a note must name its tone instead of relying on this.
            StatusMessage = Entries.Count == 0 ? _loc["report.empty"] : null;
            StatusIsError = false;
        }
        finally
        {
            IsBusy = false;
        }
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
