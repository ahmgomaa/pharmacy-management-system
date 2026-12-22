using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Calendar;

/// <summary>One cell of the month calendar: a day of the month with what it sold, or a blank pad.</summary>
public sealed class SalesCalendarCell : ObservableObject
{
    private bool _isSelected;

    public SalesCalendarCell(DateOnly date, SalesSummaryRowDto? row, DateOnly today, Func<decimal, string>? money = null)
    {
        Date = date;
        DayLabel = date.Day.ToString(CultureInfo.InvariantCulture);
        ReceiptsLabel = row is null ? string.Empty : row.Receipts.ToString(CultureInfo.InvariantCulture);
        TotalLabel = row is null ? string.Empty : row.Total.ToString("0.00", CultureInfo.InvariantCulture);
        FiguresLabel = row is null ? string.Empty : row.Receipts.ToString(CultureInfo.InvariantCulture);
        MoneyLabel = row is null ? string.Empty : (money ?? (value => value.ToString("#,##0.00", CultureInfo.InvariantCulture)))(row.Total);
        HasSales = row is not null;
        IsToday = date == today;
        IsEmpty = false;
    }

    private SalesCalendarCell()
    {
        Date = DateOnly.MinValue;
        DayLabel = string.Empty;
        ReceiptsLabel = string.Empty;
        TotalLabel = string.Empty;
        FiguresLabel = string.Empty;
        MoneyLabel = string.Empty;
        HasSales = false;
        IsToday = false;
        IsEmpty = true;
    }

    public DateOnly Date { get; }

    public string DayLabel { get; }

    public string ReceiptsLabel { get; }

    public string TotalLabel { get; }

    public string FiguresLabel { get; }

    public string MoneyLabel { get; }

    public bool HasSales { get; }

    public bool IsToday { get; }

    public bool IsEmpty { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public static SalesCalendarCell Pad() => new();
}

/// <summary>
/// The month calendar both the dashboard and the reports screen show: one cell per day with the
/// receipts and the money that day took, a stepper for the month, and the receipts of the day the
/// operator picks. A day the month does not reach is blank, not zero.
/// </summary>
public sealed class SalesCalendar : ObservableObject
{
    private readonly IApiClient _apiClient;
    private readonly Loc _loc;
    private readonly Func<DateOnly> _today;
    private DateOnly _month;
    private SalesCalendarCell? _selectedCell;
    private string _selectedDayLabel = string.Empty;
    private bool _isBusy;
    private IReadOnlyDictionary<DateOnly, SalesSummaryRowDto> _rows = new Dictionary<DateOnly, SalesSummaryRowDto>();

    public SalesCalendar(IApiClient apiClient, Loc loc, Func<DateOnly>? today = null, DateOnly? month = null)
    {
        _apiClient = apiClient;
        _loc = loc;
        _today = today ?? (() => DateOnly.FromDateTime(DateTime.Today));
        _month = FirstOfMonth(month ?? _today());

        Cells = new ObservableCollection<SalesCalendarCell>();
        DayReceipts = new ObservableCollection<DayReceiptDto>();
        PreviousMonthCommand = new AsyncRelayCommand(() => ShiftMonthAsync(-1), () => !IsBusy);
        NextMonthCommand = new AsyncRelayCommand(() => ShiftMonthAsync(1), () => !IsBusy);
        SelectDayCommand = new RelayCommand<SalesCalendarCell>(cell => { _ = SelectDayAsync(cell); });

        Fill(new Dictionary<DateOnly, SalesSummaryRowDto>());
    }

    public ObservableCollection<SalesCalendarCell> Cells { get; }

    public ObservableCollection<DayReceiptDto> DayReceipts { get; }

    public AsyncRelayCommand PreviousMonthCommand { get; }

    public AsyncRelayCommand NextMonthCommand { get; }

    public RelayCommand<SalesCalendarCell> SelectDayCommand { get; }

    /// <summary>Raised when a day is picked, so a screen that shows the receipts elsewhere can open them.</summary>
    public Action<DateOnly>? DayOpened { get; set; }

    public DateOnly Month => _month;

    public string MonthLabel => _month.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public IReadOnlyList<string> WeekdayLabels => _loc.IsArabic
        ? ["سبت", "أحد", "اثن", "ثلا", "أرب", "خمي", "جمع"]
        : ["Sat", "Sun", "Mon", "Tue", "Wed", "Thu", "Fri"];

    public string SelectedDayLabel
    {
        get => _selectedDayLabel;
        private set => SetProperty(ref _selectedDayLabel, value);
    }

    public string SelectedDayTotalLabel => _loc.FormatMoney(DayReceipts.Sum(receipt => receipt.Total));

    public bool HasSelectedDay => _selectedCell is not null;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                PreviousMonthCommand.RaiseCanExecuteChanged();
                NextMonthCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The day's own summary row, when the month has sales on it.</summary>
    public SalesSummaryRowDto? RowFor(DateOnly day) => _rows.GetValueOrDefault(day);

    public DateOnly FirstDay => _month;

    public DateOnly LastDay => _month.AddMonths(1).AddDays(-1);

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var summary = await _apiClient.GetSalesSummaryAsync(FirstDay, LastDay, CancellationToken.None);
            var rows = summary.IsSuccess && summary.Value is not null
                ? summary.Value.ToDictionary(row => row.Day)
                : new Dictionary<DateOnly, SalesSummaryRowDto>();
            _rows = rows;
            Fill(rows);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SelectDayAsync(SalesCalendarCell? cell)
    {
        if (cell is null || cell.IsEmpty)
        {
            return;
        }

        foreach (var other in Cells)
        {
            other.IsSelected = ReferenceEquals(other, cell);
        }

        _selectedCell = cell;
        SelectedDayLabel = _loc.FormatDate(cell.Date.ToDateTime(TimeOnly.MinValue));
        DayReceipts.Clear();

        var receipts = await _apiClient.GetDayReceiptsAsync(cell.Date, CancellationToken.None);
        if (receipts.IsSuccess && receipts.Value is not null)
        {
            foreach (var receipt in receipts.Value.OrderBy(receipt => receipt.SoldAt))
            {
                DayReceipts.Add(receipt);
            }
        }

        OnPropertyChanged(nameof(HasSelectedDay));
        OnPropertyChanged(nameof(SelectedDayTotalLabel));
        DayOpened?.Invoke(cell.Date);
    }

    public async Task ShowMonthAsync(DateOnly day)
    {
        _month = FirstOfMonth(day);
        OnPropertyChanged(nameof(Month));
        OnPropertyChanged(nameof(MonthLabel));
        await LoadAsync();
    }

    private async Task ShiftMonthAsync(int months)
    {
        _month = _month.AddMonths(months);
        OnPropertyChanged(nameof(Month));
        OnPropertyChanged(nameof(MonthLabel));
        await LoadAsync();
    }

    private void Fill(IReadOnlyDictionary<DateOnly, SalesSummaryRowDto> rows)
    {
        Cells.Clear();
        var today = _today();

        // The counter's week starts on Saturday, so the first cell is the Saturday on or before the 1st.
        var offset = ((int)_month.DayOfWeek + 1) % 7;
        for (var pad = 0; pad < offset; pad++)
        {
            Cells.Add(SalesCalendarCell.Pad());
        }

        for (var day = _month; day <= LastDay; day = day.AddDays(1))
        {
            Cells.Add(new SalesCalendarCell(day, rows.GetValueOrDefault(day), today, _loc.FormatMoney));
        }

        while (Cells.Count % 7 != 0)
        {
            Cells.Add(SalesCalendarCell.Pad());
        }
    }

    private static DateOnly FirstOfMonth(DateOnly day) => new(day.Year, day.Month, 1);
}
