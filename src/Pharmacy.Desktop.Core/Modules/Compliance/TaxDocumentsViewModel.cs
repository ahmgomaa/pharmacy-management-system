using System.Collections.ObjectModel;
using System.ComponentModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Compliance;

/// <summary>
/// The e-invoice and e-receipt screen: the documents waiting to go to the Tax Authority with their state,
/// a retry for the ones the authority refused, and the taxpayer registration and environment they are sent under.
/// </summary>
public sealed class TaxDocumentsViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private string _statusFilter = string.Empty;
    private ComplianceStatusOption? _selectedStatus;
    private TaxDocumentDto? _selected;
    private string _taxpayerRegistration = string.Empty;
    private string _environment = "TEST";
    private bool _ready;
    private string? _statusMessage;
    private bool _statusIsError;
    private bool _isBusy;
    private int _activeTab;

    public TaxDocumentsViewModel(IApiClient apiClient, Loc loc)
    {
        _apiClient = apiClient;
        _loc = loc;

        Documents = new ObservableCollection<TaxDocumentDto>();
        StatusOptions = new ObservableCollection<ComplianceStatusOption>();
        Environments = new ObservableCollection<string> { "TEST", "PRODUCTION" };
        BuildStatusOptions();

        SearchCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        RetryCommand = new AsyncRelayCommand(RetryAsync, () => Selected is not null);
        SaveSettingsCommand = new AsyncRelayCommand(SaveSettingsAsync, () => !IsBusy);

        _loc.PropertyChanged += OnLanguageChanged;
    }

    public ObservableCollection<TaxDocumentDto> Documents { get; }

    public ObservableCollection<ComplianceStatusOption> StatusOptions { get; }

    public ObservableCollection<string> Environments { get; }

    public AsyncRelayCommand SearchCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand RetryCommand { get; }

    public AsyncRelayCommand SaveSettingsCommand { get; }

    public int ActiveTab
    {
        get => _activeTab;
        set => SetProperty(ref _activeTab, value);
    }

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

    public TaxDocumentDto? Selected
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

    public string TaxpayerRegistration
    {
        get => _taxpayerRegistration;
        set => SetProperty(ref _taxpayerRegistration, value);
    }

    public string Environment
    {
        get => _environment;
        set => SetProperty(ref _environment, value);
    }

    public bool Ready
    {
        get => _ready;
        private set => SetProperty(ref _ready, value);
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
                SearchCommand.RaiseCanExecuteChanged();
                RefreshCommand.RaiseCanExecuteChanged();
                SaveSettingsCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string CountLabel => Documents.Count + " " + _loc["compliance.documents.count"];

    public string PendingLabel => Documents.Count(document => document.Status is "PENDING" or "SUBMITTED").ToString();

    public string AcceptedLabel => Documents.Count(document => document.Status == "VALID").ToString();

    public string RejectedLabel => Documents.Count(document => document.Status is "REJECTED" or "INVALID").ToString();

    public string ReadyLabel => Ready ? _loc["compliance.settings.ready"] : _loc["compliance.settings.notReady"];

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var keep = Selected?.Id;
            var result = await _apiClient.GetTaxDocumentsAsync(SearchText, StatusFilter, CancellationToken.None);
            Documents.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                SetError(DescribeError(result.Error));
                Selected = null;
                return;
            }

            foreach (var document in result.Value)
            {
                Documents.Add(document);
            }

            Selected = (keep is { } id ? Documents.FirstOrDefault(document => document.Id == id) : null)
                       ?? Documents.FirstOrDefault();
            RaiseCounts();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoadSettingsAsync()
    {
        var result = await _apiClient.GetTaxSettingsAsync(CancellationToken.None);
        if (!result.IsSuccess || result.Value is null)
        {
            SetError(DescribeError(result.Error));
            return;
        }

        TaxpayerRegistration = result.Value.TaxpayerRegistration;
        Environment = result.Value.Environment;
        Ready = result.Value.Ready;
        OnPropertyChanged(nameof(ReadyLabel));
    }

    public async Task RefreshAsync()
    {
        await LoadAsync();
        await LoadSettingsAsync();
    }

    public async Task RetryAsync()
    {
        if (Selected is null)
        {
            SetError(_loc["compliance.documents.selectFirst"]);
            return;
        }

        if (!Selected.IsRetryable)
        {
            SetError(_loc["compliance.documents.notRetryable"]);
            return;
        }

        var reference = Selected.Reference;
        var result = await _apiClient.RetryTaxDocumentAsync(Selected.Id, CancellationToken.None);
        if (!result.IsSuccess)
        {
            SetError(DescribeError(result.Error));
            return;
        }

        StatusMessage = _loc["compliance.documents.retried"] + " " + reference;
        StatusIsError = false;
        await LoadAsync();
    }

    public async Task SaveSettingsAsync()
    {
        var result = await _apiClient.SaveTaxSettingsAsync(TaxpayerRegistration, Environment, CancellationToken.None);
        if (!result.IsSuccess || result.Value is null)
        {
            SetError(DescribeError(result.Error));
            return;
        }

        TaxpayerRegistration = result.Value.TaxpayerRegistration;
        Environment = result.Value.Environment;
        Ready = result.Value.Ready;
        OnPropertyChanged(nameof(ReadyLabel));
        StatusMessage = _loc["compliance.settings.saved"];
        StatusIsError = false;
    }

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(PendingLabel));
        OnPropertyChanged(nameof(AcceptedLabel));
        OnPropertyChanged(nameof(RejectedLabel));
    }

    private void BuildStatusOptions()
    {
        var codes = new[] { string.Empty, "PENDING", "SUBMITTED", "VALID", "INVALID", "REJECTED", "CANCELLED" };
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
        "VALID" => _loc["compliance.status.valid"],
        "INVALID" => _loc["compliance.status.invalid"],
        "REJECTED" => _loc["compliance.status.rejected"],
        "CANCELLED" => _loc["compliance.status.cancelled"],
        _ => _loc["compliance.status.all"]
    };

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Loc.IsArabic) or "Item[]")
        {
            BuildStatusOptions();
            OnPropertyChanged(nameof(CountLabel));
            OnPropertyChanged(nameof(ReadyLabel));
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

public sealed record ComplianceStatusOption(string Code, string Label);
