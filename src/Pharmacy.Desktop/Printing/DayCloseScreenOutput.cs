using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Win32;
using Pharmacy.Desktop.Core.Modules.DayClose;

namespace Pharmacy.Desktop.Printing;

/// <summary>
/// The day-close sheet on a real machine: Print opens the print dialog and sends the sheet to the printer the
/// pharmacist picks, and Export asks where to put the CSV. Both render from the same sheet the screen shows.
///
/// <see cref="Interactive"/> is false only in the capture, where there is nobody to answer a dialog: both routes
/// then write their file into <see cref="CaptureDirectory"/> so the proof can read the same rendered sheet.
/// The file is the proof's route, never the pharmacist's.
/// </summary>
public sealed class DayCloseScreenOutput : IDayCloseOutput
{
    public static bool Interactive { get; set; } = true;

    public static string CaptureDirectory { get; set; } = Path.GetTempPath();

    public Task<bool> ExportAsync(string fileName, string csv, CancellationToken cancellationToken)
    {
        if (!Interactive)
        {
            return Task.FromResult(WriteToCapture(fileName, csv));
        }

        var dialog = new SaveFileDialog
        {
            FileName = fileName,
            Filter = "CSV (*.csv)|*.csv|All files (*.*)|*.*",
            DefaultExt = ".csv",
            AddExtension = true
        };

        if (dialog.ShowDialog() != true)
        {
            return Task.FromResult(false);
        }

        try
        {
            File.WriteAllText(dialog.FileName, csv);
            return Task.FromResult(true);
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "Day close", MessageBoxButton.OK, MessageBoxImage.Warning);
            return Task.FromResult(false);
        }
    }

    public Task<bool> PrintAsync(string jobName, string text, CancellationToken cancellationToken)
    {
        if (!Interactive)
        {
            var name = string.Join("-", jobName.Split(Path.GetInvalidFileNameChars())).Replace(' ', '-') + ".txt";
            return Task.FromResult(WriteToCapture(name, text));
        }

        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true)
        {
            return Task.FromResult(false);
        }

        try
        {
            var document = new FlowDocument(new Paragraph(new Run(text)))
            {
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                PagePadding = new Thickness(40),
                ColumnWidth = double.PositiveInfinity
            };

            document.PageWidth = dialog.PrintableAreaWidth;
            document.PageHeight = dialog.PrintableAreaHeight;

            IDocumentPaginatorSource source = document;
            dialog.PrintDocument(source.DocumentPaginator, jobName);
            return Task.FromResult(true);
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "Day close", MessageBoxButton.OK, MessageBoxImage.Warning);
            return Task.FromResult(false);
        }
    }

    private static bool WriteToCapture(string fileName, string text)
    {
        try
        {
            Directory.CreateDirectory(CaptureDirectory);
            File.WriteAllText(Path.Combine(CaptureDirectory, fileName), text);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
