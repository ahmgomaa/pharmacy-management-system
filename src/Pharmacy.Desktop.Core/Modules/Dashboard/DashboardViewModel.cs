using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Dashboard;

/// <summary>
/// The counter's first screen: what is about to expire, what has fallen under its minimum stock,
/// what the day has sold so far and which integration messages the server rejected.
/// It reads the report endpoints the API already exposes and adds nothing of its own.
/// </summary>
public sealed class DashboardViewModel : ObservableObject
{
    public const int ExpiryWindowDays = 90;

    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private readonly Func<DateOnly> _today;
    private bool _isBusy;
    private string? _statusMessage;
    private int _todayReceipts;
    private decimal _todayTotal;
    private string _updatedLabel = string.Empty;

    public DashboardViewModel(IApiClient apiClient, Loc loc, Func<DateOnly>? today = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _today = today ?? (() => DateOnly.FromDateTime(DateTime.Today));

        Expiring = new ObservableCollection<ExpiryAlertRow>();
        LowStock = new ObservableCollection<LowStockRow>();
        SalesDays = new ObservableCollection<SalesSummaryRowDto>();
        FailedMessages = new ObservableCollection<IntegrationMessageDto>();
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
    }

    public ObservableCollection<ExpiryAlertRow> Expiring { get; }

    public ObservableCollection<LowStockRow> LowStock { get; }

    public ObservableCollection<SalesSummaryRowDto> SalesDays { get; }

    public ObservableCollection<IntegrationMessageDto> FailedMessages { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommand.RaiseCanExecuteChanged();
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

    public string UpdatedLabel
    {
        get => _updatedLabel;
        private set => SetProperty(ref _updatedLabel, value);
    }

    public int ExpiringCount => Expiring.Count;

    public int LowStockCount => LowStock.Count;

    public int FailedCount => FailedMessages.Count;

    public string TodayLabel => _loc.FormatDate(_today().ToDateTime(TimeOnly.MinValue));

    public string TodayReceiptsLabel => _todayReceipts.ToString(CultureInfo.InvariantCulture);

    public string TodayTotalLabel => _loc.FormatMoney(_todayTotal);

    public string ExpiringCountLabel => ExpiringCount.ToString(CultureInfo.InvariantCulture);

    public string LowStockCountLabel => LowStockCount.ToString(CultureInfo.InvariantCulture);

    public string FailedCountLabel => FailedCount.ToString(CultureInfo.InvariantCulture);

    public async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        var failures = 0;
        try
        {
            var today = _today();

            var expiry = await _apiClient.GetExpiryAlertsAsync(ExpiryWindowDays, CancellationToken.None);
            Expiring.Clear();
            if (expiry.IsSuccess && expiry.Value is not null)
            {
                foreach (var alert in expiry.Value
                             .OrderBy(alert => alert.ExpiryDate)
                             .ThenBy(alert => alert.NameEn)
                             .Take(100))
                {
                    Expiring.Add(new ExpiryAlertRow(alert, today));
                }
            }
            else
            {
                failures++;
            }

            var stock = await _apiClient.GetStockOnHandAsync(CancellationToken.None);
            LowStock.Clear();
            if (stock.IsSuccess && stock.Value is not null)
            {
                var rows = stock.Value
                    .Where(row => row.MinimumStock > 0 && row.OnHand <= row.MinimumStock)
                    .Select(row => new LowStockRow(row))
                    .OrderByDescending(row => row.Shortfall)
                    .ThenBy(row => row.NameEn)
                    .Take(100);

                foreach (var row in rows)
                {
                    LowStock.Add(row);
                }
            }
            else
            {
                failures++;
            }

            var sales = await _apiClient.GetSalesSummaryAsync(today.AddDays(-6), today, CancellationToken.None);
            SalesDays.Clear();
            _todayReceipts = 0;
            _todayTotal = 0m;
            if (sales.IsSuccess && sales.Value is not null)
            {
                foreach (var row in sales.Value.OrderBy(row => row.Day))
                {
                    SalesDays.Add(row);
                }

                var todayRow = sales.Value.FirstOrDefault(row => row.Day == today);
                if (todayRow is not null)
                {
                    _todayReceipts = todayRow.Receipts;
                    _todayTotal = todayRow.Total;
                }
            }
            else
            {
                failures++;
            }

            var rejected = await _apiClient.GetIntegrationMessagesAsync("REJECTED", CancellationToken.None);
            var deadLettered = await _apiClient.GetIntegrationMessagesAsync("DEAD_LETTER", CancellationToken.None);
            FailedMessages.Clear();
            var messages = new List<IntegrationMessageDto>();
            if (rejected.IsSuccess && rejected.Value is not null)
            {
                messages.AddRange(rejected.Value);
            }
            else
            {
                failures++;
            }

            if (deadLettered.IsSuccess && deadLettered.Value is not null)
            {
                messages.AddRange(deadLettered.Value);
            }
            else
            {
                failures++;
            }

            foreach (var message in messages.OrderByDescending(message => message.CreatedAt).Take(50))
            {
                FailedMessages.Add(message);
            }

            StatusMessage = failures > 0 ? _loc["dashboard.failedLoad"] : null;
            var now = DateTime.Now;
            UpdatedLabel = _loc.FormatDate(now) + " " + now.ToString("HH:mm", CultureInfo.InvariantCulture);
            RaiseTotals();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(ExpiringCount));
        OnPropertyChanged(nameof(LowStockCount));
        OnPropertyChanged(nameof(FailedCount));
        OnPropertyChanged(nameof(ExpiringCountLabel));
        OnPropertyChanged(nameof(LowStockCountLabel));
        OnPropertyChanged(nameof(FailedCountLabel));
        OnPropertyChanged(nameof(TodayReceiptsLabel));
        OnPropertyChanged(nameof(TodayTotalLabel));
    }
}
