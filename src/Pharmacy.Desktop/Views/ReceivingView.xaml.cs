using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Receiving;

namespace Pharmacy.Desktop.Views;

public partial class ReceivingView : UserControl
{
    public ReceivingView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is ReceivingViewModel viewModel && viewModel.Suppliers.Count == 0)
            {
                await viewModel.LoadSuppliersAsync();
            }
        };
    }

    private ReceivingViewModel? ViewModel => DataContext as ReceivingViewModel;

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
            case Key.F9:
                e.Handled = true;
                await viewModel.PostAsync();
                break;
            case Key.Escape:
                e.Handled = true;
                if (LinesGrid.SelectedItem is ReceivingLineItem line)
                {
                    viewModel.RemoveLine(line);
                }

                break;
        }
    }

    /// <summary>
    /// Enter in the quick-add box: the code goes straight onto the delivery, which is how a delivery is booked
    /// when the boxes are in front of the receiver and the mouse is nowhere near.
    /// </summary>
    private async void OnQuickAddKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.QuickAddAsync();
            QuickAddBox.Focus();
        }
    }

    private async void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.SearchAsync();
        }
    }

    private async void OnSaveClick(object sender, System.Windows.RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            await viewModel.PostAsync();
        }
    }

    private void OnRailSearch(object sender, System.Windows.RoutedEventArgs e)
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnRailRemove(object sender, System.Windows.RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel && LinesGrid.SelectedItem is ReceivingLineItem line)
        {
            viewModel.RemoveLine(line);
        }
    }

    private void OnExitClick(object sender, System.Windows.RoutedEventArgs e)
    {
        if (System.Windows.Window.GetWindow(this) is { } window)
        {
            window.Close();
        }
    }

    private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is { } viewModel && ResultsGrid.SelectedItem is MedicineDto product)
        {
            viewModel.AddProduct(product);
        }
    }
}
