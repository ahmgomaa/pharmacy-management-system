namespace Pharmacy.Desktop.Core.Modules.DayClose;

/// <summary>
/// A day-close sheet that lands on disk: the export is the CSV, and the print is the same sheet as a text file
/// in the same folder. It is what a terminal with no printer driver can still hand over, and it is what the
/// proof photographs - a print that claims to have happened has a file with a timestamp beside it.
/// </summary>
public sealed class FileDayCloseOutput(string directory) : IDayCloseOutput
{
    public string Directory { get; } = directory;

    public async Task<bool> ExportAsync(string fileName, string csv, CancellationToken cancellationToken)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            await File.WriteAllTextAsync(Path.Combine(Directory, fileName), csv, cancellationToken);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> PrintAsync(string jobName, string text, CancellationToken cancellationToken)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var name = string.Join("-", jobName.Split(Path.GetInvalidFileNameChars())).Replace(' ', '-') + ".txt";
            await File.WriteAllTextAsync(Path.Combine(Directory, name), text, cancellationToken);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
