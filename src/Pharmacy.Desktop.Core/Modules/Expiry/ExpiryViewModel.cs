using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.StockCount;

namespace Pharmacy.Desktop.Core.Modules.Expiry;

/// <summary>
/// The expiry screen: every batch that runs out in the next 30, 60 and 90 days, grouped by the horizon
/// it falls in and read against the money it cost. From a row the user can take the batch off the shelf,
/// put it back, write a supplier return for it as a draft, or count that one batch.
/// </summary>
public sealed class ExpiryViewModel : ObservableObject
{
    private const int Window = 90;

    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private readonly Action<string>? _navigate;
    private readonly HashSet<string> _permissions;
    private bool _isBusy;
    private bool _isLoaded;
    private string? _statusMessage;
    private string _reason;

    private readonly Pharmacy.Desktop.Core.Data.ExpiryGateway _expiry;

    public ExpiryViewModel(IApiClient apiClient, Loc loc, Action<string>? navigate = null,
        IReadOnlyList<string>? permissions = null, Pharmacy.Desktop.Core.Data.ExpiryGateway? expiry = null)
    {
        _apiClient = apiClient;
        _expiry = expiry ?? new Pharmacy.Desktop.Core.Data.ExpiryGateway(null,
            new Pharmacy.Desktop.Core.Data.SessionContext());
        _loc = loc;
        _navigate = navigate;
        _permissions = new HashSet<string>(permissions ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        _reason = loc["expiry.reason.default"];

        Horizons = new ObservableCollection<ExpiryHorizon>
        {
            new(this, 30, "expiry.horizon30"),
            new(this, 60, "expiry.horizon60"),
            new(this, 90, "expiry.horizon90")
        };

        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
    }

    public ObservableCollection<ExpiryHorizon> Horizons { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Why the batch is leaving the shelf. Both the quarantine and the return carry it.</summary>
    public string Reason
    {
        get => _reason;
        set => SetProperty(ref _reason, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommand.RaiseCanExecuteChanged();
                foreach (var horizon in Horizons)
                {
                    horizon.RaiseCommands();
                }
            }
        }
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

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);

    public bool IsLoaded => _isLoaded;

    public bool IsEmpty => _isLoaded && Horizons.All(horizon => !horizon.HasRows);

    public int BatchCount => Horizons.Sum(horizon => horizon.BatchCount);

    /// <summary>Everything at risk inside the 90 day window: each batch sits in one horizon, so nothing counts twice.</summary>
    public decimal TotalValue => Horizons.Sum(horizon => horizon.TotalValue);

    public string TotalValueLabel => FormatMoney(TotalValue);

    /// <summary>
    /// The cost of what is about to expire is inventory.view_cost's, and the list is not: the till plans the
    /// shelf from this screen and needs it, and the money beside each batch is the manager's figure. Without
    /// the permission the column and the two sentences that carry the total are gone, and the list stays. The
    /// answer is the read's own - it asked the roles table - so the column and the rows cannot disagree.
    /// </summary>
    public bool ShowsValueAtRisk => _expiry.ShowsCost;

    public string WindowSummary => !ShowsValueAtRisk
        ? (_loc.IsArabic
            ? $"‏{BatchCount} دفعة تنتهي خلال {Window} يومًا"
            : $"{BatchCount} batches expiring within {Window} days")
        : (_loc.IsArabic
            ? $"‏{BatchCount} دفعة تنتهي خلال {Window} يومًا، بقيمة {TotalValueLabel} معرضة للخطر"
            : $"{BatchCount} batches expiring within {Window} days, {TotalValueLabel} at risk");

    public string Title => _loc["expiry.title"];

    public string ReasonLabel => _loc["expiry.reason"];
    public string ItemHeader => _loc["expiry.item"];
    public string BatchHeader => _loc["expiry.batch"];
    public string ExpiryHeader => _loc["expiry.expiry"];
    public string DaysLeftHeader => _loc["expiry.daysLeft"];
    public string QuantityHeader => _loc["expiry.quantity"];
    public string ValueHeader => _loc["expiry.value"];
    public string StatusHeader => _loc["expiry.status"];
    public string QuarantineLabel => _loc["expiry.quarantine"];
    public string ReleaseLabel => _loc["expiry.release"];
    public string ReturnLabel => _loc["expiry.return"];
    public string CountLabel => _loc["expiry.count"];
    public string RefreshLabel => _loc["expiry.refresh"];
    public string EmptyText => _loc["expiry.empty"];

    /// <summary>
    /// Quarantine and release change stock, so they need the permission the API asks for. Hiding the
    /// buttons keeps the screen honest about what this user can do; the API refusal stays as the backstop.
    /// </summary>
    public bool CanAdjust => _permissions.Contains("inventory.adjust");

    /// <summary>Writing a supplier return is purchasing work, gated the same way the API gates it.</summary>
    public bool CanReturn => _permissions.Contains("purchases.create");

    public string Text(string key) => _loc[key];

    public string FormatMoney(decimal value) => _loc.FormatMoney(value);

    public string SummaryText(int batches, decimal value) => !ShowsValueAtRisk
        ? (_loc.IsArabic ? $"‏{batches} دفعة" : $"{batches} batches")
        : (_loc.IsArabic
            ? $"‏{batches} دفعة · {FormatMoney(value)} معرضة للخطر"
            : $"{batches} batches · {FormatMoney(value)} at risk");

    /// <summary>A refresh the user asked for: the last message belonged to the previous read.</summary>
    public async Task RefreshAsync()
    {
        StatusMessage = null;
        await LoadAsync();
    }

    /// <summary>Reads the 90 day window once and sorts each row into the horizon it belongs to.</summary>
    public async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;

        var result = await _expiry.GetAlertsAsync(Window, CancellationToken.None);
        IsBusy = false;
        _isLoaded = true;

        if (!result.IsSuccess || result.Value is null)
        {
            StatusMessage = result.Error?.Message ?? _loc["expiry.loadFailed"];
            OnPropertyChanged(nameof(IsLoaded));
            OnPropertyChanged(nameof(IsEmpty));
            return;
        }

        // An empty window that is empty because the database could not be asked says so, rather than
        // reading as a pharmacy with nothing expiring.
        if (result.Value.Count == 0 && _expiry.UnavailableReason is { } reason)
        {
            StatusMessage = _loc["expiry.loadFailed"] + " " + reason;
        }

        foreach (var horizon in Horizons)
        {
            horizon.Fill(result.Value.Where(row => HorizonOf(row) == horizon));
        }

        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(BatchCount));
        OnPropertyChanged(nameof(TotalValue));
        OnPropertyChanged(nameof(TotalValueLabel));
        OnPropertyChanged(nameof(ShowsValueAtRisk));
        OnPropertyChanged(nameof(WindowSummary));
    }

    private ExpiryHorizon HorizonOf(ExpiryAlertDto row) =>
        row.DaysLeft <= 30 ? Horizons[0] : row.DaysLeft <= 60 ? Horizons[1] : Horizons[2];

    public async Task QuarantineAsync(ExpiryHorizon horizon)
    {
        if (horizon.SelectedRow is not { } row || IsBusy)
        {
            return;
        }

        IsBusy = true;
        var result = await _expiry.QuarantineAsync(row.BatchId, Reason, CancellationToken.None);
        IsBusy = false;

        if (!result.IsSuccess)
        {
            StatusMessage = result.Error?.Message ?? _loc["expiry.actionFailed"];
            return;
        }

        StatusTone = StatusToneOf.Saved;
        StatusMessage = $"{_loc["expiry.quarantined"]} {row.ItemName} · {row.BatchNumber}";
        await LoadAsync();
    }

    public async Task ReleaseAsync(ExpiryHorizon horizon)
    {
        if (horizon.SelectedRow is not { } row || IsBusy)
        {
            return;
        }

        IsBusy = true;
        var result = await _expiry.ReleaseAsync(row.BatchId, Reason, CancellationToken.None);
        IsBusy = false;

        if (!result.IsSuccess)
        {
            StatusMessage = result.Error?.Message ?? _loc["expiry.actionFailed"];
            return;
        }

        StatusTone = StatusToneOf.Saved;
        StatusMessage = $"{_loc["expiry.released"]} {row.ItemName} · {row.BatchNumber}";
        await LoadAsync();
    }

    /// <summary>
    /// Writes a draft supplier return for the whole batch. A draft moves nothing: the stock leaves only
    /// when the draft is posted, and the message says so rather than implying it is already gone.
    /// </summary>
    public async Task DraftReturnAsync(ExpiryHorizon horizon)
    {
        if (horizon.SelectedRow is not { } row || IsBusy)
        {
            return;
        }

        IsBusy = true;
        var result = await _expiry.CreateDraftReturnAsync(row.BatchId, row.OnHand, Reason, CancellationToken.None);
        IsBusy = false;

        if (!result.IsSuccess || result.Value is null)
        {
            StatusMessage = result.Error?.Message ?? _loc["expiry.actionFailed"];
            return;
        }

        StatusTone = StatusToneOf.Saved;
        StatusMessage = $"{_loc["expiry.draftReturn"]} {result.Value} · {row.ItemName} · {row.BatchNumber} · {row.OnHand:0.###}. {_loc["expiry.draftReturnHint"]}";
    }

    /// <summary>
    /// Counts one batch: the stock count screen opens with that batch on the sheet and nothing else,
    /// which is the same count the rest of the app runs rather than a second way to change stock.
    /// </summary>
    public Task CountBatchAsync(ExpiryHorizon horizon)
    {
        if (horizon.SelectedRow is not { } row)
        {
            return Task.CompletedTask;
        }

        var product = new MedicineDto(row.ProductId, row.Sku, row.NameAr, row.NameEn, null, null, null, null, 0m, false, string.Empty, true);
        var batch = new BatchDto(row.BatchId, row.ProductId, row.BatchNumber, row.ExpiryDate, row.Status, row.OnHand,
            row.UnitCost ?? 0m);

        StockCountHandoff.Pending = new PendingBatchCount(product, batch);
        StatusTone = StatusToneOf.Info;
        StatusMessage = $"{_loc["expiry.countOpened"]} {row.ItemName} · {row.BatchNumber}";
        _navigate?.Invoke("inventory.count");
        return Task.CompletedTask;
    }
}
