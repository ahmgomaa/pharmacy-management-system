using System.Collections.ObjectModel;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;

namespace Pharmacy.Desktop.Core.Modules.Backup;

/// <summary>
/// The backup screen: choose where the dumps go, take one now, keep the last N, and restore a chosen
/// dump after a confirmation that names the database and the tables it replaces. The view supplies the
/// folder picker and the confirmation, so this stays testable without Windows.
/// </summary>
public sealed class BackupViewModel : ObservableObject
{
    private readonly IBackupGateway _gateway;
    private readonly Loc _loc;
    private string _folder = string.Empty;
    private int _keepCount = 10;
    private string? _statusMessage;
    private bool _isBusy;
    private bool _isStale;
    private string _database = string.Empty;
    private string _server = string.Empty;
    private string _lastBackupLabel = string.Empty;
    private string _lastBackupSizeLabel = string.Empty;
    private string _staleWarning = string.Empty;
    private string _toolProblem = string.Empty;
    private bool _canRun = true;
    private BackupFileDto? _selected;

    public BackupViewModel(IBackupGateway gateway, Loc loc)
    {
        _gateway = gateway;
        _loc = loc;

        Backups = new ObservableCollection<BackupFileDto>();
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        SaveSettingsCommand = new AsyncRelayCommand(SaveSettingsAsync, () => !IsBusy);
        BackupCommand = new AsyncRelayCommand(CreateBackupAsync, () => !IsBusy && CanRun);
        RestoreCommand = new AsyncRelayCommand(RestoreAsync, () => !IsBusy && CanRun && Selected is not null);
    }

    /// <summary>Set by the view: opens the folder picker and returns the chosen path, or null.</summary>
    public Func<string?>? PickFolder { get; set; }

    /// <summary>
    /// Set by the view: shows the confirmation that names what the restore replaces and returns true
    /// only when the user pressed the affirmative button.
    /// </summary>
    public Func<RestorePreviewDto, bool>? ConfirmRestore { get; set; }

    public ObservableCollection<BackupFileDto> Backups { get; }

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand SaveSettingsCommand { get; }
    public AsyncRelayCommand BackupCommand { get; }
    public AsyncRelayCommand RestoreCommand { get; }

    public string Folder
    {
        get => _folder;
        set => SetProperty(ref _folder, value);
    }

    public int KeepCount
    {
        get => _keepCount;
        set => SetProperty(ref _keepCount, value);
    }

    public BackupFileDto? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                RestoreCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Database
    {
        get => _database;
        private set => SetProperty(ref _database, value);
    }

    public string Server
    {
        get => _server;
        private set => SetProperty(ref _server, value);
    }

    public string LastBackupLabel
    {
        get => _lastBackupLabel;
        private set => SetProperty(ref _lastBackupLabel, value);
    }

    public string LastBackupSizeLabel
    {
        get => _lastBackupSizeLabel;
        private set => SetProperty(ref _lastBackupSizeLabel, value);
    }

    public string StaleWarning
    {
        get => _staleWarning;
        private set
        {
            if (SetProperty(ref _staleWarning, value))
            {
                OnPropertyChanged(nameof(HasStaleWarning));
            }
        }
    }

    public bool HasStaleWarning => !string.IsNullOrWhiteSpace(StaleWarning);

    public bool IsStale
    {
        get => _isStale;
        private set => SetProperty(ref _isStale, value);
    }

    public string ToolProblem
    {
        get => _toolProblem;
        private set
        {
            if (SetProperty(ref _toolProblem, value))
            {
                OnPropertyChanged(nameof(HasToolProblem));
            }
        }
    }

    public bool HasToolProblem => !string.IsNullOrWhiteSpace(ToolProblem);

    public bool CanRun
    {
        get => _canRun;
        private set
        {
            if (SetProperty(ref _canRun, value))
            {
                BackupCommand.RaiseCanExecuteChanged();
                RestoreCommand.RaiseCanExecuteChanged();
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
                // A new line starts as a refusal again: a success followed by a refusal must not paint the
                // refusal green.
                StatusTone = StatusToneOf.Refused;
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
                RefreshCommand.RaiseCanExecuteChanged();
                SaveSettingsCommand.RaiseCanExecuteChanged();
                BackupCommand.RaiseCanExecuteChanged();
                RestoreCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string CountLabel => _loc.Counted(Backups.Count, "backup.copies", "backup.copiesOne");

    public void Pick() 
    {
        var chosen = PickFolder?.Invoke();
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            Folder = chosen;
        }
    }

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var result = await _gateway.GetOverviewAsync(CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = Describe(result.Error);
                return;
            }

            Apply(result.Value);
            StatusMessage = null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SaveSettingsAsync()
    {
        IsBusy = true;
        try
        {
            var result = await _gateway.SaveSettingsAsync(
                string.IsNullOrWhiteSpace(Folder) ? null : Folder.Trim(), KeepCount, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = Describe(result.Error);
                return;
            }

            Apply(result.Value);
            StatusMessage = _loc["backup.saved"];
            StatusTone = StatusToneOf.Saved;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task CreateBackupAsync()
    {
        if (string.IsNullOrWhiteSpace(Folder))
        {
            StatusMessage = _loc["backup.nofolder"];
            return;
        }

        IsBusy = true;
        StatusMessage = _loc["backup.running"];
        StatusTone = StatusToneOf.Info;
        try
        {
            var result = await _gateway.CreateBackupAsync(Folder.Trim(), CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = _loc["backup.failed"] + " " + Describe(result.Error);
                return;
            }

            StatusMessage = _loc["backup.done"] + " " + result.Value.FileName;
            StatusTone = StatusToneOf.Saved;
            await ReloadQuietlyAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RestoreAsync()
    {
        if (Selected is null)
        {
            StatusMessage = _loc["backup.selectFirst"];
            return;
        }

        IsBusy = true;
        try
        {
            var preview = await _gateway.PreviewRestoreAsync(Selected.FileName, CancellationToken.None);
            if (!preview.IsSuccess || preview.Value is null)
            {
                StatusMessage = Describe(preview.Error);
                return;
            }

            if (ConfirmRestore is null || !ConfirmRestore(preview.Value))
            {
                StatusMessage = _loc["backup.restoreCancelled"];
                StatusTone = StatusToneOf.Info;
                return;
            }

            StatusMessage = _loc["backup.restoring"];
            StatusTone = StatusToneOf.Info;
            var result = await _gateway.RestoreAsync(Selected.FileName, CancellationToken.None);
            if (!result.IsSuccess || result.Value is null)
            {
                StatusMessage = _loc["backup.restoreFailed"] + " " + Describe(result.Error);
                return;
            }

            StatusMessage = _loc["backup.restored"] + " " + result.Value.FileName;
            StatusTone = StatusToneOf.Saved;
            await ReloadQuietlyAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The sentence the confirmation shows: what is replaced, where, and from when.</summary>
    public string DescribeRestore(RestorePreviewDto preview)
    {
        var lines = new List<string>
        {
            _loc["backup.confirm.intro"],
            string.Empty,
            _loc["backup.confirm.database"] + ": " + preview.Database + " (" + preview.Server + ")",
            _loc["backup.confirm.source"] + ": " + preview.FileName + " — " +
            preview.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
            string.Empty,
            _loc["backup.confirm.overwrites"] + ":"
        };

        foreach (var table in preview.Overwrites)
        {
            lines.Add("  • " + table.Table + ": " + table.Rows);
        }

        lines.Add(string.Empty);
        lines.Add(_loc["backup.confirm.warning"]);
        return string.Join(Environment.NewLine, lines);
    }

    private async Task ReloadQuietlyAsync()
    {
        var result = await _gateway.GetOverviewAsync(CancellationToken.None);
        if (result.IsSuccess && result.Value is not null)
        {
            Apply(result.Value);
        }
    }

    private void Apply(BackupOverviewDto overview)
    {
        Folder = overview.Folder ?? string.Empty;
        KeepCount = overview.KeepCount;
        Database = overview.Database;
        Server = overview.Server;
        CanRun = overview.CanRun;
        ToolProblem = overview.CanRun ? string.Empty : overview.ToolProblem ?? _loc["backup.toolsMissing"];
        IsStale = overview.IsStale;

        Backups.Clear();
        foreach (var backup in overview.Backups)
        {
            Backups.Add(backup);
        }

        Selected = Backups.FirstOrDefault();

        LastBackupLabel = overview.LastBackup is null
            ? _loc["backup.none"]
            : overview.LastBackup.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        LastBackupSizeLabel = overview.LastBackup is null
            ? "-"
            : overview.LastBackup.SizeBytes < 1024 * 1024
                ? (overview.LastBackup.SizeBytes / 1024.0).ToString("0.0") + " KB"
                : (overview.LastBackup.SizeBytes / (1024.0 * 1024)).ToString("0.0") + " MB";

        StaleWarning = overview.IsStale ? _loc["backup.stale"] : string.Empty;

        OnPropertyChanged(nameof(CountLabel));
    }

    private string Describe(ApiErrorBody? error)
    {
        if (error is null)
        {
            return _loc["backup.failed"];
        }

        return _loc.IsArabic && !string.IsNullOrWhiteSpace(error.MessageAr)
            ? error.MessageAr!
            : error.Message ?? _loc["backup.failed"];
    }
}
