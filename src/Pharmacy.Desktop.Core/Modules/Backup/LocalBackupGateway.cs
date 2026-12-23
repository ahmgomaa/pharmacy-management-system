using System.Security.Cryptography;
using System.Text.Json;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;

namespace Pharmacy.Desktop.Core.Modules.Backup;

/// <summary>
/// The backup screen on a copy that carries its own engine and has no server to ask: it runs the pg_dump and
/// pg_restore that sit in the program's own pgsql folder, writes the same manifest the API writes, keeps the
/// last N dumps the pharmacist chose, and says where the file went. A pharmacy's backup cannot depend on a
/// server being installed.
/// </summary>
public sealed class LocalBackupGateway(EmbeddedEngine engine) : IBackupGateway
{
    private const string ApplicationMarker = "PharmacyManagementSystem";
    private const string DatabaseName = "pms";
    private const string DumpPattern = "pms-backup-*.dump";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Where the dumps go when the pharmacist has not chosen a folder: beside the program's own data.</summary>
    private string DefaultFolder => Path.Combine(engine.Home, "backups");

    private string SettingsFile => Path.Combine(engine.Home, "backup.json");

    private string Server => $"127.0.0.1:{engine.Settings.Port}";

    public Task<ApiResult<BackupOverviewDto>> GetOverviewAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Overview());

    public Task<ApiResult<BackupOverviewDto>> SaveSettingsAsync(string? folder, int keepCount,
        CancellationToken cancellationToken)
    {
        var chosen = string.IsNullOrWhiteSpace(folder) ? DefaultFolder : folder!.Trim();
        var keep = Math.Clamp(keepCount, 1, 500);
        try
        {
            Directory.CreateDirectory(chosen);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new Settings(chosen, keep), Json));
            return Task.FromResult(Overview());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(Fail<BackupOverviewDto>(
                "The backup folder could not be used: " + exception.Message));
        }
    }

    public async Task<ApiResult<BackupResultDto>> CreateBackupAsync(string? folder,
        CancellationToken cancellationToken)
    {
        var settings = LoadSettings();
        var target = string.IsNullOrWhiteSpace(folder) ? settings.Folder : folder!.Trim();
        if (string.IsNullOrWhiteSpace(target))
        {
            target = DefaultFolder;
        }

        if (ToolProblem() is { } problem)
        {
            return Fail<BackupResultDto>(problem);
        }

        try
        {
            Directory.CreateDirectory(target);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Fail<BackupResultDto>("The backup folder could not be used: " + exception.Message);
        }

        var createdAt = DateTimeOffset.Now;
        var name = $"pms-backup-{createdAt:yyyy-MM-dd_HH-mm-ss}.dump";
        var path = Path.Combine(target, name);

        var dump = await engine.RunToolAsync(
            "pg_dump.exe",
            new[]
            {
                "-h", "127.0.0.1", "-p", engine.Settings.Port.ToString(), "-U", "postgres",
                "-Fc", "-f", path, DatabaseName
            },
            cancellationToken);

        if (dump.ExitCode != 0 || !File.Exists(path))
        {
            return Fail<BackupResultDto>("pg_dump did not write a backup: " + Trim(dump.Output));
        }

        var size = new FileInfo(path).Length;
        var sha = await Sha256Async(path, cancellationToken);
        await WriteManifestAsync(path, size, sha, createdAt, cancellationToken);

        File.WriteAllText(SettingsFile,
            JsonSerializer.Serialize(new Settings(target, Math.Clamp(settings.KeepCount, 1, 500)), Json));
        Prune(target, settings.KeepCount, name);

        return ApiResult<BackupResultDto>.Ok(
            new BackupResultDto(name, target, size, createdAt, sha), 201);
    }

    public async Task<ApiResult<RestorePreviewDto>> PreviewRestoreAsync(string fileName,
        CancellationToken cancellationToken)
    {
        var checkedFile = await CheckAsync(fileName, cancellationToken);
        if (checkedFile.Error is { } refusal)
        {
            return ApiResult<RestorePreviewDto>.Fail(refusal, 400);
        }

        var file = checkedFile.Value!;
        return ApiResult<RestorePreviewDto>.Ok(
            new RestorePreviewDto(file.Name, Path.GetDirectoryName(file.Path) ?? DefaultFolder, file.CreatedAt,
                file.SizeBytes, DatabaseName, Server, Array.Empty<TableCountDto>()),
            200);
    }

    public async Task<ApiResult<RestoreResultDto>> RestoreAsync(string fileName,
        CancellationToken cancellationToken)
    {
        var checkedFile = await CheckAsync(fileName, cancellationToken);
        if (checkedFile.Error is { } refusal)
        {
            return ApiResult<RestoreResultDto>.Fail(refusal, 400);
        }

        var file = checkedFile.Value!;

        // The restore replaces tables the program itself may still be holding open, and a restore that waits on
        // a lock the pharmacist's own screen holds never finishes. Their connections are told to go first.
        await engine.RunToolAsync("psql.exe",
            new[]
            {
                "-w", "-h", "127.0.0.1", "-p", engine.Settings.Port.ToString(), "-U", "postgres", "-d", "postgres",
                "-tAc",
                "select count(pg_terminate_backend(pid)) from pg_stat_activity where datname = 'pms' " +
                "and pid <> pg_backend_pid()"
            },
            cancellationToken);

        var restore = await engine.RunToolAsync(
            "pg_restore.exe",
            new[]
            {
                "-h", "127.0.0.1", "-p", engine.Settings.Port.ToString(), "-U", "postgres",
                "-d", DatabaseName,
                "--clean", "--if-exists", "--no-owner", "--no-privileges", "--single-transaction", "--exit-on-error",
                file.Path
            },
            cancellationToken);

        if (restore.ExitCode != 0)
        {
            return Fail<RestoreResultDto>(
                "The restore failed and the database was left as it was: " + Trim(restore.Output));
        }

        return ApiResult<RestoreResultDto>.Ok(
            new RestoreResultDto(file.Name, DateTimeOffset.Now, Array.Empty<TableCountDto>()), 200);
    }

    private ApiResult<BackupOverviewDto> Overview()
    {
        var settings = LoadSettings();
        var folder = string.IsNullOrWhiteSpace(settings.Folder) ? DefaultFolder : settings.Folder!;
        var problem = ToolProblem();
        var files = new List<BackupFileDto>();

        if (Directory.Exists(folder))
        {
            foreach (var path in Directory.GetFiles(folder, DumpPattern).OrderByDescending(Path.GetFileName))
            {
                files.Add(Describe(path));
            }
        }

        var last = files.FirstOrDefault();
        var hours = last is null ? 0 : Math.Max(0, (DateTimeOffset.Now - last.CreatedAt).TotalHours);
        var stale = last is null || hours > 24;

        return ApiResult<BackupOverviewDto>.Ok(
            new BackupOverviewDto(folder, Math.Clamp(settings.KeepCount, 1, 500), DatabaseName, Server, last, stale,
                hours, files, problem is null, problem),
            200);
    }

    private BackupFileDto Describe(string path)
    {
        var info = new FileInfo(path);
        var manifestPath = path + ".manifest.json";
        if (!File.Exists(manifestPath))
        {
            return new BackupFileDto(info.Name, info.LastWriteTime, info.Length, false, "no manifest beside it");
        }

        try
        {
            var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestPath), Json);
            if (manifest is null || manifest.Application != ApplicationMarker)
            {
                return new BackupFileDto(info.Name, info.LastWriteTime, info.Length, false, "not this program's backup");
            }

            if (manifest.SizeBytes != info.Length)
            {
                return new BackupFileDto(info.Name, info.LastWriteTime, info.Length, false, "its size changed");
            }

            var sha = Sha256(path);
            return manifest.Sha256.Equals(sha, StringComparison.OrdinalIgnoreCase)
                ? new BackupFileDto(info.Name, manifest.CreatedAt, info.Length, true, null)
                : new BackupFileDto(info.Name, manifest.CreatedAt, info.Length, false, "its checksum does not match");
        }
        catch (JsonException)
        {
            return new BackupFileDto(info.Name, info.LastWriteTime, info.Length, false, "its manifest cannot be read");
        }
        catch (IOException exception)
        {
            return new BackupFileDto(info.Name, info.LastWriteTime, info.Length, false, exception.Message);
        }
    }

    private async Task<ApiResult<CheckedFile>> CheckAsync(string fileName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains("..") || fileName.Contains('/') ||
            fileName.Contains('\\'))
        {
            return Fail<CheckedFile>("That is not a backup name this program wrote.");
        }

        var settings = LoadSettings();
        var folder = string.IsNullOrWhiteSpace(settings.Folder) ? DefaultFolder : settings.Folder!;
        var path = Path.Combine(folder, fileName);
        if (!File.Exists(path))
        {
            return Fail<CheckedFile>("That backup is no longer in the folder.");
        }

        var described = Describe(path);
        if (!described.Verified)
        {
            return Fail<CheckedFile>("That backup cannot be restored: " + (described.Problem ?? "it did not verify"));
        }

        var listing = await engine.RunToolAsync("pg_restore.exe", new[] { "--list", path }, cancellationToken);
        if (listing.ExitCode != 0 || !listing.Output.Contains("system_settings", StringComparison.OrdinalIgnoreCase))
        {
            return Fail<CheckedFile>("That file is not a backup of this program's database.");
        }

        return ApiResult<CheckedFile>.Ok(new CheckedFile(path, fileName, described.CreatedAt, described.SizeBytes),
            200);
    }

    private async Task WriteManifestAsync(string path, long size, string sha, DateTimeOffset createdAt,
        CancellationToken cancellationToken)
    {
        var manifest = new Manifest(ApplicationMarker, DatabaseName, Server, size, sha, createdAt,
            Environment.UserName);
        await File.WriteAllTextAsync(path + ".manifest.json", JsonSerializer.Serialize(manifest, Json),
            cancellationToken);
    }

    /// <summary>The oldest dumps go first, and the one just written never goes.</summary>
    private static void Prune(string folder, int keepCount, string justWritten)
    {
        var keep = Math.Clamp(keepCount, 1, 500);
        var dumps = Directory.GetFiles(folder, DumpPattern)
            .Where(path => !Path.GetFileName(path).Equals(justWritten, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(Path.GetFileName)
            .Skip(keep - 1)
            .ToList();

        foreach (var path in dumps)
        {
            try
            {
                File.Delete(path);
                if (File.Exists(path + ".manifest.json"))
                {
                    File.Delete(path + ".manifest.json");
                }
            }
            catch (IOException)
            {
                // A dump that cannot be deleted stays; the next backup tries again.
            }
        }
    }

    private string? ToolProblem()
    {
        var dump = Path.Combine(engine.PgRoot, "bin", "pg_dump.exe");
        var restore = Path.Combine(engine.PgRoot, "bin", "pg_restore.exe");
        if (!File.Exists(dump) || !File.Exists(restore))
        {
            return "The program's own pg_dump and pg_restore are missing from the pgsql folder beside it.";
        }

        return null;
    }

    private Settings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                var saved = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile), Json);
                if (saved is not null)
                {
                    return saved with { KeepCount = Math.Clamp(saved.KeepCount, 1, 500) };
                }
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            // A settings file that cannot be read falls back to the defaults rather than stopping a backup.
        }

        return new Settings(null, 10);
    }

    private static async Task<string> Sha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string Trim(string output) =>
        string.IsNullOrWhiteSpace(output) ? "no output" : output.Trim();

    private static ApiResult<T> Fail<T>(string message) =>
        ApiResult<T>.Fail(new ApiErrorBody("LOCAL_BACKUP", message, message), 400);

    private sealed record Settings(string? Folder, int KeepCount);

    private sealed record Manifest(string Application, string Database, string Server, long SizeBytes, string Sha256,
        DateTimeOffset CreatedAt, string By);

    private sealed record CheckedFile(string Path, string Name, DateTimeOffset CreatedAt, long SizeBytes);
}
