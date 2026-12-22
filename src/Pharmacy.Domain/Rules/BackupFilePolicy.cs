using System.Globalization;

namespace Pharmacy.Domain.Rules;

/// <summary>
/// The rules for the database dumps the application writes: what a backup file is called, how its
/// timestamp is read back, which file is a backup of this application rather than something else,
/// and which files fall outside the number of copies the pharmacy chose to keep.
/// Pure logic, so it is covered by unit tests without a database or a PostgreSQL installation.
/// </summary>
public static class BackupFilePolicy
{
    /// <summary>Written into every manifest, so a dump from another application is refused.</summary>
    public const string AppMarker = "pharmacy-management-system";

    public const string ManifestKind = "database-backup";

    public const int ManifestVersion = 1;

    public const string NamePrefix = "pms-backup-";

    public const string DumpExtension = ".dump";

    public const string ManifestExtension = ".manifest.json";

    /// <summary>Date and time in the name. Colons are illegal in a Windows path, so the time uses dashes.</summary>
    private const string TimestampFormat = "yyyy-MM-dd_HH-mm-ss";

    public const int MinKeepCount = 1;

    public const int MaxKeepCount = 500;

    public const int DefaultKeepCount = 10;

    /// <summary>
    /// The name carries the time in the offset it is given, never the machine's own zone: the caller
    /// hands in the pharmacy's local time, so the same moment names the same file on any machine.
    /// </summary>
    public static string BuildBaseName(DateTimeOffset createdAt) =>
        NamePrefix + createdAt.ToString(TimestampFormat, CultureInfo.InvariantCulture);

    public static string DumpFileName(DateTimeOffset createdAt) => BuildBaseName(createdAt) + DumpExtension;

    public static string ManifestFileName(string dumpFileName)
    {
        var stem = dumpFileName.EndsWith(DumpExtension, StringComparison.OrdinalIgnoreCase)
            ? dumpFileName[..^DumpExtension.Length]
            : dumpFileName;
        return stem + ManifestExtension;
    }

    public static bool IsBackupFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        if (fileName.IndexOfAny(['/', '\\', ':']) >= 0)
        {
            return false;
        }

        return TryParseCreatedAt(fileName, out _);
    }

    public static bool TryParseCreatedAt(string fileName, out DateTimeOffset createdAt)
    {
        createdAt = default;
        if (string.IsNullOrWhiteSpace(fileName) ||
            !fileName.EndsWith(DumpExtension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var stem = fileName[..^DumpExtension.Length];
        if (!stem.StartsWith(NamePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var stamp = stem[NamePrefix.Length..];
        if (!DateTime.TryParseExact(stamp, TimestampFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal, out var parsed))
        {
            return false;
        }

        createdAt = new DateTimeOffset(parsed);
        return true;
    }

    public static int ClampKeepCount(int keepCount) =>
        Math.Clamp(keepCount, MinKeepCount, MaxKeepCount);

    /// <summary>
    /// The backups to delete so that at most <paramref name="keepCount"/> stay on disk. The newest
    /// copies are kept, and <paramref name="protectedFileName"/> is never in the answer, so a fresh
    /// backup cannot delete itself when the folder already held its quota.
    /// </summary>
    public static IReadOnlyList<BackupFileEntry> SelectExpired(
        IEnumerable<BackupFileEntry> entries,
        int keepCount,
        string? protectedFileName = null)
    {
        var keep = ClampKeepCount(keepCount);
        var ordered = entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.FileName))
            .OrderByDescending(entry => entry.CreatedAt)
            .ThenByDescending(entry => entry.FileName, StringComparer.Ordinal)
            .ToList();

        var survivors = new List<BackupFileEntry>(keep);
        foreach (var entry in ordered)
        {
            if (survivors.Count < keep ||
                (protectedFileName is not null &&
                 string.Equals(entry.FileName, protectedFileName, StringComparison.OrdinalIgnoreCase)))
            {
                survivors.Add(entry);
            }
        }

        return ordered.Except(survivors).ToList();
    }
}

/// <summary>One dump on disk: its name, when it was taken and how big it is.</summary>
public sealed record BackupFileEntry(string FileName, DateTimeOffset CreatedAt, long SizeBytes);
