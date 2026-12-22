using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Returns;

namespace Pharmacy.Desktop.Views;

/// <summary>
/// The returns over a date range. The grid carries a floor on every column and asks for a fresh
/// layout once the rows are in, so a window measured before it has its final width cannot squeeze
/// the columns down to two-letter stubs.
/// </summary>
public partial class ReturnsListView : UserControl
{
    public ReturnsListView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ReturnsListViewModel viewModel)
            {
                viewModel.ReturnOpened += OnReturnOpened;
            }
        };

        Loaded += async (_, _) =>
        {
            if (DataContext is ReturnsListViewModel viewModel)
            {
                await viewModel.LoadAsync();

                // The grid is measured before the window has its final width, so ask for the
                // columns to be laid out again now that the rows are in and the width is real.
                ReturnsGrid.UpdateLayout();
            }
        };
    }

    private ReturnsListViewModel? ViewModel => DataContext as ReturnsListViewModel;

    private void OnReturnOpened(object? sender, SalesReturnDetailDto detail)
    {
        var dialog = new ReturnDetailDialog
        {
            DataContext = new ReturnDetailViewModel(detail, ViewModel!.Hint),
            Owner = Window.GetWindow(this)
        };

        dialog.ShowDialog();
    }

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
                FocusInvoice();
                break;
            case Key.F4:
            case Key.Enter:
                if (!InvoiceBox.IsKeyboardFocusWithin)
                {
                    e.Handled = true;
                    await viewModel.LoadDetailAsync();
                }

                break;
            case Key.F5:
                e.Handled = true;
                await viewModel.LoadAsync();
                break;
        }
    }

    private void FocusInvoice()
    {
        InvoiceBox.Focus();
        InvoiceBox.SelectAll();
    }

    private void OnSearchIconClick(object sender, RoutedEventArgs e) => FocusInvoice();

    private async void OnFilterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.LoadAsync();
        }
    }

    private async void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ReturnsGrid.SelectedItem is ReturnRow row && ViewModel is { } viewModel)
        {
            viewModel.Selected = row;
            await viewModel.LoadDetailAsync();
        }
    }
}
