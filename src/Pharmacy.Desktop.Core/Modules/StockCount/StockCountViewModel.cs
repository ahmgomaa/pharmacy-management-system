using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.StockCount;

/// <summary>
/// The stock count screen: build the count sheet from a search, type what was counted against each
/// batch, read the difference against the system quantity, then start the count on the server and
/// post it once. After the count is started the sheet is read-only: the server has the counted
/// quantities, so a change means a new count rather than an edit of this one.
/// </summary>
public sealed class StockCountViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private string _searchText = string.Empty;
    private string _scope = string.Empty;
    private string? _statusMessage;
    private MedicineDto? _selectedResult;
    private Guid? _countId;
    private Guid? _parentCountId;
    private string _parentCountNumber = string.Empty;
    private Guid? _countedByUserId;
    private readonly Guid? _currentUserId;
    private string _countNumber = string.Empty;
    private string _status = string.Empty;
    private bool _isBusy;
    private bool _isHistoryOpen;
    private string _historyFrom = string.Empty;
    private string _historyTo = string.Empty;
    private string _historyScope = string.Empty;
    private HistoryStatusOption? _historyStatus;
    private StockCountHistoryRow? _selectedHistoryRow;
    private int _historyTotal;

    private readonly Pharmacy.Desktop.Core.Data.StockCountGateway? _gateway;

    private readonly HashSet<string> _permissions;

    public StockCountViewModel(IApiClient apiClient, Loc loc, Guid? currentUserId = null,
        Pharmacy.Desktop.Core.Data.StockCountGateway? gateway = null, IReadOnlyList<string>? permissions = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _currentUserId = currentUserId;
        _gateway = gateway;
        _permissions = new HashSet<string>(permissions ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        Lines = new ObservableCollection<StockCountLine>();
        Results = new ObservableCollection<MedicineDto>();

        SearchCommand = new AsyncRelayCommand(SearchAsync, () => !IsBusy);
        AddResultCommand = new AsyncRelayCommand(AddSelectedAsync, () => !IsBusy && IsEditable && _selectedResult is not null);
        RemoveLineCommand = new RelayCommand<StockCountLine>(RemoveLine);
        ClearCommand = new RelayCommand(Clear, () => !IsBusy && (!HasCount || IsPosted));
        StartCommand = new AsyncRelayCommand(StartAsync, () => !IsBusy && IsEditable && Lines.Count > 0);
        PostCommand = new AsyncRelayCommand(PostAsync, () => !IsBusy && HasCount && !IsPosted && !IsPendingApproval);
        ApproveCommand = new AsyncRelayCommand(ApproveAsync, () => !IsBusy && CanApprove);
        RecountCommand = new RelayCommand(RecountVariances, () => !IsBusy && CanRecount);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy && HasCount);

        Lines.CollectionChanged += OnLinesChanged;
        Results.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasResults));

        HistoryStatuses = HistoryStatusOption.Build(loc);
        _historyStatus = HistoryStatuses[0];
        ToggleHistoryCommand = new RelayCommand(() => _ = ToggleHistoryAsync(), () => !IsBusy);
        SearchHistoryCommand = new AsyncRelayCommand(SearchHistoryAsync, () => !IsBusy);
        OpenHistoryCommand = new AsyncRelayCommand(OpenHistoryAsync, () => !IsBusy && SelectedHistoryRow is not null);
    }

    public ObservableCollection<StockCountLine> Lines { get; }

    public ObservableCollection<MedicineDto> Results { get; }

    public ObservableCollection<ApproverDto> Approvers { get; } = new();

    private ApproverDto? _selectedApprover;

    /// <summary>
    /// Who signs the count off. The server refuses a count posted by the person who counted it, so the screen
    /// asks for the approver instead of quietly sending the signed-in user.
    /// </summary>
    public ApproverDto? SelectedApprover
    {
        get => _selectedApprover;
        set
        {
            if (SetProperty(ref _selectedApprover, value))
            {
                OnPropertyChanged(nameof(HasApprover));
                PostCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasApprover => SelectedApprover is not null;

    public string ApproverLabel => SelectedApprover?.Label ?? _loc["stockcount.approverNone"];

    public AsyncRelayCommand SearchCommand { get; }
    public AsyncRelayCommand AddResultCommand { get; }
    public RelayCommand<StockCountLine> RemoveLineCommand { get; }
    public RelayCommand ClearCommand { get; }
    public AsyncRelayCommand StartCommand { get; }
    public AsyncRelayCommand PostCommand { get; }
    public AsyncRelayCommand ApproveCommand { get; }
    public RelayCommand RecountCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public MedicineDto? SelectedResult
    {
        get => _selectedResult;
        set
        {
            if (SetProperty(ref _selectedResult, value))
            {
                AddResultCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasResults => Results.Count > 0;

    /// <summary>The note the count carries: the shelf, the section or why it was counted.</summary>
    public string Scope
    {
        get => _scope;
        set => SetProperty(ref _scope, value);
    }

    public Guid? CountId
    {
        get => _countId;
        private set
        {
            if (SetProperty(ref _countId, value))
            {
                RaiseCountState();
            }
        }
    }

    public bool HasCount => CountId is not null;

    public bool IsLocked => HasCount;

    public bool IsEditable => !HasCount;

    public bool IsPosted => string.Equals(_status, "APPROVED", StringComparison.OrdinalIgnoreCase);

    public bool IsPendingApproval => string.Equals(_status, "PENDING_APPROVAL", StringComparison.OrdinalIgnoreCase);

    /// <summary>The sheet found at least one difference, so the server will not let the counter apply it.</summary>
    public bool HasVariance => Lines.Any(line => line.Difference != 0);

    /// <summary>
    /// Approving is the other person's job: the server refuses a count approved by the person who counted it,
    /// so the button is off for them rather than failing on the way back.
    /// </summary>
    /// <summary>
    /// A parked count can be approved by someone who is not the counter and who holds the permission to
    /// approve adjustments. The second half was enforced only by the server's permission attribute, so the
    /// in-process screen would have let a cashier approve a count - the rule the API kept and the program
    /// forgot the moment it stopped asking the API.
    /// </summary>
    public bool CanApprove => StockCountRules.MayApprove(IsPendingApproval, _countedByUserId, _currentUserId, _permissions);

    /// <summary>A parked count can be recounted from its differing lines, which replaces it.</summary>
    public bool CanRecount => IsPendingApproval && HasVariance;

    public string ParentCountLabel => string.IsNullOrWhiteSpace(_parentCountNumber)
        ? string.Empty
        : _loc["stockcount.recountOf"] + " " + _parentCountNumber;

    public bool IsRecount => !string.IsNullOrWhiteSpace(_parentCountNumber);

    public string CountNumber
    {
        get => _countNumber;
        private set
        {
            if (SetProperty(ref _countNumber, value))
            {
                OnPropertyChanged(nameof(CountNumberLabel));
            }
        }
    }

    public string CountNumberLabel => string.IsNullOrWhiteSpace(CountNumber) ? "—" : CountNumber;

    public string Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusLabel));
                OnPropertyChanged(nameof(SheetStatusTone));
                OnPropertyChanged(nameof(IsPosted));
                OnPropertyChanged(nameof(IsPendingApproval));
                OnPropertyChanged(nameof(CanApprove));
                OnPropertyChanged(nameof(CanRecount));
            }
        }
    }

    /// <summary>
    /// True once the sheet has something counted in it, before the server has a count. The header has to say
    /// what the sheet is doing, not what the last server call said.
    /// </summary>
    public bool IsSheetCounting => !HasCount && Lines.Any(line =>
        line.CountedQuantity != line.SystemQuantity || !string.IsNullOrWhiteSpace(line.Reason));

    public string StatusLabel => IsSheetCounting ? _loc["stockcount.status.counting"] : Status.ToUpperInvariant() switch
    {
        "COUNTING" or "OPEN" => _loc["stockcount.status.counting"],
        "PENDING_APPROVAL" => _loc["stockcount.status.pending"],
        "APPROVED" => _loc["stockcount.status.posted"],
        "CANCELLED" => _loc["stockcount.status.cancelled"],
        _ => _loc["stockcount.status.none"]
    };

    /// <summary>
    /// The colour of the sheet's status badge. It used to be called StatusTone, which is the name the status
    /// line's tone has on the base view model: the two are different things, and the message's tone could not
    /// be set at all while this one held the name.
    /// </summary>
    public string SheetStatusTone => IsSheetCounting ? "counting" : Status.ToUpperInvariant() switch
    {
        "COUNTING" or "OPEN" => "counting",
        "PENDING_APPROVAL" => "pending",
        "APPROVED" => "posted",
        _ => "draft"
    };

    public string DateLabel => CairoTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public string MachineLabel => Environment.MachineName;

    public bool IsEmpty => Lines.Count == 0;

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

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);

    private string? _note;

    /// <summary>
    /// A line about the sheet itself rather than the last action: what a past count opened for reading can
    /// and cannot still change. It sits in the status band where it cannot be missed, not in the error slot.
    /// </summary>
    public string? Note
    {
        get => _note;
        private set
        {
            if (SetProperty(ref _note, value))
            {
                OnPropertyChanged(nameof(HasNote));
            }
        }
    }

    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                SearchCommand.RaiseCanExecuteChanged();
                AddResultCommand.RaiseCanExecuteChanged();
                ClearCommand.RaiseCanExecuteChanged();
                StartCommand.RaiseCanExecuteChanged();
                PostCommand.RaiseCanExecuteChanged();
                ApproveCommand.RaiseCanExecuteChanged();
                RecountCommand.RaiseCanExecuteChanged();
                RefreshCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public int LineCount => Lines.Count;

    public decimal SystemTotal => Lines.Sum(line => line.SystemQuantity);

    public decimal CountedTotal => Lines.Sum(line => line.CountedQuantity);

    public decimal DifferenceTotal => Math.Round(Lines.Sum(line => line.Difference), 3, MidpointRounding.AwayFromZero);

    public int VarianceCount => Lines.Count(line => line.Difference != 0);

    public string CountLabel => _loc.Counted(LineCount, "stockcount.items", "stockcount.itemsOne");

    public string SystemTotalLabel => FormatQuantity(SystemTotal);

    public string CountedTotalLabel => FormatQuantity(CountedTotal);

    public string DifferenceTotalLabel => (DifferenceTotal > 0 ? "+" : string.Empty) + FormatQuantity(DifferenceTotal);

    public string DifferenceTotalSign => DifferenceTotal < 0 ? "short" : DifferenceTotal > 0 ? "over" : "even";

    public string VarianceLabel => VarianceCount.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// F9 on the screen and the primary button both come through here: start the count when it has
    /// not been started, post it once it has.
    /// </summary>
    public Task<bool> AdvanceAsync() =>
        CanApprove ? ApproveAsync() : HasCount ? PostAsync() : StartAsync();

    public async Task SearchAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchText))
        {
            Results.Clear();
            return;
        }

        IsBusy = true;
        try
        {
            var result = await (_gateway is null
                ? _apiClient.GetPageAsync(SearchText.Trim(), 1, 20, CancellationToken.None)
                : _gateway.SearchItemsAsync(SearchText.Trim(), 1, 20, CancellationToken.None));
            Results.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = _loc["stockcount.failed"];
                return;
            }

            foreach (var product in result.Value.Items)
            {
                Results.Add(product);
            }

            if (Results.Count == 0)
            {
                StatusMessage = _loc["sale.noResults"];
                return;
            }

            StatusMessage = null;

            // A single match is what a barcode or a full name gives, so add it without a second click.
            if (Results.Count == 1)
            {
                await AddProductAsync(Results[0]);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Puts one batch on the sheet, which is how another screen asks for a count of that batch alone.
    /// The sheet keeps its usual guards: a started count cannot take a new line.
    /// </summary>
    public bool AddCountedBatch(PendingBatchCount pending)
    {
        if (!IsEditable)
        {
            StatusMessage = _loc["stockcount.locked"];
            return false;
        }

        if (Lines.Any(line => line.BatchId == pending.Batch.Id))
        {
            StatusMessage = _loc["stockcount.alreadyOnSheet"];
            return false;
        }

        var line = new StockCountLine(pending.Product, pending.Batch);
        Lines.Add(line);
        StatusTone = StatusToneOf.Saved;
        StatusMessage = _loc["stockcount.batchAdded"];
        return true;
    }

    public async Task<bool> AddProductAsync(MedicineDto? product)
    {
        if (product is null)
        {
            return false;
        }

        if (!IsEditable)
        {
            StatusMessage = _loc["stockcount.locked"];
            return false;
        }

        IsBusy = true;
        try
        {
            var result = await (_gateway is null ? _apiClient.GetBatchesAsync(product.Id, CancellationToken.None) : _gateway.GetBatchesAsync(product.Id, CancellationToken.None));
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = _loc["stockcount.batchesFailed"];
                return false;
            }

            var batches = result.Value
                .OrderBy(batch => batch.ExpiryDate)
                .ThenBy(batch => batch.BatchNumber, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (batches.Count == 0)
            {
                StatusMessage = _loc["stockcount.noStock"];
                return false;
            }

            var added = 0;
            foreach (var batch in batches)
            {
                if (Lines.Any(line => line.BatchId == batch.Id))
                {
                    continue;
                }

                Lines.Add(new StockCountLine(product, batch));
                added++;
            }

            if (added == 0)
            {
                StatusMessage = _loc["stockcount.alreadyListed"];
                return false;
            }

            StatusMessage = null;
            Results.Clear();
            SearchText = string.Empty;
            RaiseTotals();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> AddSelectedAsync()
    {
        var product = _selectedResult;
        if (product is null)
        {
            return false;
        }

        return await AddProductAsync(product);
    }

    public void RemoveLine(StockCountLine? line)
    {
        if (line is null || !IsEditable)
        {
            return;
        }

        Lines.Remove(line);
        RaiseTotals();
    }

    /// <summary>
    /// Starts a new sheet. A count that is still counting is not thrown away from here: it exists on
    /// the server and would stay behind as an open count, so it is posted or left alone first.
    /// </summary>
    public void Clear()
    {
        if (HasCount && !IsPosted)
        {
            StatusMessage = _loc["stockcount.locked"];
            return;
        }

        Lines.Clear();
        Results.Clear();
        SearchText = string.Empty;
        Scope = string.Empty;
        CountId = null;
        CountNumber = string.Empty;
        Status = string.Empty;
        _parentCountId = null;
        _parentCountNumber = string.Empty;
        _countedByUserId = null;
        StatusMessage = null;
        RaiseTotals();
        OnPropertyChanged(nameof(IsEmpty));
    }

    public async Task<bool> StartAsync()
    {
        if (HasCount)
        {
            return false;
        }

        if (Lines.Count == 0)
        {
            StatusMessage = _loc["stockcount.emptySheet"];
            return false;
        }

        if (Lines.Any(line => line.CountedQuantity < 0))
        {
            StatusMessage = _loc["stockcount.negative"];
            return false;
        }

        IsBusy = true;
        try
        {
            var inputs = Lines
                .Select(line => new StockCountLineInput(line.BatchId, line.CountedQuantity,
                    string.IsNullOrWhiteSpace(line.Reason) ? null : line.Reason.Trim()))
                .ToList();
            var scope = string.IsNullOrWhiteSpace(Scope) ? null : Scope.Trim();

            var result = await (_gateway is null
                ? _apiClient.CreateStockCountAsync(inputs, scope, _parentCountId, CancellationToken.None)
                : _gateway.CreateAsync(inputs, scope, _parentCountId, CancellationToken.None));
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, _loc["stockcount.startFailed"]);
                return false;
            }

            Apply(result.Value);
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["stockcount.started"] + " " + CountNumber;
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Fills the approver picker with the active users of this branch.</summary>
    public async Task LoadApproversAsync()
    {
        var approvers = _gateway is null ? await _apiClient.GetApproversAsync(CancellationToken.None) : await _gateway.GetApproversAsync(CancellationToken.None);
        if (!approvers.IsSuccess || approvers.Value is null)
        {
            return;
        }

        Approvers.Clear();
        foreach (var approver in approvers.Value)
        {
            Approvers.Add(approver);
        }
    }

    public async Task<bool> PostAsync()
    {
        if (CountId is not { } countId)
        {
            StatusMessage = _loc["stockcount.notStarted"];
            return false;
        }

        if (IsPosted)
        {
            StatusMessage = _loc["stockcount.alreadyPosted"];
            return false;
        }

        // A count that found nothing to correct does not need an approver: it moves no stock.
        if (HasVariance && SelectedApprover is null)
        {
            StatusMessage = _loc["stockcount.approverRequired"];
            return false;
        }

        IsBusy = true;
        try
        {
            var result = await (_gateway is null
                ? _apiClient.PostStockCountAsync(countId, SelectedApprover?.Id, CancellationToken.None)
                : _gateway.PostAsync(countId, SelectedApprover?.Id, CancellationToken.None));
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, _loc["stockcount.postFailed"]);
                return false;
            }

            Apply(result.Value);
            StatusTone = StatusToneOf.Saved;
            StatusMessage = IsPendingApproval
                ? _loc["stockcount.waitingApproval"] + " " + ApproverLabel
                : _loc["stockcount.posted"] + " " + CountNumber;
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The approver signs the parked count off; the server applies the differences at that point.</summary>
    public async Task<bool> ApproveAsync()
    {
        if (CountId is not { } countId)
        {
            StatusMessage = _loc["stockcount.notStarted"];
            return false;
        }

        if (!IsPendingApproval)
        {
            StatusMessage = _loc["stockcount.notPending"];
            return false;
        }

        IsBusy = true;
        try
        {
            var result = await (_gateway is null
                ? _apiClient.ApproveStockCountAsync(countId, CancellationToken.None)
                : _gateway.ApproveAsync(countId, CancellationToken.None));
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, _loc["stockcount.approveFailed"]);
                return false;
            }

            Apply(result.Value);
            StatusTone = StatusToneOf.Saved;
            StatusMessage = _loc["stockcount.approved"] + " " + CountNumber;
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Counts the differing lines again: the sheet keeps only those lines, with their counted quantities as
    /// they stand, and the next Start posts a new count linked to this one. The server closes this count as
    /// superseded when the recount is approved, so the two can never both move stock.
    /// </summary>
    public void RecountVariances()
    {
        if (!CanRecount)
        {
            return;
        }

        var differing = Lines.Where(line => line.Difference != 0).ToList();
        var parentNumber = CountNumber;

        Lines.Clear();
        foreach (var line in differing)
        {
            Lines.Add(new StockCountLine(line, line.CountedQuantity));
        }

        _parentCountId = CountId;
        _parentCountNumber = parentNumber;
        CountId = null;
        CountNumber = string.Empty;
        Status = string.Empty;
        StatusTone = StatusToneOf.Saved;
        StatusMessage = _loc["stockcount.recountReady"] + " " + parentNumber;
        Note = null;
        RaiseTotals();
        RaiseCountState();
    }

    // ---- Count history: past counts found by date, status or scope, opened read-only ----

    public ObservableCollection<StockCountHistoryRow> History { get; } = new();

    public IReadOnlyList<HistoryStatusOption> HistoryStatuses { get; }

    public bool IsHistoryOpen
    {
        get => _isHistoryOpen;
        private set => SetProperty(ref _isHistoryOpen, value);
    }

    public string HistoryFrom
    {
        get => _historyFrom;
        set => SetProperty(ref _historyFrom, value);
    }

    public string HistoryTo
    {
        get => _historyTo;
        set => SetProperty(ref _historyTo, value);
    }

    public string HistoryScope
    {
        get => _historyScope;
        set => SetProperty(ref _historyScope, value);
    }

    public HistoryStatusOption? HistoryStatus
    {
        get => _historyStatus;
        set => SetProperty(ref _historyStatus, value);
    }

    public StockCountHistoryRow? SelectedHistoryRow
    {
        get => _selectedHistoryRow;
        set
        {
            if (SetProperty(ref _selectedHistoryRow, value))
            {
                OpenHistoryCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasHistory => History.Count > 0;

    public string HistorySummary => string.Format(CultureInfo.CurrentCulture, _loc["stockcount.historySummary"],
        History.Count, _historyTotal);

    public RelayCommand ToggleHistoryCommand { get; }
    public AsyncRelayCommand SearchHistoryCommand { get; }
    public AsyncRelayCommand OpenHistoryCommand { get; }

    /// <summary>
    /// Opens the history panel and reads the first page, so the list is never an empty box the user has to
    /// guess about. Closing it leaves the count sheet as it was.
    /// </summary>
    /// <summary>
    /// A command cannot await, and an async void method takes the whole application down if the read throws.
    /// The work is a task the caller drops on purpose, the way the other panel loads in this screen do.
    /// </summary>
    /// <summary>Opens the history panel and loads it; public so a capture can photograph it open.</summary>
    public async Task ToggleHistoryAsync()
    {
        if (IsHistoryOpen)
        {
            IsHistoryOpen = false;
            return;
        }

        await OpenHistoryPanelAsync();
    }

    /// <summary>Shows the history panel and reads the first page.</summary>
    public async Task OpenHistoryPanelAsync()
    {
        IsHistoryOpen = true;
        await SearchHistoryAsync();
    }

    public async Task SearchHistoryAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (!TryParseDate(HistoryFrom, out var from, out var fromError))
        {
            StatusMessage = fromError;
            return;
        }

        if (!TryParseDate(HistoryTo, out var to, out var toError))
        {
            StatusMessage = toError;
            return;
        }

        IsBusy = true;
        try
        {
            var result = await (_gateway is null
                ? _apiClient.SearchStockCountsAsync(from, to, HistoryStatus?.Value, HistoryScope, 1, 50,
                    CancellationToken.None)
                : _gateway.SearchHistoryAsync(from, to, HistoryStatus?.Value, HistoryScope, 1, 50,
                    CancellationToken.None));
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, _loc["stockcount.historyFailed"]);
                return;
            }

            History.Clear();
            foreach (var row in result.Value.Items)
            {
                History.Add(new StockCountHistoryRow(row, _loc));
            }

            _historyTotal = result.Value.TotalCount;
            SelectedHistoryRow = null;
            StatusMessage = null;
            OnPropertyChanged(nameof(HasHistory));
            OnPropertyChanged(nameof(HistorySummary));
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Loads a past count onto the sheet read-only. The sheet refuses edits because a count that already
    /// exists is not the one being counted, so nothing here can move stock.
    /// </summary>
    public async Task<bool> OpenHistoryAsync()
    {
        if (SelectedHistoryRow is not { } row || IsBusy)
        {
            return false;
        }

        IsBusy = true;
        try
        {
            var result = await (_gateway is null
                ? _apiClient.GetStockCountAsync(row.Row.Id, CancellationToken.None)
                : _gateway.GetAsync(row.Row.Id, CancellationToken.None));
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, _loc["stockcount.historyOpenFailed"]);
                return false;
            }

            Apply(result.Value);
            IsHistoryOpen = false;
            StatusMessage = null;
            // The count number is already in the header; repeating it here is what pushed the sentence
            // past the band and left it ending in an ellipsis.
            Note = _loc["stockcount.historyOpened"];
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool TryParseDate(string text, out DateOnly? value, out string? error)
    {
        value = null;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (DateOnly.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            value = parsed;
            return true;
        }

        error = _loc["stockcount.historyBadDate"] + " " + text.Trim();
        return false;
    }

    public async Task<bool> RefreshAsync()
    {
        if (CountId is not { } countId)
        {
            return false;
        }

        IsBusy = true;
        try
        {
            var result = await (_gateway is null
                ? _apiClient.GetStockCountAsync(countId, CancellationToken.None)
                : _gateway.GetAsync(countId, CancellationToken.None));
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error, _loc["stockcount.refreshFailed"]);
                return false;
            }

            Apply(result.Value);
            StatusMessage = null;
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Apply(StockCountDetailDto detail)
    {
        CountId = detail.Id;
        CountNumber = detail.CountNumber;
        Status = detail.Status;
        _parentCountId = detail.ParentCountId;
        _parentCountNumber = detail.ParentCountNumber ?? string.Empty;
        _countedByUserId = detail.CountedByUserId;
        OnPropertyChanged(nameof(ParentCountLabel));
        OnPropertyChanged(nameof(IsRecount));
        OnPropertyChanged(nameof(CanApprove));

        if (!string.IsNullOrWhiteSpace(detail.Scope))
        {
            Scope = detail.Scope!;
        }

        foreach (var serverLine in detail.Lines)
        {
            var line = Lines.FirstOrDefault(candidate => candidate.BatchId == serverLine.BatchId);
            if (line is null && !string.IsNullOrWhiteSpace(serverLine.Sku))
            {
                // A count opened from the history has no sheet yet, so its lines are built from what the
                // server sent back rather than left out.
                var product = new MedicineDto(Guid.Empty, serverLine.Sku, serverLine.NameAr, serverLine.NameEn,
                    null, null, null, null, 0m, false, string.Empty, true);
                var batch = new BatchDto(serverLine.BatchId, Guid.Empty, serverLine.BatchNumber,
                    serverLine.ExpiryDate == default ? DateOnly.MinValue : serverLine.ExpiryDate, "ACTIVE",
                    serverLine.SystemQuantity, 0m);
                line = new StockCountLine(product, batch);
                Lines.Add(line);
            }

            line?.ApplyServerValues(serverLine.SystemQuantity, serverLine.CountedQuantity, serverLine.Difference);
        }

        RaiseTotals();
    }

    private void OnLinesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (StockCountLine line in e.OldItems)
            {
                line.PropertyChanged -= OnLineChanged;
            }
        }

        if (e.NewItems is not null)
        {
            foreach (StockCountLine line in e.NewItems)
            {
                line.PropertyChanged += OnLineChanged;
            }
        }

        RaiseTotals();
    }

    private void OnLineChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StockCountLine.CountedQuantity) or nameof(StockCountLine.Difference)
            or nameof(StockCountLine.DifferenceLabel) or nameof(StockCountLine.DifferenceSign)
            or nameof(StockCountLine.SystemQuantity) or nameof(StockCountLine.Reason))
        {
            RaiseTotals();
            OnPropertyChanged(nameof(IsSheetCounting));
            OnPropertyChanged(nameof(StatusLabel));
            OnPropertyChanged(nameof(SheetStatusTone));
        }
    }

    private void RaiseCountState()
    {
        OnPropertyChanged(nameof(HasCount));
        OnPropertyChanged(nameof(IsLocked));
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(IsPosted));
        OnPropertyChanged(nameof(IsPendingApproval));
        OnPropertyChanged(nameof(CanApprove));
        OnPropertyChanged(nameof(CanRecount));
        OnPropertyChanged(nameof(ParentCountLabel));
        OnPropertyChanged(nameof(IsRecount));
        ApproveCommand.RaiseCanExecuteChanged();
        RecountCommand.RaiseCanExecuteChanged();
        AddResultCommand.RaiseCanExecuteChanged();
        StartCommand.RaiseCanExecuteChanged();
        PostCommand.RaiseCanExecuteChanged();
        RefreshCommand.RaiseCanExecuteChanged();
    }

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(IsSheetCounting));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(SheetStatusTone));
        OnPropertyChanged(nameof(LineCount));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(SystemTotal));
        OnPropertyChanged(nameof(SystemTotalLabel));
        OnPropertyChanged(nameof(CountedTotal));
        OnPropertyChanged(nameof(CountedTotalLabel));
        OnPropertyChanged(nameof(DifferenceTotal));
        OnPropertyChanged(nameof(DifferenceTotalLabel));
        OnPropertyChanged(nameof(DifferenceTotalSign));
        OnPropertyChanged(nameof(VarianceCount));
        OnPropertyChanged(nameof(VarianceLabel));
        ClearCommand.RaiseCanExecuteChanged();
        StartCommand.RaiseCanExecuteChanged();
        PostCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(HasVariance));
    }

    private static string FormatQuantity(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private string DescribeError(ApiErrorBody? error, string fallback)
    {
        if (error is null)
        {
            return fallback;
        }

        if (_loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? fallback : error.Message!;
    }
}

/// <summary>
/// The two conditions on approving a count, in one place so they can be read and tested without a screen:
/// the approver is not the counter - the schema enforces that - and the approver holds the permission to
/// approve adjustments, which the server enforced with an attribute and the in-process screen has to keep.
/// </summary>
public static class StockCountRules
{
    public const string ApprovePermission = "inventory.approve_adjustment";

    public static bool MayApprove(bool isPendingApproval, Guid? countedByUserId, Guid? currentUserId,
        IReadOnlySet<string> permissions) =>
        isPendingApproval
        && (currentUserId is null || currentUserId != countedByUserId)
        && (permissions.Count == 0 || permissions.Contains(ApprovePermission));
}
