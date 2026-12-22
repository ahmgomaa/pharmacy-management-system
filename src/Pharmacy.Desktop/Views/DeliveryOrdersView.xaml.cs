using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Delivery;

namespace Pharmacy.Desktop.Views;

public partial class DeliveryOrdersView : UserControl
{
    public DeliveryOrdersView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is DeliveryOrdersViewModel viewModel)
            {
                viewModel.DispatchRequested += OnDispatchRequested;
            }
        };
        Loaded += async (_, _) =>
        {
            if (DataContext is DeliveryOrdersViewModel viewModel)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private DeliveryOrdersViewModel? ViewModel => DataContext as DeliveryOrdersViewModel;

    private void OnDispatchRequested(DeliveryDispatchViewModel editor)
    {
        var dialog = new DeliveryDispatchDialog { DataContext = editor, Owner = Window.GetWindow(this) };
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
                FocusSearch();
                break;
            case Key.F5:
                e.Handled = true;
                await viewModel.LoadAsync();
                break;
            case Key.F9:
                e.Handled = true;
                viewModel.OpenDispatch();
                break;
            case Key.F10:
                e.Handled = true;
                await viewModel.DeliverAsync();
                break;
        }
    }

    private void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnSearchIconClick(object sender, RoutedEventArgs e) => FocusSearch();

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            FocusSearch();
        }
    }

    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (OrdersGrid.SelectedItem is DeliveryOrderRow row && ViewModel is { } viewModel)
        {
            viewModel.Selected = row;
            viewModel.OpenDispatch();
        }
    }
}
