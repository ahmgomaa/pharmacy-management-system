using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Backup;

/// <summary>Where the backups go and how many of them the pharmacy keeps.</summary>
public sealed record BackupSettingsDto(string? Folder, int KeepCount);

/// <summary>One dump on disk, as the backup screen lists it.</summary>
public sealed record BackupFileDto(string FileName, DateTimeOffset CreatedAt, long SizeBytes, bool Verified, string? Problem)
{
    public string CreatedLabel => CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public string SizeLabel => FormatSize(SizeBytes);

    public string StateLabel => Verified
        ? Pharmacy.Desktop.Core.Localization.Loc.Instance["backup.state.ok"]
        : Pharmacy.Desktop.Core.Localization.Loc.Instance["backup.state.bad"];

    internal static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => bytes + " B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.0") + " KB",
        < 1024L * 1024 * 1024 => (bytes / (1024.0 * 1024)).ToString("0.0") + " MB",
        _ => (bytes / (1024.0 * 1024 * 1024)).ToString("0.00") + " GB"
    };
}

/// <summary>Everything the backup screen needs in one call.</summary>
public sealed record BackupOverviewDto(
    string? Folder,
    int KeepCount,
    string Database,
    string Server,
    BackupFileDto? LastBackup,
    bool IsStale,
    double HoursSinceLastBackup,
    IReadOnlyList<BackupFileDto> Backups,
    bool CanRun,
    string? ToolProblem);

public sealed record BackupResultDto(string FileName, string Folder, long SizeBytes, DateTimeOffset CreatedAt, string Sha256);

public sealed record TableCountDto(string Table, long Rows);

public sealed record RestorePreviewDto(
    string FileName,
    string Folder,
    DateTimeOffset CreatedAt,
    long SizeBytes,
    string Database,
    string Server,
    IReadOnlyList<TableCountDto> Overwrites);

public sealed record RestoreResultDto(string FileName, DateTimeOffset RestoredAt, IReadOnlyList<TableCountDto> After);

/// <summary>Everything the backup screen asks of the server.</summary>
public interface IBackupGateway
{
    Task<ApiResult<BackupOverviewDto>> GetOverviewAsync(CancellationToken cancellationToken);

    Task<ApiResult<BackupOverviewDto>> SaveSettingsAsync(string? folder, int keepCount, CancellationToken cancellationToken);

    Task<ApiResult<BackupResultDto>> CreateBackupAsync(string? folder, CancellationToken cancellationToken);

    Task<ApiResult<RestorePreviewDto>> PreviewRestoreAsync(string fileName, CancellationToken cancellationToken);

    Task<ApiResult<RestoreResultDto>> RestoreAsync(string fileName, CancellationToken cancellationToken);
}
