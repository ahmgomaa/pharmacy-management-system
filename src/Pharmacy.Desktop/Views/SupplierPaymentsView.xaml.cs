using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Suppliers;

namespace Pharmacy.Desktop.Views;

public partial class SupplierPaymentsView : UserControl
{
    public SupplierPaymentsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is SupplierPaymentsViewModel viewModel)
            {
                await viewModel.LoadAsync();
                SuppliersGrid.UpdateLayout();
            }
        };
    }

    private SupplierPaymentsViewModel? ViewModel => DataContext as SupplierPaymentsViewModel;

    private void OnAmountIconClick(object sender, RoutedEventArgs e)
    {
        AmountBox.Focus();
        AmountBox.SelectAll();
    }

    private void OnSearchIconClick(object sender, RoutedEventArgs e)
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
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
                SearchBox.Focus();
                SearchBox.SelectAll();
                break;
            case Key.F5:
                e.Handled = true;
                await viewModel.LoadAsync();
                break;
            case Key.F9:
                e.Handled = true;
                await viewModel.PayAsync();
                break;
        }
    }

    private async void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.LoadAsync();
        }
    }
}
