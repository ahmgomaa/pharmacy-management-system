using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Admin;
using Pharmacy.Desktop.Core.Modules.Labels;
using Pharmacy.Desktop.Core.Modules.Products;
using Pharmacy.Desktop.Core.Printing;
using Pharmacy.Desktop.Printing;

namespace Pharmacy.Desktop.Views;

public partial class ProductsView : UserControl
{
    public ProductsView()
    {
        InitializeComponent();
        // Loading happens on activation and its failure is caught here: a read that runs in a constructor has
        // nothing above it to catch it, which is how this screen closed the program on an install with no server.
        Loaded += async (_, _) =>
        {
            if (DataContext is not ProductsViewModel viewModel)
            {
                return;
            }

            viewModel.EditRequested += ShowEditor;
            try
            {
                await viewModel.LoadAsync();
            }
            catch (Exception exception)
            {
                ScreenFailures.Show(this, exception, "catalog.medicines");
            }
        };
    }

    private ProductsViewModel? ViewModel => DataContext as ProductsViewModel;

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
                FocusSearch();
                break;
            case Key.F3:
                e.Handled = true;
                viewModel.SortCommand.Execute(null);
                break;
            case Key.F4:
                e.Handled = true;
                await viewModel.EditSelectedAsync();
                break;
            case Key.F5:
                e.Handled = true;
                await viewModel.LoadAsync();
                break;
            case Key.F7:
                e.Handled = true;
                await viewModel.QuarantineAsync();
                break;
            case Key.F8:
                e.Handled = true;
                await PrintLabelsAsync();
                break;
            case Key.F9:
                e.Handled = true;
                await viewModel.NewProductAsync();
                break;
            case Key.Enter:
                if (!SearchBox.IsKeyboardFocusWithin && ProductsGrid.IsKeyboardFocusWithin)
                {
                    e.Handled = true;
                    await viewModel.EditSelectedAsync();
                }

                break;
        }
    }

    private void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnSearchIconClick(object sender, RoutedEventArgs e) => FocusSearch();

    private async void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.LoadAsync();
        }
    }

    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ProductsGrid.SelectedItem is ConsumptionDto product && ViewModel is { } viewModel)
        {
            viewModel.Selected = product;
            _ = viewModel.EditSelectedAsync();
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.SetSelection(ProductsGrid.SelectedItems.OfType<ConsumptionDto>());
        }
    }

    private async void OnPrintLabelClick(object sender, RoutedEventArgs e) => await PrintLabelsAsync();

    private async void OnPrintSelectionClick(object sender, RoutedEventArgs e) => await PrintLabelsAsync();

    /// <summary>
    /// The picked rows, or the item card's item when nothing is picked. The server supplies each label's
    /// barcode and keeps an internal one it has to make, so printing the same item again prints the same code.
    /// </summary>
    private async Task PrintLabelsAsync()
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var products = viewModel.SelectedProducts.Count > 0
            ? viewModel.SelectedProducts.ToList()
            : viewModel.Selected is { } selected ? new List<ConsumptionDto> { selected } : new List<ConsumptionDto>();

        var labels = await viewModel.PrepareLabelsAsync(products);
        if (labels.Count == 0)
        {
            return;
        }

        // The roll and the printer are the terminal's own settings, set once on the Printers tab.
        var terminal = new ClientSettingsStore().Load();
        var spec = new LabelSpec(terminal.LabelWidthMm, terminal.LabelHeightMm);
        var window = new BarcodeLabelWindow(
            new LabelPrintViewModel(labels, spec, Loc.Instance, terminal.LabelFields), terminal.LabelPrinterName)
        {
            Owner = Window.GetWindow(this)
        };

        window.ShowDialog();
    }

    private void ShowEditor(ProductEditViewModel editor)
    {
        var dialog = new ProductDialog { DataContext = editor, Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
    }
}
