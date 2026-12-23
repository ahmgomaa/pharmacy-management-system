using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Pharmacy.UnitTests;

/// <summary>
/// The pharmacy's working date is Cairo's, not the machine's. A terminal whose clock is on UTC - every CI
/// runner, and any laptop a shop sets up without looking - had screens that opened on the wrong day, and the
/// capture caught one of them at midnight: a supplier payment booked at 00:00 Cairo fell outside a window the
/// screen had worked out from the machine's date, and the reload dropped the row it had just written.
///
/// So this guard walks the sources instead of trusting a sweep. A working date comes from <c>CairoTime</c>; the
/// machine's own clock is allowed only where it is genuinely the machine's - a line in the installer's log -
/// and there it has to say so with the comment <c>// clock:</c> and the reason.
/// </summary>
public sealed class WorkingDateGuardTests
{
    private static readonly Regex MachineClock = new(
        @"DateTime\.(Today|Now)\b|DateOnly\.FromDateTime\(\s*DateTime\.(Today|Now)|\.LocalDateTime\b",
        RegexOptions.Compiled);

    [Fact]
    public void A_working_date_comes_from_CairoTime_and_not_from_the_machine()
    {
        var root = RepoRoot();
        var offenders = new List<string>();

        var roots = new[]
        {
            Path.Combine(root, "src", "Pharmacy.Desktop.Core"),
            Path.Combine(root, "src", "Pharmacy.Desktop"),
            // The tests too: a test that reads the machine's date is a test that goes red on a runner whose
            // clock is a day behind Cairo, which is exactly how the dashboard test broke.
            Path.Combine(root, "tests", "Pharmacy.UnitTests")
        };

        foreach (var directory in roots)
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                // The guard's own pattern contains the words it looks for, and CairoTime is where the pharmacy's
                // clock lives.
                if (file.EndsWith("CairoTime.cs", StringComparison.Ordinal)
                    || file.EndsWith("WorkingDateGuardTests.cs", StringComparison.Ordinal))
                {
                    continue;
                }

                var lines = File.ReadAllLines(file);
                for (var index = 0; index < lines.Length; index++)
                {
                    var line = lines[index];
                    if (!MachineClock.IsMatch(line) || line.Contains("// clock:", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    offenders.Add(Path.GetRelativePath(root, file) + ":" + (index + 1) + " " + line.Trim());
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "These lines take a date or a time from the machine instead of from CairoTime, so a terminal whose " +
            "clock is not on Cairo opens on the wrong day. Use CairoTime.Today or CairoTime.Now - or, where the " +
            "machine's own clock is what is meant, say so with the comment '// clock:' and the reason: " +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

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
