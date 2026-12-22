using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Patients;

namespace Pharmacy.Desktop.Views;

public partial class ControlledReportView : UserControl
{
    /// <summary>The screenshot run renders the windows without a printer.</summary>
    public static bool PrintingEnabled { get; set; } = true;

    public ControlledReportView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is ControlledReportViewModel viewModel && viewModel.Entries.Count == 0)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private ControlledReportViewModel? ViewModel => DataContext as ControlledReportViewModel;

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.F5:
                e.Handled = true;
                await viewModel.LoadAsync();
                break;
            case Key.F9:
                e.Handled = true;
                Print(viewModel);
                break;
        }
    }

    private void OnPrintClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            Print(viewModel);
        }
    }

    private void Print(ControlledReportViewModel viewModel)
    {
        if (!PrintingEnabled || viewModel.Entries.Count == 0)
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

            var document = new FlowDocument
            {
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                PagePadding = new Thickness(24),
                ColumnWidth = double.PositiveInfinity
            };
            document.Blocks.Add(new Paragraph(new Run(viewModel.BuildPrintText())));
            document.PageWidth = dialog.PrintableAreaWidth;
            document.PageHeight = dialog.PrintableAreaHeight;

            dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator,
                Loc.Instance["report.controlled.title"]);
        }
        catch (Exception)
        {
            // No printer on this machine: the report stays on screen.
        }
    }
}
