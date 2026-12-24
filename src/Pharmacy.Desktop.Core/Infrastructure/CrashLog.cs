using System.Text;

namespace Pharmacy.Desktop.Core.Infrastructure;

/// <summary>
/// Where a crash is written down. A program that closes silently when it signs in gives the person nothing to
/// send and leaves nothing to read afterwards, so every unhandled exception lands in a file named by the moment
/// it happened, in a folder they can open.
/// </summary>
public static class CrashLog
{
    /// <summary>The folder the program keeps its logs in, under the user's local application data.</summary>
    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PharmacyManagementSystem", "logs");

    /// <summary>
    /// Writes the exception - message, stack, and every inner exception - and returns the file it went to. The
    /// return value is what the message on screen points at, so a person can find it without being told a path.
    /// </summary>
    public static string Write(Exception exception, string area, DateTimeOffset? at = null)
    {
        // Down to the millisecond and with a suffix of its own: two crashes in the same second used to write the
        // same file, so the second report overwrote the first and a reader could get somebody else's crash.
        var stamp = (at ?? DateTimeOffset.Now).ToString("yyyyMMdd-HHmmss-fff");
        var text = Describe(exception, area, at ?? DateTimeOffset.Now);

        foreach (var folder in Candidates())
        {
            try
            {
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, $"crash-{stamp}-{Guid.NewGuid().ToString("N")[..6]}.log");
                File.WriteAllText(path, text, Encoding.UTF8);
                return path;
            }
            catch (Exception)
            {
                // A read-only program folder is normal on an installed machine; try the next place.
            }
        }

        return string.Empty;
    }

    /// <summary>The body of the log, kept separate so a test can read it without a disk.</summary>
    public static string Describe(Exception exception, string area, DateTimeOffset at)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"Pharmacy Management System crash report");
        builder.AppendLine($"time: {at:yyyy-MM-dd HH:mm:ss zzz}");
        builder.AppendLine($"area: {area}");
        builder.AppendLine($"machine: {Environment.MachineName}");
        builder.AppendLine($"program: {Environment.ProcessPath}");
        builder.AppendLine();

        var depth = 0;
        for (var current = exception; current is not null; current = current.InnerException, depth++)
        {
            builder.AppendLine(depth == 0 ? "exception:" : $"inner exception {depth}:");
            builder.AppendLine($"  type: {current.GetType().FullName}");
            builder.AppendLine($"  message: {current.Message}");
            builder.AppendLine("  stack:");
            builder.AppendLine(current.StackTrace ?? "  (no stack trace)");
            builder.AppendLine();
        }

        return builder.ToString();
    }

    private static IEnumerable<string> Candidates()
    {
        yield return Folder;

        var beside = Path.GetDirectoryName(Environment.ProcessPath);
        if (!string.IsNullOrWhiteSpace(beside))
        {
            yield return Path.Combine(beside, "logs");
        }

        yield return Path.Combine(Path.GetTempPath(), "PharmacyManagementSystem", "logs");
    }
}
