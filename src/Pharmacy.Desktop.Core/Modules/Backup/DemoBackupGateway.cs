using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Backup;

/// <summary>
/// The in-memory backup folder used when the application was not given a server address, so the screen is
/// usable and screenshot-able without one. It keeps the same shapes as the API: a folder that already holds
/// a few dumps, the newest taken this morning, and a restore preview that names the tables it would replace.
/// </summary>
public sealed class DemoBackupGateway : IBackupGateway
{
    private static readonly DateTimeOffset Newest =
        new(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day, 9, 12, 40, TimeSpan.Zero);

    /// <summary>Four dumps, each named after its own time, the way the real folder is.</summary>
    private readonly List<BackupFileDto> _backups = Dumps();

    private static List<BackupFileDto> Dumps()
    {
        var taken = new[]
        {
            Newest,
            Newest.AddDays(-1).AddHours(-4).AddMinutes(-7),
            Newest.AddDays(-2).AddHours(-3).AddMinutes(-14),
            Newest.AddDays(-6).AddMinutes(-42)
        };
        var sizes = new long[] { 41_832_448, 41_795_584, 41_517_056, 39_845_888 };

        var rows = new List<BackupFileDto>(taken.Length);
        for (var i = 0; i < taken.Length; i++)
        {
            rows.Add(new BackupFileDto(
                "pms-backup-" + taken[i].ToLocalTime().ToString("yyyy-MM-dd_HH-mm-ss") + ".dump",
                taken[i], sizes[i], true, null));
        }

        return rows;
    }

    private string? _folder = @"C:\PMS\Backups";

    private int _keepCount = 10;

    public Task<ApiResult<BackupOverviewDto>> GetOverviewAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<BackupOverviewDto>.Ok(Overview(), 200));

    public Task<ApiResult<BackupOverviewDto>> SaveSettingsAsync(string? folder, int keepCount,
        CancellationToken cancellationToken)
    {
        _folder = string.IsNullOrWhiteSpace(folder) ? _folder : folder;
        _keepCount = Math.Clamp(keepCount, 1, 500);
        return Task.FromResult(ApiResult<BackupOverviewDto>.Ok(Overview(), 200));
    }

    public Task<ApiResult<BackupResultDto>> CreateBackupAsync(string? folder, CancellationToken cancellationToken)
    {
        var createdAt = DateTimeOffset.UtcNow;
        var fileName = "pms-backup-" + createdAt.ToLocalTime().ToString("yyyy-MM-dd_HH-mm-ss") + ".dump";
        _backups.Insert(0, new BackupFileDto(fileName, createdAt, 41_902_080, true, null));
        return Task.FromResult(ApiResult<BackupResultDto>.Ok(
            new BackupResultDto(fileName, _folder ?? string.Empty, 41_902_080, createdAt,
                "0f3a9c1d2b7e4a5c8d6f1e2a3b4c5d6e7f8091a2b3c4d5e6f708192a3b4c5d6e"), 200));
    }

    public Task<ApiResult<RestorePreviewDto>> PreviewRestoreAsync(string fileName, CancellationToken cancellationToken)
    {
        var backup = _backups.FirstOrDefault(x => x.FileName == fileName) ?? _backups[0];
        return Task.FromResult(ApiResult<RestorePreviewDto>.Ok(
            new RestorePreviewDto(backup.FileName, _folder ?? string.Empty, backup.CreatedAt, backup.SizeBytes,
                "pms", "localhost:5432", Tables), 200));
    }

    public Task<ApiResult<RestoreResultDto>> RestoreAsync(string fileName, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResult<RestoreResultDto>.Ok(
            new RestoreResultDto(fileName, DateTimeOffset.UtcNow, Tables), 200));

    private static readonly IReadOnlyList<TableCountDto> Tables =
    [
        new("medicines", 1_284),
        new("batches", 3_910),
        new("stock_balances", 3_902),
        new("sales", 12_477),
        new("sale_items", 41_238),
        new("customers", 862),
        new("users", 6),
        new("audit_logs", 58_104)
    ];

    private BackupOverviewDto Overview() =>
        new(_folder, _keepCount, "pms", "localhost:5432", _backups[0], false, 4.1, _backups, true, null);
}
