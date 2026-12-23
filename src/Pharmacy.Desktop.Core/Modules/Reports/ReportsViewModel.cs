using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Domain.Rules;

namespace Pharmacy.Desktop.Core.Modules.Reports;

/// <summary>
/// The reports screen: one named report per tab, all of them read from GET /reports/{name}.
/// The date range applies to the two reports that are dated; stock on hand is a snapshot.
/// </summary>
public sealed class ReportsViewModel : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private readonly Func<DateOnly> _today;
    private string _fromText;
    private string _toText;
    private string? _statusMessage;
    private bool _isBusy;

    private readonly Pharmacy.Desktop.Core.Data.ReportsGateway? _reports;

    public ReportsViewModel(IApiClient apiClient, Loc loc, Func<DateOnly>? today = null,
        Pharmacy.Desktop.Core.Data.ReportsGateway? reports = null)
    {
        _apiClient = apiClient;
        _reports = reports;
        _loc = loc;
        _today = today ?? (() => CairoTime.Today);

        var todayValue = _today();
        _fromText = FormatDate(todayValue.AddDays(-30));
        _toText = FormatDate(todayValue);

        SalesRows = new ObservableCollection<SalesSummaryRowDto>();
        StockRows = new ObservableCollection<StockOnHandRowDto>();
        ProfitRows = new ObservableCollection<ProfitRowDto>();
        RunCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
    }

    public ObservableCollection<SalesSummaryRowDto> SalesRows { get; }

    public ObservableCollection<StockOnHandRowDto> StockRows { get; }

    public ObservableCollection<ProfitRowDto> ProfitRows { get; }

    public AsyncRelayCommand RunCommand { get; }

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

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RunCommand.RaiseCanExecuteChanged();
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

    public string SalesReceiptsLabel => SalesRows.Sum(row => row.Receipts).ToString(CultureInfo.InvariantCulture);

    public string SalesTotalLabel => _loc.FormatMoney(SalesRows.Sum(row => row.Total));

    public string StockItemCountLabel => StockRows.Count.ToString(CultureInfo.InvariantCulture);

    public string StockUnitsLabel => StockRows.Sum(row => row.OnHand).ToString("0.###", CultureInfo.InvariantCulture);

    public string StockAvailableLabel => StockRows.Sum(row => row.Available).ToString("0.###", CultureInfo.InvariantCulture);

    public string StockQuarantinedLabel => StockRows.Sum(row => row.Quarantined).ToString("0.###", CultureInfo.InvariantCulture);

    public string StockExpiredLabel => StockRows.Sum(row => row.Expired).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Short of the reorder minimum on what can be sold, which is the figure that costs a sale.</summary>
    public string StockBelowMinimumLabel => StockRows
        .Count(row => row.IsBelowMinimum)
        .ToString(CultureInfo.InvariantCulture);

    public string ProfitRevenueLabel => _loc.FormatMoney(ProfitRows.Sum(row => row.Revenue));

    public string ProfitCostLabel => _loc.FormatMoney(ProfitRows.Sum(row => row.Cost));

    public string ProfitNetLabel => _loc.FormatMoney(ProfitRows.Sum(row => row.Profit));

    public async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (!TryReadRange(out var from, out var to))
        {
            // status-tone: refusals only - every message this screen writes is a refusal or a warning, which is the
            // tone these have always been drawn in; a save or a note must name its tone instead of relying on this.
            StatusMessage = _loc["reports.badDate"];
            return;
        }

        IsBusy = true;
        var failures = 0;
        try
        {
            var sales = _reports is { } reports
                ? await reports.GetSalesSummaryAsync(from, to, CancellationToken.None)
                : await _apiClient.GetSalesSummaryAsync(from, to, CancellationToken.None);
            SalesRows.Clear();
            if (sales.IsSuccess && sales.Value is not null)
            {
                foreach (var row in sales.Value.OrderBy(row => row.Day))
                {
                    SalesRows.Add(row);
                }
            }
            else
            {
                failures++;
            }

            var stock = _reports is { } stockReports
                ? await stockReports.GetStockOnHandAsync(CancellationToken.None)
                : await _apiClient.GetStockOnHandAsync(CancellationToken.None);
            StockRows.Clear();
            if (stock.IsSuccess && stock.Value is not null)
            {
                foreach (var row in stock.Value.OrderBy(row => row.NameEn))
                {
                    StockRows.Add(row);
                }
            }
            else
            {
                failures++;
            }

            var profit = _reports is { } profitReports
                ? await profitReports.GetProfitAsync(from, to, CancellationToken.None)
                : await _apiClient.GetProfitAsync(from, to, CancellationToken.None);
            ProfitRows.Clear();
            if (profit.IsSuccess && profit.Value is not null)
            {
                foreach (var row in profit.Value.OrderBy(row => row.Day))
                {
                    ProfitRows.Add(row);
                }
            }
            else
            {
                failures++;
            }

            StatusMessage = failures > 0 ? _loc["reports.failed"] : null;
            RaiseTotals();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool TryReadRange(out DateOnly from, out DateOnly to)
    {
        from = default;
        to = default;

        var hasFrom = DateOnly.TryParseExact(FromText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out from);
        var hasTo = DateOnly.TryParseExact(ToText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out to);

        return hasFrom && hasTo && from <= to;
    }

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(SalesReceiptsLabel));
        OnPropertyChanged(nameof(SalesTotalLabel));
        OnPropertyChanged(nameof(StockItemCountLabel));
        OnPropertyChanged(nameof(StockUnitsLabel));
        OnPropertyChanged(nameof(StockAvailableLabel));
        OnPropertyChanged(nameof(StockQuarantinedLabel));
        OnPropertyChanged(nameof(StockExpiredLabel));
        OnPropertyChanged(nameof(StockBelowMinimumLabel));
        OnPropertyChanged(nameof(ProfitRevenueLabel));
        OnPropertyChanged(nameof(ProfitCostLabel));
        OnPropertyChanged(nameof(ProfitNetLabel));
    }

    private static string FormatDate(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
