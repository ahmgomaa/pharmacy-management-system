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

    public bool HasReport => _report is not null;

    public string Title => _loc["dayclose.title"];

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
