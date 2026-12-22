using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Sales;

namespace Pharmacy.Desktop.Views;

public partial class SaleView : UserControl
{
    public SaleView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is SaleViewModel viewModel)
            {
                await viewModel.EnsureShiftAsync();
            }
        };
    }

    /// <summary>Turned off by the screenshot harness so a headless run never opens a print dialog.</summary>
    public static bool PrintingEnabled { get; set; } = true;

    private SaleViewModel? ViewModel => DataContext as SaleViewModel;

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var action = SaleKeyMap.Resolve(e.Key.ToString());
        if (action == SaleKeyAction.None)
        {
            return;
        }

        e.Handled = true;

        switch (action)
        {
            case SaleKeyAction.Search:
                SearchBox.Focus();
                SearchBox.SelectAll();
                break;
            case SaleKeyAction.Customer:
                CustomerBox.Focus();
                CustomerBox.SelectAll();
                break;
            case SaleKeyAction.Discount:
                DiscountBox.Focus();
                DiscountBox.SelectAll();
                break;
            case SaleKeyAction.Alternatives:
                if (CartGrid.SelectedItem is SaleLineItem line)
                {
                    await viewModel.LoadAlternativesAsync(line);
                }

                break;
            case SaleKeyAction.Hold:
                viewModel.Hold();
                break;
            case SaleKeyAction.Prescription:
                PrescriptionBox.Focus();
                PrescriptionBox.SelectAll();
                break;
            case SaleKeyAction.Pay:
                await PayAsync();
                break;
            case SaleKeyAction.RemoveLine:
                if (CartGrid.SelectedItem is SaleLineItem selected)
                {
                    viewModel.RemoveLine(selected);
                }
                else
                {
                    viewModel.RemoveLastLine();
                }

                break;
        }
    }

    private async void OnPrescriptionKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.FindPrescriptionAsync();
        }
    }

    private async void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.SearchAsync();

            if (viewModel.Results.Count > 0)
            {
                ResultsGrid.SelectedIndex = 0;
                ResultsGrid.Focus();
            }
        }
    }

    private async void OnResultDoubleClick(object sender, MouseButtonEventArgs e) => await AddSelectedResultAsync();

    private async void OnSaveClick(object sender, RoutedEventArgs e) => await PayAsync();

    private void OnCashType(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.InvoiceType = "cash";
        }
    }

    private void OnCardType(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.InvoiceType = "card";
        }
    }

    private void OnRailNew(object sender, RoutedEventArgs e)
    {
        ViewModel?.ClearCart();
        SearchBox.Focus();
    }

    private void OnRailRemove(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            if (CartGrid.SelectedItem is SaleLineItem line)
            {
                viewModel.RemoveLine(line);
            }
            else
            {
                viewModel.RemoveLastLine();
            }
        }
    }

    /// <summary>
    /// A grid whose SelectionUnit is Cell throws if anything sets SelectedItem, so the row is only
    /// selected when the grid actually selects rows.
    /// </summary>
    private void SelectRow(SaleEntryRow row)
    {
        if (CartGrid.SelectionUnit != DataGridSelectionUnit.Cell)
        {
            CartGrid.SelectedItem = row;
        }
    }

    /// <summary>The screenshot harness uses this to show a cell the way the cashier sees it.</summary>
    public void FocusCell(int rowIndex, int columnIndex)
    {
        if (ViewModel is not { } viewModel || rowIndex < 0 || rowIndex >= viewModel.Rows.Count ||
            columnIndex < 0 || columnIndex >= CartGrid.Columns.Count)
        {
            return;
        }

        var row = viewModel.Rows[rowIndex];
        CartGrid.CurrentCell = new DataGridCellInfo(row, CartGrid.Columns[columnIndex]);
        SelectRow(row);
        CartGrid.ScrollIntoView(row);
        CartGrid.BeginEdit();
    }

    private async void OnGridKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel || CartGrid.CurrentItem is not SaleEntryRow row)
        {
            return;
        }

        if (e.Key == Key.Delete)
        {
            e.Handled = true;
            viewModel.ClearRow(row);
            return;
        }

        if (e.Key == Key.Tab)
        {
            // Tab walks the row: code -> unit -> quantity -> the next row's code, and Shift+Tab walks back.
            // The grid keeps the focus, so a cashier never has to touch the mouse.
            e.Handled = true;
            CartGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            await MoveByTabAsync(viewModel, row, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            return;
        }

        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        CartGrid.CommitEdit(DataGridEditingUnit.Cell, true);

        if (row.Line is null)
        {
            await viewModel.CommitRowAsync(row);
        }

        MoveToNextRow(row);
    }


    private async Task MoveByTabAsync(SaleViewModel viewModel, SaleEntryRow row, bool backwards)
    {
        var columnIndex = CartGrid.CurrentCell.Column is { } column ? CartGrid.Columns.IndexOf(column) : 0;
        var rowIndex = viewModel.Rows.IndexOf(row);

        if (SaleGridNavigation.CommitsCodeOnTab(columnIndex, row.Line is null, row.Code))
        {
            await viewModel.CommitRowAsync(row);
        }

        var (targetRow, targetColumn) = SaleGridNavigation.Next(rowIndex, columnIndex,
            viewModel.Rows.Count, CartGrid.Columns.Count, backwards);

        if (targetRow == rowIndex && targetColumn == columnIndex)
        {
            return;
        }

        var next = viewModel.Rows[targetRow];
        CartGrid.CurrentCell = new DataGridCellInfo(next, CartGrid.Columns[targetColumn]);
        SelectRow(next);
        CartGrid.ScrollIntoView(next);
        CartGrid.BeginEdit();
    }


    private void MoveToNextRow(SaleEntryRow row)
    {
        var index = ViewModel?.Rows.IndexOf(row) ?? -1;
        if (index < 0 || index + 1 >= (ViewModel?.Rows.Count ?? 0))
        {
            return;
        }

        var next = ViewModel!.Rows[index + 1];
        CartGrid.CurrentCell = new DataGridCellInfo(next, CartGrid.Columns[0]);
        SelectRow(next);
        CartGrid.ScrollIntoView(next);
        CartGrid.BeginEdit();
    }

    private void OnCurrentCellChanged(object? sender, EventArgs e)
    {
        if (ViewModel is { } viewModel && CartGrid.CurrentItem is SaleEntryRow row)
        {
            viewModel.SelectedLine = row.Line;
        }
    }

    private void OnCartSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.SelectedLine = CartGrid.SelectedItem as SaleLineItem;
        }
    }

    private void OnGridviewClick(object sender, RoutedEventArgs e)
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } window)
        {
            window.Close();
        }
    }

    private async void OnAlternativeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is { } viewModel && AlternativesList.SelectedItem is MedicineDto product)
        {
            await viewModel.AddProductAsync(product);
            viewModel.Alternatives.Clear();
        }
    }

    private async Task AddSelectedResultAsync()
    {
        if (ViewModel is { } viewModel && ResultsGrid.SelectedItem is MedicineDto product)
        {
            await viewModel.AddProductAsync(product);
            SearchBox.Focus();
        }
    }

    private async Task PayAsync()
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        if (await viewModel.PayAsync() && viewModel.LastReceipt is { Length: > 0 } receipt)
        {
            Print(receipt);
        }
    }

    private void OnPrintClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.LastReceipt is { Length: > 0 } receipt)
        {
            Print(receipt);
        }
    }

    private void Print(string receipt)
    {
        if (!PrintingEnabled)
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
                FontSize = 12,
                PagePadding = new Thickness(24),
                ColumnWidth = double.PositiveInfinity
            };
            document.Blocks.Add(new Paragraph(new Run(receipt)));

            var width = dialog.PrintableAreaWidth;
            document.PageWidth = width;
            document.PageHeight = dialog.PrintableAreaHeight;

            dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, Loc.Instance["receipt.header"]);
        }
        catch (Exception)
        {
            // No printer installed on this machine: the sale is still saved and the receipt stays on screen.
        }
    }
}
