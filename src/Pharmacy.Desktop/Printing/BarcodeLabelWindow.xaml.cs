using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Labels;

namespace Pharmacy.Desktop.Printing;

/// <summary>
/// The label preview: the queue on the right, the label itself on the left at a readable size, and one
/// Print button. The preview is drawn by the same code that draws the paper.
/// </summary>
public partial class BarcodeLabelWindow : Window
{
    /// <summary>Turned off by the screenshot harness so a headless run never opens a print dialog.</summary>
    public static bool PrintingEnabled { get; set; } = true;

    public BarcodeLabelWindow(LabelPrintViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private LabelPrintViewModel? ViewModel => DataContext as LabelPrintViewModel;

    private void OnPrintClick(object sender, RoutedEventArgs e)
    {
        if (!PrintingEnabled || ViewModel is not { } viewModel)
        {
            return;
        }

        var copies = viewModel.Copies();
        if (copies.Count == 0)
        {
            return;
        }

        try
        {
            var dialog = new PrintDialog();
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var document = BarcodeLabelDocument.Build(copies, viewModel.Spec);
            dialog.PrintDocument(document.DocumentPaginator, viewModel.Title);
        }
        catch (Exception)
        {
            // No printer on this machine: the queue stays on screen and nothing is lost.
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
