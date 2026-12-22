using System.Collections.ObjectModel;
using System.ComponentModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Compliance;

/// <summary>
/// The EDA DataMatrix reporting screen: the events waiting to be reported, the ones the authority refused,
/// a retry, and the quarantine that takes a batch the authority will not accept out of the shelf.
/// </summary>
public sealed class TrackAndTraceViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private string _statusFilter = string.Empty;
    private ComplianceStatusOption? _selectedStatus;
    private TraceabilityEventDto? _selected;
    private string? _statusMessage;
    private bool _statusIsError;
    private bool _isBusy;

    public TrackAndTraceViewModel(IApiClient apiClient, Loc loc)
    {
        _apiClient = apiClient;
        _loc = loc;

        Events = new ObservableCollection<TraceabilityEventDto>();
        StatusOptions = new ObservableCollection<ComplianceStatusOption>();
        BuildStatusOptions();

        SearchCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        RetryCommand = new AsyncRelayCommand(RetryAsync, () => Selected is not null);
        QuarantineCommand = new AsyncRelayCommand(QuarantineAsync, () => Selected is not null && !Selected.BatchBlocked);

        _loc.PropertyChanged += OnLanguageChanged;
    }

    public ObservableCollection<TraceabilityEventDto> Events { get; }

    public ObservableCollection<ComplianceStatusOption> StatusOptions { get; }

    public AsyncRelayCommand SearchCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand RetryCommand { get; }

    public AsyncRelayCommand QuarantineCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public ComplianceStatusOption? SelectedStatus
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

    public TraceabilityEventDto? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(SelectedTitle));
                RetryCommand.RaiseCanExecuteChanged();
                QuarantineCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string SelectedTitle => Selected is null
        ? _loc["compliance.trace.none"]
        : Selected.MedicineName + " · " + Selected.BatchNumber;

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
            }
        }
    }

    public string CountLabel => Events.Count + " " + _loc["compliance.trace.count"];

    public string PendingLabel => Events.Count(trace => trace.SubmittedStatus is "PENDING" or "SUBMITTED").ToString();

    public string AcceptedLabel => Events.Count(trace => trace.SubmittedStatus == "ACCEPTED").ToString();

    public string RejectedLabel => Events.Count(trace => trace.SubmittedStatus == "REJECTED").ToString();

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var keep = Selected?.Id;
            var result = await _apiClient.GetTraceabilityEventsAsync(SearchText, StatusFilter, CancellationToken.None);
            Events.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                SetError(DescribeError(result.Error));
                Selected = null;
                return;
            }

            foreach (var trace in result.Value)
            {
                Events.Add(trace);
            }

            Selected = (keep is { } id ? Events.FirstOrDefault(trace => trace.Id == id) : null)
                       ?? Events.FirstOrDefault();
            OnPropertyChanged(nameof(CountLabel));
            OnPropertyChanged(nameof(PendingLabel));
            OnPropertyChanged(nameof(AcceptedLabel));
            OnPropertyChanged(nameof(RejectedLabel));
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RetryAsync()
    {
        if (Selected is null)
        {
            SetError(_loc["compliance.trace.selectFirst"]);
            return;
        }

        if (!Selected.IsRetryable)
        {
            SetError(_loc["compliance.trace.notRetryable"]);
            return;
        }

        var serial = Selected.Serial;
        var result = await _apiClient.RetryTraceabilityEventAsync(Selected.Id, CancellationToken.None);
        if (!result.IsSuccess)
        {
            SetError(DescribeError(result.Error));
            return;
        }

        StatusMessage = _loc["compliance.trace.retried"] + " " + serial;
        StatusIsError = false;
        await LoadAsync();
    }

    public async Task QuarantineAsync()
    {
        if (Selected is null)
        {
            SetError(_loc["compliance.trace.selectFirst"]);
            return;
        }

        var batch = Selected.BatchNumber;
        var result = await _apiClient.QuarantineBatchAsync(Selected.BatchId, _loc["compliance.trace.quarantineReason"],
            CancellationToken.None);
        if (!result.IsSuccess)
        {
            SetError(DescribeError(result.Error));
            return;
        }

        StatusMessage = _loc["compliance.trace.quarantined"] + " " + batch;
        StatusIsError = false;
        await LoadAsync();
    }

    private void BuildStatusOptions()
    {
        var codes = new[] { string.Empty, "PENDING", "SUBMITTED", "ACCEPTED", "REJECTED" };
        StatusOptions.Clear();
        foreach (var code in codes)
        {
            StatusOptions.Add(new ComplianceStatusOption(code, LabelForStatus(code)));
        }

        _selectedStatus = StatusOptions.FirstOrDefault(option => option.Code == _statusFilter) ?? StatusOptions[0];
        OnPropertyChanged(nameof(SelectedStatus));
    }

    private string LabelForStatus(string code) => code switch
    {
        "PENDING" => _loc["compliance.status.pending"],
        "SUBMITTED" => _loc["compliance.status.submitted"],
        "ACCEPTED" => _loc["compliance.status.accepted"],
        "REJECTED" => _loc["compliance.status.rejected"],
        _ => _loc["compliance.status.all"]
    };

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Loc.IsArabic) or "Item[]")
        {
            BuildStatusOptions();
            OnPropertyChanged(nameof(SelectedTitle));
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
            return _loc["compliance.failed"];
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? _loc["compliance.failed"] : error.Message!;
    }
}
