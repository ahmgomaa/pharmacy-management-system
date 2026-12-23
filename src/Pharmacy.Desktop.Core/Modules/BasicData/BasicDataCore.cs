using System.Collections.ObjectModel;
using System.Globalization;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.BasicData;

public enum MasterFieldKind
{
    Text,
    Number,
    Flag,
    Choice
}

public sealed class MasterField : ObservableObject
{
    private string _value;
    private bool _checked;
    private string? _selectedCode;
    private string? _error;

    public MasterField(string name, string labelKey, MasterFieldKind kind = MasterFieldKind.Text, string? value = null,
        bool isRightToLeft = false)
    {
        Name = name;
        LabelKey = labelKey;
        Kind = kind;
        IsRightToLeft = isRightToLeft;
        _value = value ?? string.Empty;
        Options = new ObservableCollection<MasterChoice>();
    }

    public string Name { get; }

    public string LabelKey { get; }

    public MasterFieldKind Kind { get; }

    public bool IsRightToLeft { get; }

    public ObservableCollection<MasterChoice> Options { get; }

    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value))
            {
                Error = null;
            }
        }
    }

    public bool Checked
    {
        get => _checked;
        set => SetProperty(ref _checked, value);
    }

    public string? SelectedCode
    {
        get => _selectedCode;
        set
        {
            if (SetProperty(ref _selectedCode, value))
            {
                Error = null;
            }
        }
    }

    public string? Error
    {
        get => _error;
        set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(Error);

    public bool IsVisible => Kind != MasterFieldKind.Flag;
}

public sealed record MasterChoice(string Code, string LabelKey);

public interface IBasicDataRow
{
    Guid Id { get; }

    string DisplayName { get; }

    bool IsActive { get; }
}

/// <summary>
/// The dialog half of a basic data screen: a title, a list of labelled fields, an inline error line and
/// Save (F9) / Cancel (Esc). A concrete screen fills the fields and writes them through the gateway.
/// </summary>
public abstract class MasterEditViewModel : ObservableObject
{
    private string? _statusMessage;
    private bool _isBusy;

    protected MasterEditViewModel(IBasicDataGateway gateway, Loc loc, Guid? id = null)
    {
        Gateway = gateway;
        Loc = loc;
        Id = id;
        Fields = new ObservableCollection<MasterField>();
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsBusy);
        CancelCommand = new RelayCommand(() => Cancelled?.Invoke());
    }

    public event Action? Saved;

    public event Action? Cancelled;

    public IBasicDataGateway Gateway { get; }

    public Loc Loc { get; }

    public Guid? Id { get; }

    public ObservableCollection<MasterField> Fields { get; }

    public AsyncRelayCommand SaveCommand { get; }

    public RelayCommand CancelCommand { get; }

    public abstract string TitleKey { get; }

    public string Title => Loc[TitleKey];

    public string? StatusMessage
    {
        get => _statusMessage;
        protected set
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
            if (SetProperty(ref _isBusy, value))
            {
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsNew => Id is null;

    public MasterField Field(string name) => Fields.First(field => field.Name == name);

    public async Task<bool> SaveAsync()
    {
        if (!Validate())
        {
            return false;
        }

        IsBusy = true;
        try
        {
            var saved = await SaveCoreAsync();
            if (!saved)
            {
                return false;
            }

            StatusTone = StatusToneOf.Saved;
            StatusMessage = Loc["basicdata.saved"];
            Saved?.Invoke();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    protected abstract Task<bool> SaveCoreAsync();

    protected abstract bool Validate();

    protected MasterField AddText(string name, string labelKey, string? value = null, bool rightToLeft = false)
    {
        var field = new MasterField(name, labelKey, MasterFieldKind.Text, value, rightToLeft);
        Fields.Add(field);
        return field;
    }

    protected MasterField AddFlag(string name, string labelKey, bool value)
    {
        var field = new MasterField(name, labelKey, MasterFieldKind.Flag) { Checked = value };
        Fields.Add(field);
        return field;
    }

    protected MasterField AddChoice(string name, string labelKey, string? selectedCode, params MasterChoice[] options)
    {
        var field = new MasterField(name, labelKey, MasterFieldKind.Choice) { SelectedCode = selectedCode };
        foreach (var option in options)
        {
            field.Options.Add(option);
        }

        Fields.Add(field);
        return field;
    }

    protected bool RequireText(string name, string messageKey)
    {
        var field = Field(name);
        if (!string.IsNullOrWhiteSpace(field.Value))
        {
            return true;
        }

        field.Error = Loc[messageKey];
        StatusMessage = field.Error;
        return false;
    }

    protected bool Fail(string messageKey)
    {
        StatusMessage = Loc[messageKey];
        return false;
    }

    protected string DescribeError(ApiErrorBody? error, string fallbackKey)
    {
        if (error is null)
        {
            return Loc[fallbackKey];
        }

        if (Loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? Loc[fallbackKey] : error.Message!;
    }
}

/// <summary>
/// The list half of a basic data screen: search, a grid, a totals strip, and the add / edit / deactivate
/// action row. The concrete screen supplies the rows, the editor and the way it reloads.
/// </summary>
public abstract class MasterListViewModel<TRow> : ObservableObject where TRow : class, IBasicDataRow
{
    private string _searchText = string.Empty;
    private string? _statusMessage;
    private bool _isBusy;
    private TRow? _selected;

    protected MasterListViewModel(IBasicDataGateway gateway, Loc loc)
    {
        Gateway = gateway;
        Loc = loc;
        Rows = new ObservableCollection<TRow>();
        SearchCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        NewCommand = new RelayCommand(NewRecord);
        EditCommand = new RelayCommand(EditSelected, () => _selected is not null);
        DeactivateCommand = new RelayCommand(ToggleSelectedActive, () => _selected is not null);
    }

    public event Action<MasterEditViewModel>? EditRequested;

    public IBasicDataGateway Gateway { get; }

    public Loc Loc { get; }

    public ObservableCollection<TRow> Rows { get; }

    public AsyncRelayCommand SearchCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }

    public RelayCommand NewCommand { get; }

    public RelayCommand EditCommand { get; }

    public RelayCommand DeactivateCommand { get; }

    public abstract string TitleKey { get; }

    public abstract string EmptyKey { get; }

    public string Title => Loc[TitleKey];

    public string EmptyMessage => Loc[EmptyKey];

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public TRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                EditCommand.RaiseCanExecuteChanged();
                DeactivateCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(ActiveActionKey));
                OnPropertyChanged(nameof(ActiveActionText));
                _ = OnSelectedChangedAsync(value);
            }
        }
    }

    public bool HasSelection => _selected is not null;

    public string ActiveActionKey => _selected is { IsActive: true } ? "basicdata.deactivate" : "basicdata.activate";

    public string ActiveActionText => Loc[ActiveActionKey];

    public string? StatusMessage
    {
        get => _statusMessage;
        protected set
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
            if (SetProperty(ref _isBusy, value))
            {
                SearchCommand.RaiseCanExecuteChanged();
                RefreshCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public int Count => Rows.Count;

    public int ActiveCount => Rows.Count(row => row.IsActive);

    public string CountLabel => Count.ToString(CultureInfo.InvariantCulture);

    public string ActiveLabel => ActiveCount.ToString(CultureInfo.InvariantCulture);

    public bool IsEmpty => Rows.Count == 0;

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var result = await FetchAsync(SearchText, CancellationToken.None);
            Rows.Clear();

            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = DescribeError(result.Error);
                Selected = null;
                NotifyTotals();
                return;
            }

            foreach (var row in result.Value)
            {
                Rows.Add(row);
            }

            StatusMessage = null;
            Selected = null;
            NotifyTotals();
        }
        finally
        {
            IsBusy = false;
        }
    }

    protected abstract Task<ApiResult<IReadOnlyList<TRow>>> FetchAsync(string? query,
        CancellationToken cancellationToken);

    protected abstract Task<MasterEditViewModel> CreateEditorAsync(TRow? row);

    protected abstract Task<ApiResult<TRow>> SetActiveAsync(TRow row, bool active, CancellationToken cancellationToken);

    protected virtual Task OnSelectedChangedAsync(TRow? row) => Task.CompletedTask;

    protected void NotifyTotals()
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(ActiveLabel));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyMessage));
        NotifyExtraTotals();
    }

    /// <summary>
    /// A screen's own strip figures, raised when the totals are. Without this a count computed from the rows
    /// binds once, while the grid is still empty, and keeps reading zero after the rows arrive - which is what
    /// the banks and wallets strip did: two rows, one of each, and "Banks 0, Wallets 0" underneath them.
    /// </summary>
    protected virtual void NotifyExtraTotals()
    {
    }

    private async void NewRecord()
    {
        var editor = await CreateEditorAsync(null);
        editor.Saved += () => { _ = LoadAsync(); };
        EditRequested?.Invoke(editor);
    }

    private async void EditSelected()
    {
        if (_selected is null)
        {
            return;
        }

        var editor = await CreateEditorAsync(_selected);
        editor.Saved += () => { _ = LoadAsync(); };
        EditRequested?.Invoke(editor);
    }

    private void ToggleSelectedActive()
    {
        if (_selected is { } row)
        {
            _ = SetActiveAndReloadAsync(row, !row.IsActive);
        }
    }

    private async Task SetActiveAndReloadAsync(TRow row, bool active)
    {
        var result = await SetActiveAsync(row, active, CancellationToken.None);
        if (!result.IsSuccess)
        {
            StatusMessage = DescribeError(result.Error);
            return;
        }

        StatusTone = StatusToneOf.Saved;
        StatusMessage = Loc[active ? "basicdata.activated" : "basicdata.deactivated"];
        await LoadAsync();
    }

    private string DescribeError(ApiErrorBody? error)
    {
        if (error is null)
        {
            return Loc["basicdata.failed"];
        }

        if (Loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr))
        {
            return error.MessageAr!;
        }

        return string.IsNullOrWhiteSpace(error.Message) ? Loc["basicdata.failed"] : error.Message!;
    }
}
