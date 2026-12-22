using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Admin;

/// <summary>One line of the integration queue, with the labels the grid shows.</summary>
public sealed class IntegrationMessageRow(IntegrationMessageDto message, Loc loc)
{
    public IntegrationMessageDto Message { get; } = message;

    public Guid Id => Message.Id;
    public string TargetSystem => Message.TargetSystem;
    public string EventType => Message.EventType;
    public string Status => Message.Status;
    public int RetryCount => Message.RetryCount;

    public string StatusLabel => Status switch
    {
        "PENDING" => loc["integration.status.pending"],
        "IN_FLIGHT" => loc["integration.status.inFlight"],
        "SUCCEEDED" => loc["integration.status.succeeded"],
        "REJECTED" => loc["integration.status.rejected"],
        "DEAD_LETTER" => loc["integration.status.deadLetter"],
        _ => Status
    };

    public string CreatedLabel => Message.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public string ErrorLabel => string.IsNullOrWhiteSpace(Message.LastError) ? "—" : Message.LastError!;

    /// <summary>A message already queued has nothing to retry; every other state can be sent again.</summary>
    public bool CanRetry => !string.Equals(Status, "PENDING", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The integration queue screen: every message the outbox holds, its state, and a retry for the
/// ones that failed. The endpoint caps the list at 200 rows, so the filter works on the loaded page.
/// </summary>
public sealed class IntegrationQueueViewModel : ObservableObject
{
    public const string FilterAll = "ALL";
    public const string FilterPending = "PENDING";
    public const string FilterInFlight = "IN_FLIGHT";
    public const string FilterSucceeded = "SUCCEEDED";
    public const string FilterRejected = "REJECTED";

    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private readonly List<IntegrationMessageDto> _loaded = new();
    private string _filter = FilterAll;
    private IntegrationMessageRow? _selected;
    private string? _errorMessage;
    private string? _noticeMessage;
    private bool _isBusy;

    public IntegrationQueueViewModel(IApiClient apiClient, Loc loc)
    {
        _apiClient = apiClient;
        _loc = loc;

        Messages = new ObservableCollection<IntegrationMessageRow>();
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        RetryCommand = new AsyncRelayCommand(RetrySelectedAsync, () => !IsBusy);
        FilterCommand = new RelayCommand<string>(SetFilter);
    }

    public ObservableCollection<IntegrationMessageRow> Messages { get; }

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand RetryCommand { get; }
    public RelayCommand<string> FilterCommand { get; }

    public bool ShowAll => _filter == FilterAll;
    public bool ShowPending => _filter == FilterPending;
    public bool ShowInFlight => _filter == FilterInFlight;
    public bool ShowSucceeded => _filter == FilterSucceeded;
    public bool ShowRejected => _filter == FilterRejected;

    public IntegrationMessageRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                RetryCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public string? NoticeMessage
    {
        get => _noticeMessage;
        private set
        {
            if (SetProperty(ref _noticeMessage, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => !string.IsNullOrWhiteSpace(NoticeMessage);

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommand.RaiseCanExecuteChanged();
                RetryCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public int TotalCount => _loaded.Count;

    public int PendingCount => _loaded.Count(message => message.Status == FilterPending);

    public int InFlightCount => _loaded.Count(message => message.Status == FilterInFlight);

    public int SucceededCount => _loaded.Count(message => message.Status == FilterSucceeded);

    public int RejectedCount => _loaded.Count(message =>
        message.Status is "REJECTED" or "DEAD_LETTER");

    public string CountLabel => Messages.Count + " " + _loc["integration.count"];

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var result = await _apiClient.GetIntegrationMessagesAsync(null, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                ErrorMessage = DescribeError(result.Error, "integration.failed");
                return;
            }

            _loaded.Clear();
            _loaded.AddRange(result.Value);
            ApplyFilter();
            ErrorMessage = null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void SetFilter(string? filter)
    {
        _filter = string.IsNullOrWhiteSpace(filter) ? FilterAll : filter!;
        ApplyFilter();
        OnPropertyChanged(nameof(ShowAll));
        OnPropertyChanged(nameof(ShowPending));
        OnPropertyChanged(nameof(ShowInFlight));
        OnPropertyChanged(nameof(ShowSucceeded));
        OnPropertyChanged(nameof(ShowRejected));
    }

    public async Task RetrySelectedAsync()
    {
        if (_selected is null)
        {
            ErrorMessage = _loc["integration.selectFirst"];
            return;
        }

        if (!_selected.CanRetry)
        {
            ErrorMessage = _loc["integration.alreadyPending"];
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _apiClient.RetryIntegrationMessageAsync(_selected.Id, CancellationToken.None);
            if (!result.IsSuccess)
            {
                ErrorMessage = DescribeError(result.Error, "integration.retryFailed");
                return;
            }

            ErrorMessage = null;
            NoticeMessage = _loc["integration.retried"];
            await LoadAsync();
            Selected = Messages.FirstOrDefault(row => row.Id == result.Value!.Id);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyFilter()
    {
        Messages.Clear();
        foreach (var message in _loaded.Where(Matches))
        {
            Messages.Add(new IntegrationMessageRow(message, _loc));
        }

        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(InFlightCount));
        OnPropertyChanged(nameof(SucceededCount));
        OnPropertyChanged(nameof(RejectedCount));
        OnPropertyChanged(nameof(CountLabel));
    }

    private bool Matches(IntegrationMessageDto message) => _filter switch
    {
        FilterPending => message.Status == FilterPending,
        FilterInFlight => message.Status == FilterInFlight,
        FilterSucceeded => message.Status == FilterSucceeded,
        FilterRejected => message.Status is "REJECTED" or "DEAD_LETTER",
        _ => true
    };

    private string DescribeError(ApiErrorBody? error, string fallbackKey)
    {
        if (error is null)
        {
            return _loc[fallbackKey];
        }

        return error.Code switch
        {
            "ALREADY_PENDING" => _loc["integration.alreadyPending"],
            "NOT_FOUND" => _loc["integration.notFound"],
            _ => _loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr)
                ? error.MessageAr!
                : string.IsNullOrWhiteSpace(error.Message) ? _loc[fallbackKey] : error.Message!
        };
    }
}
