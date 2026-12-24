using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Operations;

/// <summary>
/// The branch's audit trail on screen: what was done, by whom, to which record, whether it was allowed and from
/// which terminal - filtered by date, action, record and outcome, with the row's own values shown underneath.
///
/// Read-only by design. The table is append-only, nothing on this screen writes one, and a refusal from the
/// gateway (an account without audit.view) is shown as the refusal rather than as an empty day.
/// </summary>
public sealed class AuditLogViewModel : ObservableObject
{
    private readonly AuditLogGateway? _gateway;
    private readonly Loc _loc;
    private string _fromText = CairoTime.Today.AddDays(-7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _toText = CairoTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _actionFilter = string.Empty;
    private string _entityFilter = string.Empty;
    private string _resultFilter = string.Empty;
    private AuditLogRowDto? _selected;
    private string? _statusMessage;
    private bool _statusIsError;
    private StatusTone _statusTone = StatusTone.Refusal;
    private bool _isBusy;

    public AuditLogViewModel(Loc loc, AuditLogGateway? gateway = null)
    {
        _loc = loc;
        _gateway = gateway;
        Rows = new ObservableCollection<AuditLogRowDto>();
        Results = new ObservableCollection<string> { string.Empty, "SUCCESS", "DENIED", "FAILED" };
        LoadCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        _loc.PropertyChanged += (_, _) => RaiseLabels();
    }

    public ObservableCollection<AuditLogRowDto> Rows { get; }

    public ObservableCollection<string> Results { get; }

    public AsyncRelayCommand LoadCommand { get; }

    public string Title => _loc["audit.title"];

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

    public string ActionFilter
    {
        get => _actionFilter;
        set => SetProperty(ref _actionFilter, value);
    }

    public string EntityFilter
    {
        get => _entityFilter;
        set => SetProperty(ref _entityFilter, value);
    }

    public string ResultFilter
    {
        get => _resultFilter;
        set => SetProperty(ref _resultFilter, value);
    }

    public AuditLogRowDto? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasDetail));
                OnPropertyChanged(nameof(Detail));
                OnPropertyChanged(nameof(DetailTitle));
            }
        }
    }

    public bool HasDetail => _selected is not null;

    public string DetailTitle => _selected is null
        ? _loc["audit.noDetail"]
        : _selected.Action + "  ·  " + _selected.EntityLabel + "  ·  " + _selected.AtLabel;

    /// <summary>
    /// The row's own values, one per line, as the write recorded them. The JSON is shown as it stands when it
    /// does not parse: a value the program cannot read is still the evidence somebody needs.
    /// </summary>
    public string Detail => _selected?.NewValuesJson is not { Length: > 0 } json
        ? (_selected is null ? string.Empty : _loc["audit.noValues"])
        : Flatten(json);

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

    /// <summary>
    /// What the line is telling the pharmacist. A refusal and a failed read are refusals; an empty trail for the
    /// period is a note, not a failure, and must not be painted in the colour of one.
    /// </summary>
    public StatusTone StatusTone
    {
        get => _statusTone;
        private set => SetProperty(ref _statusTone, value);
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

    public string CountLabel => _loc.Counted(Rows.Count, "audit.count", "audit.countOne");

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var from = ParseDate(FromText);
            var to = ParseDate(ToText);
            if (from is null || to is null)
            {
                SetError(_loc["audit.dateInvalid"]);
                return;
            }

            if (to < from)
            {
                SetError(_loc["audit.rangeInvalid"]);
                return;
            }

            if (_gateway is null)
            {
                Rows.Clear();
                Selected = null;
                SetError(_loc["audit.noDatabase"]);
                return;
            }

            var result = await _gateway.SearchAsync(ActionFilter, EntityFilter, ResultFilter, from, to, 200,
                CancellationToken.None);

            Rows.Clear();
            Selected = null;

            if (!result.IsSuccess || result.Value is null)
            {
                // A refusal is the permission's own answer, not an empty trail: say which one it was.
                SetError(result.Error?.Message ?? _loc["audit.readFailed"]);
                RaiseLabels();
                return;
            }

            foreach (var row in result.Value)
            {
                Rows.Add(row);
            }

            var unavailable = Unavailable.Sentence(_gateway.UnavailableReason, _loc.IsRightToLeft);
            StatusMessage = unavailable ?? (Rows.Count == 0 ? _loc["audit.empty"] : null);
            StatusIsError = unavailable is not null;
            StatusTone = unavailable is not null
                ? StatusToneOf.Refused
                : StatusToneOf.Info;
            Selected = Rows.FirstOrDefault();
            RaiseLabels();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SetError(string message)
    {
        StatusMessage = message;
        StatusIsError = true;
        StatusTone = StatusToneOf.Refused;
        RaiseLabels();
    }

    private void RaiseLabels()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(DetailTitle));
    }

    private static DateOnly? ParseDate(string text) =>
        DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
            out var value)
            ? value
            : null;

    private static string Flatten(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return json;
            }

            return string.Join(Environment.NewLine, document.RootElement.EnumerateObject()
                .Select(property => property.Name + ": " + property.Value.ToString()));
        }
        catch (JsonException)
        {
            return json;
        }
    }
}
