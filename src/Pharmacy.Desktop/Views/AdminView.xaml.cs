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

        var role = button.Tag as string ?? "receipt";
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };

        if (viewModel.Printers.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = Loc.Instance["admin.printer.none"], IsEnabled = false });
        }

        foreach (var printer in viewModel.Printers)
        {
            var item = new MenuItem { Header = printer };
            item.Click += (_, _) => Assign(role, printer);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        var clear = new MenuItem { Header = Loc.Instance["admin.printer.none"] };
        clear.Click += (_, _) => Assign(role, string.Empty);
        menu.Items.Add(clear);

        menu.IsOpen = true;
    }

    private void Assign(string role, string printer)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        switch (role)
        {
            case "label":
                viewModel.LabelPrinterName = printer;
                break;
            case "report":
                viewModel.ReportPrinterName = printer;
                break;
            default:
                viewModel.ReceiptPrinterName = printer;
                break;
        }
    }

    /// <summary>
    /// Prints one sample page on the printer chosen for that role, so the operator can see the paper
    /// width and the alignment before the first real receipt, label or report.
    /// </summary>
    private void OnTestPrintClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel || sender is not Button button)
        {
            return;
        }

        var role = button.Tag as string ?? "receipt";
        var printerName = role switch
        {
            "label" => viewModel.LabelPrinterName,
            "report" => viewModel.ReportPrinterName,
            _ => viewModel.ReceiptPrinterName
        };

        var roleLabel = Loc.Instance[role switch
        {
            "label" => "admin.printer.label",
            "report" => "admin.printer.report",
            _ => "admin.printer.receipt"
        }];

        if (string.IsNullOrWhiteSpace(printerName))
        {
            viewModel.ReportPrinterMissing(roleLabel);
            return;
        }

        var queue = FindQueue(printerName.Trim());
        if (queue is null)
        {
            viewModel.ReportPrinterMissing(roleLabel);
            return;
        }

        try
        {
            var dialog = new PrintDialog { PrintQueue = queue };
            var document = BuildSample(role, queue.FullName, viewModel);
            dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, Loc.Instance["admin.printer.testLine"]);
            viewModel.ReportPrintResult(roleLabel, true);
        }
        catch (Exception)
        {
            viewModel.ReportPrintResult(roleLabel, false);
        }
    }

    private static FlowDocument BuildSample(string role, string printerName, AdminViewModel viewModel)
    {
        var document = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 11,
            PagePadding = new Thickness(8),
            ColumnWidth = double.PositiveInfinity
        };

        void Line(string text, bool bold = false)
        {
            var paragraph = new Paragraph(new Run(text)) { Margin = new Thickness(0, 0, 0, 2) };
            if (bold)
            {
                paragraph.FontWeight = FontWeights.SemiBold;
            }

            document.Blocks.Add(paragraph);
        }

        switch (role)
        {
            case "label":
                document.PageWidth = 60 * MillimetresToDeviceIndependentUnits;
                document.PageHeight = 40 * MillimetresToDeviceIndependentUnits;
                Line(Loc.Instance["admin.printer.testLine"], bold: true);
                Line("Panadol Extra 24 tabs");
                Line("B2408  exp 2027-01-01");
                Line("EGP 86.00");
                break;

            case "report":
                document.PageWidth = 210 * MillimetresToDeviceIndependentUnits;
                document.PageHeight = 297 * MillimetresToDeviceIndependentUnits;
                Line(Loc.Instance["admin.printer.testLine"], bold: true);
                Line(DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
                Line(new string('-', 96));
                Line("Code      Item                        On hand    Value");
                Line("MED-0001  Panadol Extra 24 tabs            12   1032.00");
                Line("MED-0002  Congestal 20 tabs                40   2880.00");
                Line(new string('-', 96));
                Line("Total                                             3912.00", bold: true);
                break;

            default:
                var widthMm = int.TryParse(viewModel.PaperWidthMm, out var parsed) && parsed is >= 40 and <= 120 ? parsed : 80;
                document.PageWidth = widthMm * MillimetresToDeviceIndependentUnits;
                document.PageHeight = 120 * MillimetresToDeviceIndependentUnits;
                Line(Loc.Instance["receipt.header"], bold: true);
                Line(Loc.Instance["admin.printer.testLine"]);
                Line(DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
                Line(new string('-', widthMm / 2));
                Line("Panadol Extra 24 tabs   2 x 1.77   3.54");
                Line("Congestal 20 tabs       1 x 1.80   1.80");
                Line(new string('-', widthMm / 2));
                Line(Loc.Instance["receipt.total"] + "   5.34", bold: true);
                break;
        }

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
