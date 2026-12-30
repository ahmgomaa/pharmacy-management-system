using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Pharmacy.Desktop.Core.Modules.Sales;

namespace Pharmacy.Desktop.Printing;

/// <summary>
/// The receipt on a real machine: Print opens the dialog and sends the sheet to the printer the pharmacist
/// picks. <see cref="Interactive"/> is false only in a capture, where there is nobody to answer the dialog and
/// the sheet is written into <see cref="CaptureDirectory"/> instead, so the proof reads the same text the till
/// would have printed. The file is the proof's route, never the pharmacist's.
/// </summary>
public sealed class ReceiptScreenOutput : IReceiptOutput
{
    public static bool Interactive { get; set; } = true;

    public static string CaptureDirectory { get; set; } = Path.GetTempPath();

    public Task<bool> PrintAsync(string jobName, string text, CancellationToken cancellationToken = default)
    {
        if (!Interactive)
        {
            // A .log, not a .txt: the capture's check reads every .txt beside the screens as a failed screen's
            // sidecar, and the artifact upload already carries screenshots/*.log, so the printed sheet travels
            // with the proof without a workflow change.
            var name = string.Join("-", jobName.Split(Path.GetInvalidFileNameChars())).Replace(' ', '-') + ".log";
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
            MessageBox.Show(exception.Message, "Receipt", MessageBoxButton.OK, MessageBoxImage.Warning);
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
