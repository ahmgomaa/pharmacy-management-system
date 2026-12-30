using System.Diagnostics;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
                viewModel.SetPrinters(InstalledPrinters());
                await viewModel.LoadAsync();
            }
        };
    }

    /// <summary>Lets the screenshot harness show a tab other than the first one.</summary>
    public void ShowTab(int index)
    {
        if (index >= 0 && index < AdminTabs.Items.Count)
        {
            AdminTabs.SelectedIndex = index;
        }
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
            case 6:
                await viewModel.SaveRegisterAsync();
                break;
        }
    }

    /// <summary>The printers Windows reports, which only the desktop process can ask for.</summary>
    private static IReadOnlyList<string> InstalledPrinters()
    {
        try
        {
            using var server = new LocalPrintServer();
            return server.GetPrintQueues()
                .Select(queue => queue.FullName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception)
        {
            // No spooler, no printers, or a locked-down machine: the screen still opens, the list is empty.
            return Array.Empty<string>();
        }
    }

    private void OnRefreshPrintersClick(object sender, RoutedEventArgs e) =>
        ViewModel?.SetPrinters(InstalledPrinters());

    /// <summary>
    /// Offers the installed printers under the button that was pressed. The menu is built here rather
    /// than bound, because the list is a property of this machine and not of the view model's state.
    /// </summary>
    private void OnChoosePrinterClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel || sender is not Button button)
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };

        if (viewModel.Printers.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = Loc.Instance["admin.printer.none"], IsEnabled = false });
        }

        foreach (var printer in viewModel.Printers)
        {
            var item = new MenuItem { Header = printer };
            item.Click += (_, _) => viewModel.LabelPrinterName = printer;
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        var clear = new MenuItem { Header = Loc.Instance["admin.printer.none"] };
        clear.Click += (_, _) => viewModel.LabelPrinterName = string.Empty;
        menu.Items.Add(clear);

        menu.IsOpen = true;
    }

    /// <summary>
    /// Prints one sample label on the chosen queue, sized to the roll the operator set, so the
    /// alignment can be seen before the first real barcode label.
    /// </summary>
    private void OnTestPrintClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var printerName = viewModel.LabelPrinterName;
        if (string.IsNullOrWhiteSpace(printerName))
        {
            viewModel.ReportPrinterMissing();
            return;
        }

        var queue = FindQueue(printerName.Trim());
        if (queue is null)
        {
            viewModel.ReportPrinterMissing();
            return;
        }

        try
        {
            var dialog = new PrintDialog { PrintQueue = queue };
            var document = BuildSampleLabel(queue.FullName, viewModel);
            dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, Loc.Instance["admin.printer.testLine"]);
            viewModel.ReportPrintResult(true);
        }
        catch (Exception)
        {
            viewModel.ReportPrintResult(false);
        }
    }

    /// <summary>
    /// The sample label, laid out on the roll the operator chose. The numbers come from the same
    /// two millimetre settings the barcode label code reads, so a test print shows the real size.
    /// </summary>
    private static FlowDocument BuildSampleLabel(string printerName, AdminViewModel viewModel)
    {
        var widthMm = double.TryParse(viewModel.LabelWidthMm, out var parsedWidth) && parsedWidth is >= 10 and <= 200 ? parsedWidth : 50;
        var heightMm = double.TryParse(viewModel.LabelHeightMm, out var parsedHeight) && parsedHeight is >= 10 and <= 200 ? parsedHeight : 30;

        var document = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 9,
            PagePadding = new Thickness(2),
            PageWidth = widthMm * MillimetresToDeviceIndependentUnits,
            PageHeight = heightMm * MillimetresToDeviceIndependentUnits,
            ColumnWidth = double.PositiveInfinity
        };

        void Line(string text, bool bold = false, double size = 0)
        {
            var paragraph = new Paragraph(new Run(text)) { Margin = new Thickness(0, 0, 0, 1) };
            if (bold)
            {
                paragraph.FontWeight = FontWeights.SemiBold;
            }

            if (size > 0)
            {
                paragraph.FontSize = size;
            }

            document.Blocks.Add(paragraph);
        }

        Line(Loc.Instance["admin.printer.testLine"], bold: true);
        Line("Panadol Extra 24 tabs");
        Line("B2408  exp 2027-01-01");
        Line("EGP 86.00", size: 12);
        Line("|||| |||| |||| |||| ||||", size: 14);
        Line(printerName);
        return document;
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

    private void OnOpenDownloadClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.UpdateLink is not { Length: > 0 } link)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // No browser on this machine: the link is on the screen for the operator to copy.
        }
    }
}
