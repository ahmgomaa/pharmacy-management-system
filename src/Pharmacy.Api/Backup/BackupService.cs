using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pharmacy.Application.Abstractions;
using Pharmacy.Contracts.V1.Backup;
using Pharmacy.Domain.Rules;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Api.Backup;

/// <summary>A backup or restore that cannot go ahead, with the message the screen shows.</summary>
public sealed class BackupException(string code, string message, int statusCode = StatusCodes.Status400BadRequest)
    : Exception(message)
{
    public string Code { get; } = code;

    public int StatusCode { get; } = statusCode;
}

/// <summary>
/// Local backup and restore over the pharmacy's own PostgreSQL database.
///
/// A backup is a custom-format <c>pg_dump</c> written into the folder the pharmacy chose, named with the
/// date and time it was taken, with a small manifest beside it that records the database, the size and the
/// SHA-256 of the dump. A restore only accepts a dump that carries that manifest, whose hash still matches
/// and whose table of contents names this application's own schema, and it runs as one transaction so a
/// failed restore leaves the database exactly as it was.
///
/// Nothing leaves the machine: <c>pg_dump</c> and <c>pg_restore</c> talk to the local server over the
/// same connection string the API already uses.
/// </summary>
public sealed class BackupService(
    IConfiguration configuration,
    PmsDbContext db,
    IAuditWriter auditWriter,
    IClock clock,
    ILogger<BackupService> logger)
{
    /// <summary>One backup or restore at a time: a second dump of the same database adds nothing.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Settings row that holds the folder and the number of copies to keep.</summary>
    private const string SettingsKey = "system.backup";

    /// <summary>The tables the confirmation sentence counts, in the order it lists them.</summary>
    private static readonly string[] PreviewTables =
    [
        "medicines", "batches", "stock_balances", "sales", "sale_items", "customers", "users", "audit_logs"
    ];

    /// <summary>A dump of ours always carries this table; anything else is not one of our backups.</summary>
    private const string MarkerTable = "TABLE public system_settings";

    private static readonly JsonSerializerOptions ManifestJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<BackupOverviewDto> GetOverviewAsync(CancellationToken cancellationToken)
    {
        var settings = await LoadSettingsAsync(cancellationToken);
        var target = ReadDatabaseTarget();
        var tools = ResolveTools();
        IReadOnlyList<BackupFileDto> backups = settings.Folder is null
            ? Array.Empty<BackupFileDto>()
            : await ListBackupsAsync(settings.Folder, cancellationToken);

        var last = backups.FirstOrDefault();
        var hours = last is null ? double.MaxValue : (clock.UtcNow - last.CreatedAt.ToUniversalTime()).TotalHours;

        return new BackupOverviewDto(
            settings.Folder,
            settings.KeepCount,
            target.Database,
            target.Display,
            last,
            last is null || hours > 24,
            last is null ? -1 : Math.Round(hours, 1),
            backups,
            tools.PgDump is not null && tools.PgRestore is not null,
            tools.Problem);
    }

    public async Task<BackupSettingsDto> SaveSettingsAsync(string? folder, int keepCount, CancellationToken cancellationToken)
    {
        var cleaned = string.IsNullOrWhiteSpace(folder) ? null : Path.GetFullPath(folder.Trim());
        if (cleaned is not null)
        {
            try
            {
                Directory.CreateDirectory(cleaned);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new BackupException("BACKUP_FOLDER_UNUSABLE", $"The folder '{cleaned}' cannot be used: {ex.Message}");
            }
        }

        var clamped = BackupFilePolicy.ClampKeepCount(keepCount);
        await WriteSettingsAsync(new BackupSettings(cleaned, clamped), cancellationToken);
        return new BackupSettingsDto(cleaned, clamped);
    }

    public async Task<BackupResultDto> CreateBackupAsync(string? folder, CancellationToken cancellationToken)
    {
        var settings = await LoadSettingsAsync(cancellationToken);
        var target = settings.Folder;
        if (!string.IsNullOrWhiteSpace(folder))
        {
            target = Path.GetFullPath(folder.Trim());
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            throw new BackupException("BACKUP_FOLDER_MISSING", "Choose a backup folder first.");
        }

        var tools = ResolveTools();
        if (tools.PgDump is null)
        {
            throw new BackupException("PG_DUMP_MISSING", tools.Problem ?? "pg_dump was not found on this machine.",
                StatusCodes.Status503ServiceUnavailable);
        }

        Directory.CreateDirectory(target);

        await Gate.WaitAsync(cancellationToken);
        try
        {
            // The pharmacy reads the name, so it is written in the machine's own time; the offset travels
            // with the value into the manifest, and the name itself no longer depends on where it runs.
            var createdAt = clock.UtcNow.ToLocalTime();
            var fileName = BackupFilePolicy.DumpFileName(createdAt);
            var dumpPath = Path.Combine(target, fileName);

            // Never overwrite an existing dump: two backups inside one second get a numeric suffix.
            var suffix = 1;
            while (File.Exists(dumpPath))
            {
                fileName = Path.GetFileNameWithoutExtension(BackupFilePolicy.DumpFileName(createdAt)) + "-" + suffix + BackupFilePolicy.DumpExtension;
                dumpPath = Path.Combine(target, fileName);
                suffix++;
            }

            var connection = ReadDatabaseTarget();
            var result = await RunAsync(
                tools.PgDump,
                [
                    "--host", connection.Host,
                    "--port", connection.Port.ToString(CultureInfo.InvariantCulture),
                    "--username", connection.Username,
                    "--dbname", connection.Database,
                    "--format", "custom",
                    "--compress", "9",
                    "--no-owner",
                    "--file", dumpPath
                ],
                connection.Password,
                TimeSpan.FromMinutes(30),
                cancellationToken);

            if (!result.Success)
            {
                SafeDelete(dumpPath);
                await WriteLogAsync("FAILED", target, fileName, null, null, result.Message, cancellationToken);
                throw new BackupException("BACKUP_FAILED", "The database dump failed: " + result.Message,
                    StatusCodes.Status500InternalServerError);
            }

            var info = new FileInfo(dumpPath);
            var sha256 = await ComputeSha256Async(dumpPath, cancellationToken);
            var manifest = new BackupManifest(
                BackupFilePolicy.AppMarker,
                BackupFilePolicy.ManifestVersion,
                BackupFilePolicy.ManifestKind,
                connection.Database,
                connection.Display,
                fileName,
                info.Length,
                sha256,
                createdAt,
                Environment.MachineName,
                result.FirstLine);

            await File.WriteAllTextAsync(
                Path.Combine(target, BackupFilePolicy.ManifestFileName(fileName)),
                JsonSerializer.Serialize(manifest, ManifestJson),
                cancellationToken);

            await WriteLogAsync("SUCCEEDED", target, fileName, info.Length, sha256, null, cancellationToken);
            await PruneAsync(target, settings.KeepCount, fileName, cancellationToken);

            await auditWriter.WriteAsync(
                "BACKUP_CREATED",
                "backup_logs",
                newValues: new { fileName, folder = target, sizeBytes = info.Length, sha256 },
                cancellationToken: cancellationToken);
            await db.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Backup {FileName} written to {Folder} ({Size} bytes)", fileName, target, info.Length);

            return new BackupResultDto(fileName, target, info.Length, createdAt, sha256);
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<RestorePreviewDto> PreviewRestoreAsync(string fileName, CancellationToken cancellationToken)
    {
        var settings = await LoadSettingsAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(settings.Folder))
        {
            throw new BackupException("BACKUP_FOLDER_MISSING", "Choose a backup folder first.");
        }

        var dumpPath = ResolveDumpPath(settings.Folder, fileName);
        var manifest = await VerifyAsync(dumpPath, cancellationToken);
        var target = ReadDatabaseTarget();

        return new RestorePreviewDto(
            Path.GetFileName(dumpPath),
            settings.Folder,
            manifest.CreatedAt,
            manifest.SizeBytes,
            target.Database,
            target.Display,
            await CountRowsAsync(cancellationToken));
    }

    public async Task<RestoreResultDto> RestoreAsync(string fileName, bool acknowledgeOverwrite, CancellationToken cancellationToken)
    {
        if (!acknowledgeOverwrite)
        {
            throw new BackupException("RESTORE_NOT_CONFIRMED",
                "A restore replaces every record in the database, so it needs the confirmation that names what will be overwritten.");
        }

        var settings = await LoadSettingsAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(settings.Folder))
        {
            throw new BackupException("BACKUP_FOLDER_MISSING", "Choose a backup folder first.");
        }

        var tools = ResolveTools();
        if (tools.PgRestore is null)
        {
            throw new BackupException("PG_RESTORE_MISSING", tools.Problem ?? "pg_restore was not found on this machine.",
                StatusCodes.Status503ServiceUnavailable);
        }

        var dumpPath = ResolveDumpPath(settings.Folder, fileName);

        await Gate.WaitAsync(cancellationToken);
        try
        {
            var manifest = await VerifyAsync(dumpPath, cancellationToken);
            var connection = ReadDatabaseTarget();

            var result = await RunAsync(
                tools.PgRestore,
                [
                    "--host", connection.Host,
                    "--port", connection.Port.ToString(CultureInfo.InvariantCulture),
                    "--username", connection.Username,
                    "--dbname", connection.Database,
                    "--clean",
                    "--if-exists",
                    "--no-owner",
                    "--no-privileges",
                    "--single-transaction",
                    "--exit-on-error",
                    dumpPath
                ],
                connection.Password,
                TimeSpan.FromMinutes(45),
                cancellationToken);

            if (!result.Success)
            {
                await WriteLogAsync("FAILED", settings.Folder, manifest.DumpFileName, manifest.SizeBytes,
                    manifest.Sha256, result.Message, cancellationToken);
                throw new BackupException("RESTORE_FAILED",
                    "The restore was rolled back, so the database is unchanged. " + result.Message,
                    StatusCodes.Status500InternalServerError);
            }

            var restoredAt = clock.UtcNow;
            await WriteLogAsync("SUCCEEDED", settings.Folder, manifest.DumpFileName, manifest.SizeBytes,
                manifest.Sha256, null, cancellationToken, backupType: "RESTORE_TEST", restoreVerifiedAt: restoredAt);

            await auditWriter.WriteAsync(
                "BACKUP_RESTORED",
                "backup_logs",
                newValues: new { fileName = manifest.DumpFileName, database = connection.Database, sha256 = manifest.Sha256 },
                cancellationToken: cancellationToken);
            await db.SaveChangesAsync(cancellationToken);

            logger.LogWarning("Database {Database} restored from {FileName}", connection.Database, manifest.DumpFileName);

            return new RestoreResultDto(manifest.DumpFileName, restoredAt, await CountRowsAsync(cancellationToken));
        }
        finally
        {
            Gate.Release();
        }
    }

    // ---------------------------------------------------------------- settings

    private sealed record BackupSettings(string? Folder, int KeepCount);

    private async Task<BackupSettings> LoadSettingsAsync(CancellationToken cancellationToken)
    {
        var fallbackFolder = configuration["Backup:Folder"];
        var fallbackKeep = int.TryParse(configuration["Backup:KeepCount"], out var parsedKeep)
            ? parsedKeep
            : BackupFilePolicy.DefaultKeepCount;

        var row = await db.SystemSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.SettingKey == SettingsKey, cancellationToken);
        if (row is null || string.IsNullOrWhiteSpace(row.SettingValueJson))
        {
            return new BackupSettings(fallbackFolder, BackupFilePolicy.ClampKeepCount(fallbackKeep));
        }

        try
        {
            using var document = JsonDocument.Parse(row.SettingValueJson);
            var root = document.RootElement;
            var folder = root.TryGetProperty("folder", out var folderElement) ? folderElement.GetString() : null;
            var keep = root.TryGetProperty("keepCount", out var keepElement) && keepElement.TryGetInt32(out var value)
                ? value
                : fallbackKeep;

            return new BackupSettings(
                string.IsNullOrWhiteSpace(folder) ? fallbackFolder : folder,
                BackupFilePolicy.ClampKeepCount(keep));
        }
        catch (JsonException)
        {
            return new BackupSettings(fallbackFolder, BackupFilePolicy.ClampKeepCount(fallbackKeep));
        }
    }

    private async Task WriteSettingsAsync(BackupSettings settings, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(new { folder = settings.Folder, keepCount = settings.KeepCount });
        var row = await db.SystemSettings.SingleOrDefaultAsync(x => x.SettingKey == SettingsKey, cancellationToken);
        if (row is null)
        {
            db.SystemSettings.Add(new Domain.Modules.Operations.SystemSetting
            {
                SettingKey = SettingsKey,
                SettingValueJson = json,
                Description = "Local database backup folder and how many copies to keep",
                UpdatedAt = clock.UtcNow
            });
        }
        else
        {
            row.SettingValueJson = json;
            row.RowVersion++;
            row.UpdatedAt = clock.UtcNow;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    // ---------------------------------------------------------------- files

    private async Task<IReadOnlyList<BackupFileDto>> ListBackupsAsync(string folder, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var entries = new List<BackupFileDto>();
        foreach (var path in Directory.EnumerateFiles(folder, BackupFilePolicy.NamePrefix + "*" + BackupFilePolicy.DumpExtension))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileName = Path.GetFileName(path);
            if (!BackupFilePolicy.IsBackupFileName(fileName))
            {
                continue;
            }

            var info = new FileInfo(path);
            var problem = await TryVerifyAsync(path, cancellationToken);
            entries.Add(new BackupFileDto(
                fileName,
                BackupFilePolicy.TryParseCreatedAt(fileName, out var createdAt) ? createdAt : info.LastWriteTimeUtc,
                info.Length,
                problem is null,
                problem));
        }

        return entries.OrderByDescending(x => x.CreatedAt).ToList();
    }

    /// <summary>The message that says why a dump is not one of ours, or null when it is.</summary>
    private async Task<string?> TryVerifyAsync(string dumpPath, CancellationToken cancellationToken)
    {
        try
        {
            await VerifyAsync(dumpPath, cancellationToken);
            return null;
        }
        catch (BackupException ex)
        {
            return ex.Message;
        }
    }

    private async Task<BackupManifest> VerifyAsync(string dumpPath, CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(dumpPath);
        if (!BackupFilePolicy.IsBackupFileName(fileName))
        {
            throw new BackupException("NOT_OUR_BACKUP", $"'{fileName}' is not a backup of this application.");
        }

        if (!File.Exists(dumpPath))
        {
            throw new BackupException("BACKUP_NOT_FOUND", $"'{fileName}' is not in the backup folder.", StatusCodes.Status404NotFound);
        }

        var manifestPath = Path.Combine(Path.GetDirectoryName(dumpPath)!, BackupFilePolicy.ManifestFileName(fileName));
        if (!File.Exists(manifestPath))
        {
            throw new BackupException("NOT_OUR_BACKUP",
                $"'{fileName}' has no manifest beside it, so it was not written by this application's backup.");
        }

        BackupManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<BackupManifest>(await File.ReadAllTextAsync(manifestPath, cancellationToken), ManifestJson);
        }
        catch (JsonException)
        {
            throw new BackupException("NOT_OUR_BACKUP", $"The manifest beside '{fileName}' cannot be read.");
        }

        if (manifest is null ||
            !string.Equals(manifest.App, BackupFilePolicy.AppMarker, StringComparison.Ordinal) ||
            !string.Equals(manifest.Kind, BackupFilePolicy.ManifestKind, StringComparison.Ordinal))
        {
            throw new BackupException("NOT_OUR_BACKUP", $"'{fileName}' was not written by this application's backup.");
        }

        var info = new FileInfo(dumpPath);
        if (manifest.SizeBytes > 0 && manifest.SizeBytes != info.Length)
        {
            throw new BackupException("BACKUP_DAMAGED",
                $"'{fileName}' is {info.Length} bytes but its manifest says {manifest.SizeBytes}, so the file has changed since it was taken.");
        }

        var sha256 = await ComputeSha256Async(dumpPath, cancellationToken);
        if (!string.Equals(sha256, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new BackupException("BACKUP_DAMAGED",
                $"'{fileName}' does not match the checksum in its manifest, so it is damaged and will not be restored.");
        }

        var tools = ResolveTools();
        if (tools.PgRestore is null)
        {
            throw new BackupException("PG_RESTORE_MISSING", tools.Problem ?? "pg_restore was not found on this machine.",
                StatusCodes.Status503ServiceUnavailable);
        }

        var list = await RunAsync(tools.PgRestore, ["--list", dumpPath], null, TimeSpan.FromMinutes(2), cancellationToken);
        if (!list.Success)
        {
            throw new BackupException("BACKUP_DAMAGED", $"'{fileName}' cannot be read as a database dump: {list.Message}");
        }

        if (!list.Output.Contains(MarkerTable, StringComparison.Ordinal))
        {
            throw new BackupException("NOT_OUR_BACKUP",
                $"'{fileName}' does not contain this application's tables, so it is not one of its backups.");
        }

        return manifest with { DumpFileName = fileName };
    }

    private static string ResolveDumpPath(string folder, string fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty);
        if (!BackupFilePolicy.IsBackupFileName(name))
        {
            throw new BackupException("NOT_OUR_BACKUP", $"'{fileName}' is not a backup of this application.");
        }

        return Path.Combine(Path.GetFullPath(folder), name);
    }

    private async Task PruneAsync(string folder, int keepCount, string keepFileName, CancellationToken cancellationToken)
    {
        var entries = Directory.EnumerateFiles(folder, BackupFilePolicy.NamePrefix + "*" + BackupFilePolicy.DumpExtension)
            .Select(path => Path.GetFileName(path))
            .Where(BackupFilePolicy.IsBackupFileName)
            .Select(name => new BackupFileEntry(
                name,
                BackupFilePolicy.TryParseCreatedAt(name, out var createdAt) ? createdAt : DateTimeOffset.MinValue,
                new FileInfo(Path.Combine(folder, name)).Length))
            .ToList();

        foreach (var expired in BackupFilePolicy.SelectExpired(entries, keepCount, keepFileName))
        {
            SafeDelete(Path.Combine(folder, expired.FileName));
            SafeDelete(Path.Combine(folder, BackupFilePolicy.ManifestFileName(expired.FileName)));
        }

        await Task.CompletedTask;
    }

    private static void SafeDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // A file another process holds stays until the next run; the folder is still usable.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    // ---------------------------------------------------------------- database

    private sealed record DatabaseTarget(string Host, int Port, string Database, string Username, string? Password)
    {
        public string Display => Host + ":" + Port.ToString(CultureInfo.InvariantCulture) + " / " + Database;
    }

    private DatabaseTarget ReadDatabaseTarget()
    {
        var raw = configuration.GetConnectionString("Pms")
                  ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";
        var builder = new DbConnectionStringBuilder { ConnectionString = raw };

        string Read(params string[] keys)
        {
            foreach (var key in keys)
            {
                if (builder.TryGetValue(key, out var value) && value is string text && !string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }
            }

            return string.Empty;
        }

        var host = Read("Host", "Server");
        var port = int.TryParse(Read("Port"), out var parsedPort) ? parsedPort : 5432;
        var database = Read("Database", "Initial Catalog");
        var username = Read("Username", "User ID", "UserId", "UID");
        var password = Read("Password", "PWD");

        return new DatabaseTarget(
            string.IsNullOrWhiteSpace(host) ? "localhost" : host,
            port,
            string.IsNullOrWhiteSpace(database) ? "pms" : database,
            string.IsNullOrWhiteSpace(username) ? "postgres" : username,
            string.IsNullOrWhiteSpace(password) ? null : password);
    }

    private async Task<IReadOnlyList<TableCountDto>> CountRowsAsync(CancellationToken cancellationToken)
    {
        // The table names come from the constant above, never from a request.
        var sql = new StringBuilder();
        for (var i = 0; i < PreviewTables.Length; i++)
        {
            if (i > 0)
            {
                sql.Append(" union all ");
            }

            sql.Append("select '").Append(PreviewTables[i]).Append("', count(*)::bigint from ").Append(PreviewTables[i]);
        }

        var counts = new List<TableCountDto>(PreviewTables.Length);
        try
        {
            var connection = db.Database.GetDbConnection();
            if (connection.State != ConnectionState.Open)
            {
                await connection.OpenAsync(cancellationToken);
            }

            using var command = connection.CreateCommand();
            command.CommandText = sql.ToString();
            using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                counts.Add(new TableCountDto(reader.GetString(0), reader.GetInt64(1)));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The row counts for the backup screen could not be read");
            return Array.Empty<TableCountDto>();
        }

        return counts;
    }

    private async Task WriteLogAsync(
        string status,
        string folder,
        string fileName,
        long? sizeBytes,
        string? sha256,
        string? error,
        CancellationToken cancellationToken,
        string backupType = "FULL",
        DateTimeOffset? restoreVerifiedAt = null)
    {
        try
        {
            var location = Path.Combine(folder, fileName);
            await db.Database.ExecuteSqlRawAsync(
                "insert into backup_logs (id, backup_type, backup_location, backup_size, checksum_sha256, restore_verified_at, status, error_message, created_at) " +
                "values ({0}, {1}, {2}, {3}, {4}, {5}, {6}, {7}, {8})",
                [
                    Guid.NewGuid(),
                    backupType,
                    location,
                    sizeBytes.HasValue ? (object)sizeBytes.Value : DBNull.Value,
                    sha256 is null ? DBNull.Value : sha256,
                    restoreVerifiedAt.HasValue ? (object)restoreVerifiedAt.Value : DBNull.Value,
                    status,
                    error is null ? DBNull.Value : Trim(error, 2000),
                    clock.UtcNow
                ],
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The log row is bookkeeping; a failure to write it must not hide the backup itself.
            logger.LogWarning(ex, "The backup log row for {FileName} could not be written", fileName);
        }
    }

    // ---------------------------------------------------------------- processes

    private sealed record ToolPaths(string? PgDump, string? PgRestore, string? Problem);

    private sealed record ProcessResult(bool Success, string Output, string Error)
    {
        public string FirstLine => Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? string.Empty;

        public string Message => Trim(string.IsNullOrWhiteSpace(Error) ? Output : Error, 600).Trim();
    }

    private static string Trim(string value, int length) =>
        value.Length <= length ? value : value[..length] + "…";

    private ToolPaths ResolveTools()
    {
        var configuredDump = configuration["Backup:PgDumpPath"];
        var configuredRestore = configuration["Backup:PgRestorePath"];
        var pgDump = LocateTool(configuredDump, "pg_dump");
        var pgRestore = LocateTool(configuredRestore, "pg_restore");

        if (pgDump is not null && pgRestore is not null)
        {
            return new ToolPaths(pgDump, pgRestore, null);
        }

        var missing = new List<string>();
        if (pgDump is null)
        {
            missing.Add("pg_dump");
        }

        if (pgRestore is null)
        {
            missing.Add("pg_restore");
        }

        return new ToolPaths(
            pgDump,
            pgRestore,
            $"{string.Join(" and ", missing)} could not be found. Install the PostgreSQL client tools and add their bin folder to PATH, " +
            "or set Backup:PgDumpPath and Backup:PgRestorePath in the API configuration.");
    }

    private static string? LocateTool(string? configured, string executable)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (File.Exists(configured))
            {
                return configured;
            }

            if (!configured.Contains(Path.DirectorySeparatorChar) && !configured.Contains('/'))
            {
                var fromPath = FindOnPath(configured);
                if (fromPath is not null)
                {
                    return fromPath;
                }
            }

            return null;
        }

        var onPath = FindOnPath(executable);
        if (onPath is not null)
        {
            return onPath;
        }

        // A default Windows installer puts the tools here and does not touch PATH.
        foreach (var root in new[] { @"C:\Program Files\PostgreSQL", @"C:\Program Files (x86)\PostgreSQL" })
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            var candidate = Directory.EnumerateDirectories(root)
                .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path => Path.Combine(path, "bin", executable + ".exe"))
                .FirstOrDefault(File.Exists);

            if (candidate is not null)
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? FindOnPath(string executable)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var names = OperatingSystem.IsWindows()
            ? new[] { executable + ".exe", executable }
            : new[] { executable };

        foreach (var folder in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                try
                {
                    var candidate = Path.Combine(folder.Trim(), name);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                }
            }
        }

        return null;
    }

    private static async Task<ProcessResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        string? password,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (!string.IsNullOrEmpty(password))
        {
            // Never on the command line, where any user on the machine could read it.
            startInfo.Environment["PGPASSWORD"] = password;
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            return new ProcessResult(false, string.Empty, $"{Path.GetFileName(executable)} could not be started: {ex.Message}");
        }

        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);

        try
        {
            await process.WaitForExitAsync(timeoutSource.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new ProcessResult(false, string.Empty,
                $"{Path.GetFileName(executable)} did not finish within {timeout.TotalMinutes:0} minutes and was stopped.");
        }

        return new ProcessResult(process.ExitCode == 0, await output, await error);
    }
}

/// <summary>The small file written beside every dump, so a foreign file cannot pass as a backup.</summary>
public sealed record BackupManifest(
    string App,
    int Version,
    string Kind,
    string Database,
    string Server,
    string DumpFileName,
    long SizeBytes,
    string Sha256,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    string? PgDumpVersion);
