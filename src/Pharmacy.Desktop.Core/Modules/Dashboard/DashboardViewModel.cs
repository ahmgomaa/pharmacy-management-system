using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Calendar;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Dashboard;

/// <summary>
/// The counter's first screen: what is about to expire, what has fallen under its minimum stock,
/// what the day has sold so far and where the drawer stands against the server's expected cash.
/// It reads the report and shift endpoints the API already exposes and adds nothing of its own.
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
    private bool _hasShift;
    private string _shiftStatusLabel = string.Empty;
    private string _shiftOpenedLabel = string.Empty;
    private string _openingFloatLabel = string.Empty;
    private string _movementsLabel = string.Empty;
    private string _expectedCashLabel = string.Empty;
    private string _varianceLabel = string.Empty;

    public DashboardViewModel(IApiClient apiClient, Loc loc, Func<DateOnly>? today = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _today = today ?? (() => DateOnly.FromDateTime(DateTime.Today));

        Expiring = new ObservableCollection<ExpiryAlertRow>();
        LowStock = new ObservableCollection<LowStockRow>();
        Calendar = new SalesCalendar(apiClient, loc, _today)
        {
            DayOpened = day => OpenDayRequested?.Invoke(day)
        };
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        ClearShift();
    }

    public ObservableCollection<ExpiryAlertRow> Expiring { get; }

    public ObservableCollection<LowStockRow> LowStock { get; }

    public SalesCalendar Calendar { get; }

    /// <summary>Set by the shell wiring so a day picked on the dashboard opens that day's receipts.</summary>
    public Action<DateOnly>? OpenDayRequested { get; set; }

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

    public string TodayLabel => _loc.FormatDate(_today().ToDateTime(TimeOnly.MinValue));

    public int ExpiringCount => Expiring.Count;

    public int LowStockCount => LowStock.Count;

    public string TodayReceiptsLabel => _todayReceipts.ToString(CultureInfo.InvariantCulture);

    public string TodayTotalLabel => _loc.FormatMoney(_todayTotal);

    public string ExpiringCountLabel => ExpiringCount.ToString(CultureInfo.InvariantCulture);

    public string LowStockCountLabel => LowStockCount.ToString(CultureInfo.InvariantCulture);

    public bool HasShift
    {
        get => _hasShift;
        private set => SetProperty(ref _hasShift, value);
    }

    public string ShiftStatusLabel
    {
        get => _shiftStatusLabel;
        private set => SetProperty(ref _shiftStatusLabel, value);
    }

    public string ShiftOpenedLabel
    {
        get => _shiftOpenedLabel;
        private set => SetProperty(ref _shiftOpenedLabel, value);
    }

    public string OpeningFloatLabel
    {
        get => _openingFloatLabel;
        private set => SetProperty(ref _openingFloatLabel, value);
    }

    public string MovementsLabel
    {
        get => _movementsLabel;
        private set => SetProperty(ref _movementsLabel, value);
    }

    public string ExpectedCashLabel
    {
        get => _expectedCashLabel;
        private set => SetProperty(ref _expectedCashLabel, value);
    }

    public string VarianceLabel
    {
        get => _varianceLabel;
        private set => SetProperty(ref _varianceLabel, value);
    }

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
                    .Where(row => row.MinimumStock > 0 && row.Available <= row.MinimumStock)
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

            await Calendar.LoadAsync();
            var todayRow = Calendar.RowFor(today);
            _todayReceipts = todayRow?.Receipts ?? 0;
            _todayTotal = todayRow?.Total ?? 0m;

            await LoadShiftAsync();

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

    private async Task LoadShiftAsync()
    {
        var shift = await _apiClient.GetCurrentShiftDetailAsync(CancellationToken.None);
        if (!shift.IsSuccess || shift.Value is null)
        {
            // No open shift is an ordinary answer, not a failure: the drawer has nothing to show yet.
            ClearShift();
            return;
        }

        var detail = shift.Value;
        var movements = await _apiClient.GetCashMovementsAsync(CancellationToken.None);
        var net = movements.IsSuccess && movements.Value is not null
            ? Math.Round(movements.Value.Where(movement => movement.ShiftId == detail.Id).Sum(movement => movement.Amount), 2,
                MidpointRounding.AwayFromZero)
            : 0m;

        HasShift = true;
        ShiftStatusLabel = detail.Status;
        ShiftOpenedLabel = detail.OpenedAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        OpeningFloatLabel = _loc.FormatMoney(detail.OpeningAmount);
        MovementsLabel = _loc.FormatMoney(net);
        ExpectedCashLabel = detail.ExpectedClosingAmount is { } expected
            ? _loc.FormatMoney(expected)
            : _loc["shift.notClosed"];
        VarianceLabel = detail.Variance is { } variance
            ? _loc.FormatMoney(variance)
            : _loc["shift.notClosed"];
    }

    private void ClearShift()
    {
        HasShift = false;
        ShiftStatusLabel = _loc["shift.none"];
        ShiftOpenedLabel = _loc["shift.notClosed"];
        OpeningFloatLabel = _loc.FormatMoney(0m);
        MovementsLabel = _loc.FormatMoney(0m);
        ExpectedCashLabel = _loc["shift.notClosed"];
        VarianceLabel = _loc["shift.notClosed"];
    }

    private void RaiseTotals()
    {
        OnPropertyChanged(nameof(ExpiringCount));
        OnPropertyChanged(nameof(LowStockCount));
        OnPropertyChanged(nameof(ExpiringCountLabel));
        OnPropertyChanged(nameof(LowStockCountLabel));
        OnPropertyChanged(nameof(TodayReceiptsLabel));
        OnPropertyChanged(nameof(TodayTotalLabel));
        OnPropertyChanged(nameof(ExpectedCashLabel));
    }
}
