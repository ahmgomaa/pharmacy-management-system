using Pharmacy.Application.Abstractions;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Modules.DayClose;

/// <summary>
/// Where a day-close sheet goes: to a file, or to the printer. Two methods because they are two promises - a
/// file the accountant can open, and paper on the wall - and a screen that claims one has to have done it.
/// </summary>
public interface IDayCloseOutput
{
    Task<bool> ExportAsync(string fileName, string csv, CancellationToken cancellationToken);

    Task<bool> PrintAsync(string jobName, string text, CancellationToken cancellationToken);
}

/// <summary>
/// The day-close report: one business day's money, from the terminal's own tables, printed and exported from
/// the same figures. The pharmacy could close its till and had no sheet saying what the day had been.
/// </summary>
public sealed class DayCloseViewModel : ObservableObject
{
    private readonly IDayCloseRepository? _repository;
    private readonly IDayCloseOutput? _output;
    private readonly Loc _loc;

    private DayCloseReport? _report;
    private string? _statusMessage;
    private bool _isBusy;

    public DayCloseViewModel(Loc loc, IDayCloseRepository? repository = null, IDayCloseOutput? output = null,
        Func<DateOnly>? today = null)
    {
        _loc = loc;
        _repository = repository;
        _output = output;
        BusinessDate = (today ?? (() => Pharmacy.Domain.Rules.CairoTime.Today))();
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        ExportCommand = new AsyncRelayCommand(ExportAsync, () => !IsBusy && _report is not null);
        PrintCommand = new AsyncRelayCommand(PrintAsync, () => !IsBusy && _report is not null);
    }

    public DateOnly BusinessDate { get; }

    public DayCloseReport? Report => _report;
    // ---- the screen's own figures, all read from the same report the printed sheet renders ----

    public string BranchName => _report?.BranchName ?? string.Empty;

    public string TakenLabel => Money(_report?.SalesTotal ?? 0m);

    public string PaidOutLabel => Money((_report?.Refunds ?? 0m) + (_report?.Expenses ?? 0m)
        + (_report?.CashOut ?? 0m));

    public string ExpectedLabel => Money(_report?.ExpectedDrawer ?? 0m);

    public string VarianceLabel => _report is { HasCount: true } report ? Money(report.Variance) : "-";

    public bool HasVariance => _report is { HasCount: true, IsBalanced: false };

    public bool DrawerBalances => _report is { HasCount: true, IsBalanced: true };

    /// <summary>
    /// A shift still open has no count, so there is no difference to state: the sheet says the drawer has not
    /// been counted rather than showing a variance against zero.
    /// </summary>
    public string VarianceCaption => _report is { HasCount: false }
        ? _loc["dayclose.notCounted"]
        : DrawerBalances ? _loc["dayclose.balanced"] : _loc["dayclose.notBalanced"];

    public string ReceiptsLabel => (_report?.Receipts ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The tenders as rows: a method and its amount, right-aligned the way a till lists money.</summary>
    public IReadOnlyList<DayCloseLine> Tenders => _report is null
        ? []
        :
        [
            new(_loc["dayclose.cash"], Money(_report.CashSales), true),
            new(_loc["dayclose.instapay"], Money(_report.InstapaySales), false),
            new(_loc["dayclose.wallet"], Money(_report.WalletSales), false),
            new(_loc["dayclose.credit"], Money(_report.CreditSales), false)
        ];

    /// <summary>The drawer's movements as rows, newest last, each with the reason typed at the till.</summary>
    public IReadOnlyList<DayCloseLine> Movements => _report is null
        ? []
        : _report.Movements.Select(movement => new DayCloseLine(
            MovementLabel(movement.Kind) + (string.IsNullOrWhiteSpace(movement.Reason) ? string.Empty
                : " - " + movement.Reason),
            Money(movement.Amount), movement.Amount < 0m)).ToList();

    public bool HasMovements => Movements.Count > 0;

    /// <summary>The three figures across the top: what came in, what went out, what the drawer should hold.</summary>
    public IReadOnlyList<DayCloseFigure> Figures => _report is null
        ? []
        :
        [
            new(_loc["dayclose.taken"], TakenLabel),
            new(_loc["dayclose.paidOut"], PaidOutLabel),
            new(_loc["dayclose.expected"], ExpectedLabel)
        ];

    /// <summary>The drawer's own arithmetic under the tables: float, expected, counted, difference.</summary>
    public IReadOnlyList<DayCloseLine> DrawerLines => _report is null
        ? []
        :
        [
            new(_loc["dayclose.openingFloat"], Money(_report.OpeningFloat), false),
            new(_loc["dayclose.expected"], ExpectedLabel, false),
            new(_loc["dayclose.counted"], _report.HasCount ? Money(_report.CountedDrawer) : "-", false),
            new(_loc["dayclose.variance"], VarianceLabel, HasVariance)
        ];

    private string MovementLabel(string kind) => kind switch
    {
        "ADJUSTMENT" => _loc["dayclose.adjustment"],
        "EXPENSE" => _loc["dayclose.expenses"],
        "CASH_REFUND" => _loc["dayclose.refunds"],
        "CASH_SALE" => _loc["dayclose.cash"],
        "OPENING" => _loc["dayclose.openingFloat"],
        _ => kind
    };

    private string Money(decimal amount) => _loc.FormatMoney(amount);


    public bool HasReport => _report is not null;

    /// <summary>The day close counts the branch's whole day, every shift - and its heading says so.</summary>
    public string Title => _loc["dayclose.title"] + " — " + _loc["dayclose.scope"];

    public string Sheet => _report is null ? string.Empty : DayCloseWriter.Render(_report, _loc);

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

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value))
            {
                return;
            }

            RefreshCommand.RaiseCanExecuteChanged();
            ExportCommand.RaiseCanExecuteChanged();
            PrintCommand.RaiseCanExecuteChanged();
        }
    }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand ExportCommand { get; }

    public AsyncRelayCommand PrintCommand { get; }

    public async Task LoadAsync()
    {
        if (_repository is null)
        {
            StatusMessage = _loc["dayclose.failed"];
            return;
        }

        IsBusy = true;
        try
        {
            _report = await _repository.GetAsync(BranchId, BusinessDate, CancellationToken.None);
            StatusMessage = null;
            OnPropertyChanged(nameof(Report));
            OnPropertyChanged(nameof(HasReport));
            OnPropertyChanged(nameof(Sheet));
            RaiseFigures();
        }
        catch (Exception exception)
        {
            StatusMessage = exception.GetBaseException().Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The branch the sheet is for. Set by the screen from the session before the first load.</summary>
    public Guid BranchId { get; set; }

    private void RaiseFigures()
    {
        foreach (var name in new[]
                 {
                     nameof(BranchName), nameof(TakenLabel), nameof(PaidOutLabel), nameof(ExpectedLabel),
                     nameof(VarianceLabel), nameof(HasVariance), nameof(DrawerBalances), nameof(VarianceCaption),
                     nameof(ReceiptsLabel), nameof(Tenders), nameof(Movements), nameof(HasMovements),
                     nameof(Figures), nameof(DrawerLines)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    public async Task ExportAsync()
    {
        if (_report is null || _output is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var name = "day-close-" + _report.BusinessDate.ToString("yyyy-MM-dd") + ".csv";
            StatusTone = StatusToneOf.Info;
            StatusMessage = await _output.ExportAsync(name, DayCloseWriter.Csv(_report), CancellationToken.None)
                ? _loc["dayclose.exported"]
                : _loc["dayclose.failed"];
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task PrintAsync()
    {
        if (_report is null || _output is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var name = _loc["dayclose.title"] + " " + _report.BusinessDate.ToString("yyyy-MM-dd");
            StatusTone = StatusToneOf.Info;
            StatusMessage = await _output.PrintAsync(name, DayCloseWriter.Render(_report, _loc), CancellationToken.None)
                ? _loc["dayclose.printed"]
                : _loc["dayclose.failed"];
        }
        finally
        {
            IsBusy = false;
        }
    }

}

/// <summary>One line of the sheet's small tables: a label, its amount, and whether it is money out.</summary>
public sealed record DayCloseLine(string Label, string Amount, bool IsOut);

/// <summary>One of the three figures across the top of the sheet: its caption and its amount.</summary>
public sealed record DayCloseFigure(string Caption, string Amount);
