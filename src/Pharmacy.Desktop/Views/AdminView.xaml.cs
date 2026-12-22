using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Admin;

namespace Pharmacy.Desktop.Views;

public partial class AdminView : UserControl
{
    private const double MillimetresToDeviceIndependentUnits = 96d / 25.4d;

    public AdminView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is AdminViewModel viewModel)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private AdminViewModel? ViewModel => DataContext as AdminViewModel;

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.F2:
                e.Handled = true;
                AdminTabs.SelectedIndex = 0;
                UserSearchBox.Focus();
                UserSearchBox.SelectAll();
                break;
            case Key.F5:
                e.Handled = true;
                await viewModel.RefreshAsync();
                break;
            case Key.F9:
                e.Handled = true;
                await SaveCurrentTabAsync(viewModel);
                break;
        }
    }

    private async void OnUserSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.SearchUsersAsync();
        }
    }

    private async Task SaveCurrentTabAsync(AdminViewModel viewModel)
    {
        switch (AdminTabs.SelectedIndex)
        {
            case 2:
                await viewModel.SaveSettingAsync();
                break;
            case 3:
            case 4:
                viewModel.SaveClientSettings();
                break;
        }
    }

    /// <summary>
    /// Prints a short page through the configured printer, so the operator can see the paper width
    /// and the alignment before the first real receipt.
    /// </summary>
    private void OnTestPrintClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        if (!int.TryParse(viewModel.PaperWidthMm, out var widthMm) || widthMm is < 40 or > 120)
        {
            viewModel.SaveClientSettings();
            return;
        }

        PrintQueue? queue = null;
        if (!string.IsNullOrWhiteSpace(viewModel.PrinterName))
        {
            queue = FindQueue(viewModel.PrinterName.Trim());
            if (queue is null)
            {
                viewModel.ReportPrinterMissing();
                return;
            }
        }

        try
        {
            var dialog = new PrintDialog();
            if (queue is not null)
            {
                dialog.PrintQueue = queue;
            }

            var document = new FlowDocument
            {
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                PagePadding = new Thickness(8),
                ColumnWidth = double.PositiveInfinity,
                PageWidth = widthMm * MillimetresToDeviceIndependentUnits,
                PageHeight = 120 * MillimetresToDeviceIndependentUnits
            };

            document.Blocks.Add(new Paragraph(new Run(Loc.Instance["admin.printer.testLine"])) { Margin = new Thickness(0) });
            document.Blocks.Add(new Paragraph(new Run(DateTime.Now.ToString("yyyy-MM-dd HH:mm"))) { Margin = new Thickness(0) });
            if (queue is not null)
            {
                document.Blocks.Add(new Paragraph(new Run(queue.FullName)) { Margin = new Thickness(0) });
            }

            document.Blocks.Add(new Paragraph(new Run(new string('-', widthMm / 2))) { Margin = new Thickness(0) });

            dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, Loc.Instance["admin.printer.testLine"]);
            viewModel.ReportPrintResult(true);
        }
        catch (Exception)
        {
            viewModel.ReportPrintResult(false);
        }
    }

    private static PrintQueue? FindQueue(string printerName)
    {
        try
        {
            using var server = new LocalPrintServer();
            return server.GetPrintQueue(printerName);
        }
        catch (Exception)
        {
            // The name does not match a queue on this machine, or the spooler is not running.
            return null;
        }
    }
}
