using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Expiry;

/// <summary>
/// One horizon on the expiry screen: the batches that run out inside it, what they are worth, and the
/// three things a row can do about them. Each horizon keeps its own selection so a row picked under
/// "next 30 days" is never acted on by a button that belongs to the 90 day list.
/// </summary>
public sealed class ExpiryHorizon : ObservableObject
{
    private readonly ExpiryViewModel _owner;
    private ExpiryAlertDto? _selectedRow;

    public ExpiryHorizon(ExpiryViewModel owner, int days, string titleKey)
    {
        _owner = owner;
        Days = days;
        TitleKey = titleKey;

        QuarantineCommand = new AsyncRelayCommand(() => _owner.QuarantineAsync(this),
            () => !_owner.IsBusy && _owner.CanAdjust && SelectedRow is { IsQuarantined: false });
        ReleaseCommand = new AsyncRelayCommand(() => _owner.ReleaseAsync(this),
            () => !_owner.IsBusy && _owner.CanAdjust && SelectedRow is { IsQuarantined: true });
        ReturnCommand = new AsyncRelayCommand(() => _owner.DraftReturnAsync(this),
            () => !_owner.IsBusy && _owner.CanReturn && SelectedRow is not null);
        CountCommand = new AsyncRelayCommand(() => _owner.CountBatchAsync(this), () => !_owner.IsBusy && SelectedRow is not null);
    }

    public int Days { get; }

    private string TitleKey { get; }

    public string Title => _owner.Text(TitleKey);

    public ObservableCollection<ExpiryAlertDto> Rows { get; } = new();

    public ExpiryAlertDto? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                RaiseCommands();
            }
        }
    }

    public bool HasSelection => SelectedRow is not null;

    public bool CanAdjust => _owner.CanAdjust;

    public bool CanReturn => _owner.CanReturn;

    public bool HasRows => Rows.Count > 0;

    public bool IsEmptyVisible => Rows.Count == 0;

    public int BatchCount => Rows.Count;

    /// <summary>What the stock in this horizon cost: the money that goes if it expires on the shelf.</summary>
    public decimal TotalValue => Rows.Sum(row => row.ValueAtRisk);

    public string TotalValueLabel => _owner.FormatMoney(TotalValue);

    /// <summary>The one line a card carries under its title, so the total is readable without adding rows up.</summary>
    public string Summary => _owner.SummaryText(BatchCount, TotalValue);

    public string EmptyText => _owner.Text("expiry.horizon.empty");

    public AsyncRelayCommand QuarantineCommand { get; }

    public AsyncRelayCommand ReleaseCommand { get; }

    public AsyncRelayCommand ReturnCommand { get; }

    public AsyncRelayCommand CountCommand { get; }

    /// <summary>Fills the horizon from a fresh read, keeping days left ascending so the worst rows come first.</summary>
    public void Fill(IEnumerable<ExpiryAlertDto> rows)
    {
        var kept = SelectedRow;
        Rows.Clear();
        foreach (var row in rows.OrderBy(row => row.DaysLeft).ThenBy(row => row.ItemName, StringComparer.CurrentCulture))
        {
            Rows.Add(row);
        }

        SelectedRow = kept is null ? null : Rows.FirstOrDefault(row => row.BatchId == kept.BatchId);
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(IsEmptyVisible));
        OnPropertyChanged(nameof(BatchCount));
        OnPropertyChanged(nameof(TotalValue));
        OnPropertyChanged(nameof(TotalValueLabel));
        OnPropertyChanged(nameof(Summary));
        RaiseCommands();
    }

    public void RaiseCommands()
    {
        QuarantineCommand.RaiseCanExecuteChanged();
        ReleaseCommand.RaiseCanExecuteChanged();
        ReturnCommand.RaiseCanExecuteChanged();
        CountCommand.RaiseCanExecuteChanged();
    }
}
