using System.Runtime.CompilerServices;

namespace Pharmacy.UnitTests;

/// <summary>
/// The status line's colour is decided by one place, and the default is a refusal - the safe direction, because
/// a message nobody classified keeps the red it always had. That default is also the trap: a screen that reports
/// a save without naming its tone shows it in the refusal colour, and nothing about the screen looks wrong until
/// somebody reads the message. These two guards walk the sources instead of trusting a sweep: a screen that
/// writes a status line has to name a tone, or say in one line that every message it writes is a refusal, and a
/// view that shows a status line has to paint it from the tone rather than from a brush of its own.
/// </summary>
public sealed class StatusToneGuardTests
{
    [Fact]
    public void Every_screen_that_writes_a_status_line_names_its_tone()
    {
        var root = RepoRoot();
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src", "Pharmacy.Desktop.Core"), "*.cs",
                     SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            if (!text.Contains("StatusMessage =", StringComparison.Ordinal))
            {
                continue;
            }

            if (text.Contains("StatusToneOf.", StringComparison.Ordinal)
                || text.Contains("status-tone: refusals only", StringComparison.Ordinal))
            {
                continue;
            }

            offenders.Add(Path.GetRelativePath(root, file));
        }

        Assert.True(offenders.Count == 0,
            "These screens write a status line and never name its tone, so their saves are drawn in the refusal " +
            "colour. Give each message StatusToneOf.Saved, Warned or Info - or, when every message the screen " +
            "writes is a refusal, say so once in the file with the comment 'status-tone: refusals only': " +
            string.Join(", ", offenders));
    }

    [Fact]
    public void Every_view_that_shows_a_status_line_paints_it_by_its_tone()
    {
        var root = RepoRoot();
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src", "Pharmacy.Desktop"), "*.xaml",
                     SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            var index = text.IndexOf("Binding StatusMessage", StringComparison.Ordinal);
            while (index >= 0)
            {
                var start = text.LastIndexOf('<', index);
                var end = text.IndexOf('>', index);
                var element = start >= 0 && end > start ? text[start..end] : string.Empty;
                if (!element.Contains("StatusToneToBrush", StringComparison.Ordinal))
                {
                    offenders.Add(Path.GetRelativePath(root, file) + " (element at " + index + ")");
                }

                index = text.IndexOf("Binding StatusMessage", index + 1, StringComparison.Ordinal);
            }
        }

        Assert.True(offenders.Count == 0,
            "These views show a status line with a brush of their own, so the tone the screen set is ignored. " +
            "Bind Foreground through {StaticResource StatusToneToBrush}: " + string.Join(", ", offenders));
    }

    /// <summary>
    /// The repository root, found from this file's own path. A test that reads sources has to know where they
    /// are, and the compiled test does not carry that; the caller-file attribute bakes it in at compile time.
    /// </summary>
    private static string RepoRoot([CallerFilePath] string thisFile = "")
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(thisFile)!);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "Pharmacy.Desktop.Core")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("The repository root was not found above " + thisFile + ".");
    }
}
