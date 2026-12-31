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

    private SaleViewModel? ViewModel => DataContext as SaleViewModel;

    /// <summary>
    /// The customer search behind the name box: he types, the matches come from the terminal's own database,
    /// and a pick puts the customer on the sale so a credit sale is not refused for a customer he can see.
    /// </summary>
    private async void OnCustomerTextChanged(object sender, TextChangedEventArgs e)
    {
        if (ViewModel is not { CustomerPicker: { } picker } viewModel || sender is not TextBox box)
        {
            return;
        }

        picker.SearchText = box.Text;
        await picker.SearchAsync();
        viewModel.CustomerMatchesChanged();
    }

    private void OnCustomerMatchPicked(object sender, MouseButtonEventArgs e) => PickCustomerMatch();

    private void OnCustomerMatchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter)
        {
            PickCustomerMatch();
            e.Handled = true;
        }
    }

    private void PickCustomerMatch()
    {
        if (ViewModel is { } viewModel && CustomerMatches.SelectedItem is CustomerDto customer
            && viewModel.ApplyPickedCustomer(customer))
        {
            CustomerMatches.Visibility = Visibility.Collapsed;
            CustomerBox.Focus();
        }
    }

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
                if (CartGrid.SelectedItem is SaleEntryRow { Line: { } selectedForAlternatives })
                {
                    await viewModel.LoadAlternativesAsync(selectedForAlternatives);
                }

                break;
            case SaleKeyAction.Hold:
                viewModel.Hold();
                break;
            case SaleKeyAction.LostSale:
                await viewModel.RecordLostSaleAsync();
                break;
            case SaleKeyAction.EditInvoice:
                await OpenEditInvoiceAsync();
                break;
            case SaleKeyAction.Prescription:
                PrescriptionBox.Focus();
                PrescriptionBox.SelectAll();
                break;
            case SaleKeyAction.Pay:
                await PayAsync();
                break;
            case SaleKeyAction.Confirm:
                viewModel.Confirm();
                break;
            case SaleKeyAction.Save:
                await viewModel.SaveAsync();
                break;
            case SaleKeyAction.RemoveLine:
                if (CartGrid.SelectedItem is SaleEntryRow { Line: { } selected })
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

    /// <summary>
    /// Reprints a written invoice. The number is asked for and the sheet is rebuilt from the terminal's own
    /// tables, so yesterday's invoice prints yesterday's lines and tenders rather than today's till.
    /// </summary>
    private async void OnReprintClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var dialog = new ReprintDialog { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        await viewModel.ReprintAsync(dialog.InvoiceNumber);
    }

    /// <summary>
    /// Opens a posted sale for correction: the number is asked for, the sale is read back from the terminal's own
    /// tables, and its lines go on the cart with the band saying which invoice is being corrected.
    /// </summary>
    private async Task OpenEditInvoiceAsync()
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        // A correction already open is closed first: two invoices on one cart is a correction of neither.
        viewModel.CancelEdit();

        var dialog = new EditInvoiceDialog { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        await viewModel.LoadForEditAsync(dialog.InvoiceNumber);
    }

    private async void OnEditInvoiceClick(object sender, RoutedEventArgs e) => await OpenEditInvoiceAsync();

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
        CartGrid.SelectedItem = row;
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
        CartGrid.SelectedItem = next;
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
        CartGrid.SelectedItem = next;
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
            // The grid's items are SaleEntryRow, not SaleLineItem: the old cast was always null, so the
            // selected line never reached the view model.
            viewModel.SelectedLine = (CartGrid.SelectedItem as SaleEntryRow)?.Line;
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

        // Paying posts the sale and keeps its receipt on the till; printing is the Print button's job, so the
        // key that takes the money never opens a print dialog.
        await viewModel.PayAsync();
    }

}
