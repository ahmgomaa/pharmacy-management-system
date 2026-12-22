namespace Pharmacy.Contracts.V1.Backup;

/// <summary>Where the backups go and how many of them the pharmacy keeps.</summary>
public sealed record BackupSettingsDto(string? Folder, int KeepCount);

/// <summary>One dump on disk, as the screen lists it.</summary>
public sealed record BackupFileDto(
    string FileName,
    DateTimeOffset CreatedAt,
    long SizeBytes,
    bool Verified,
    string? Problem);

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

/// <summary>Ask for a new dump. An empty folder falls back to the saved one.</summary>
public sealed record CreateBackupRequest(string? Folder);

public sealed record BackupResultDto(
    string FileName,
    string Folder,
    long SizeBytes,
    DateTimeOffset CreatedAt,
    string Sha256);

/// <summary>How many rows a table holds now, for the sentence that names what a restore replaces.</summary>
public sealed record TableCountDto(string Table, long Rows);

/// <summary>What a restore would overwrite, shown before anything is touched.</summary>
public sealed record RestorePreviewDto(
    string FileName,
    string Folder,
    DateTimeOffset CreatedAt,
    long SizeBytes,
    string Database,
    string Server,
    IReadOnlyList<TableCountDto> Overwrites);

/// <summary>
/// Restore one of our own dumps. <paramref name="AcknowledgeOverwrite"/> is the user's confirmation
/// that the database named in the preview is replaced; without it the server refuses.
/// </summary>
public sealed record RestoreRequest(string FileName, bool AcknowledgeOverwrite);

public sealed record RestoreResultDto(
    string FileName,
    DateTimeOffset RestoredAt,
    IReadOnlyList<TableCountDto> After);
