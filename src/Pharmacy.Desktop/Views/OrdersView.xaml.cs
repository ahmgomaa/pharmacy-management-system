using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Purchasing;

namespace Pharmacy.Desktop.Views;

public partial class OrdersView : UserControl
{
    public OrdersView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            UpdateOrdersColumn();
            if (DataContext is OrdersViewModel model)
            {
                model.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(OrdersViewModel.IsOrdersListVisible))
                    {
                        UpdateOrdersColumn();
                    }
                };
            }
        };
        Loaded += (_, _) => UpdateOrdersColumn();
    }

    private OrdersViewModel? ViewModel => DataContext as OrdersViewModel;

    private void UpdateOrdersColumn()
    {
        if (OrdersColumn is null)
        {
            return;
        }

        OrdersColumn.Width = ViewModel?.IsOrdersListVisible == false ? new GridLength(0) : new GridLength(1.5, GridUnitType.Star);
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
                await viewModel.PrimaryActionAsync();
                break;
            case Key.Escape:
                e.Handled = true;
                RemoveSelectedLine();
                break;
        }
    }

    private async void OnProductSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.SearchProductsAsync();
        }
    }

    private async void OnReturnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.SearchReturnProductsAsync();
        }
    }

    private void OnProductDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is { } viewModel && ProductResultsGrid.SelectedItem is MedicineDto product)
        {
            viewModel.AddProduct(product);
        }
    }

    private void OnReturnProductDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is { } viewModel && ReturnProductResultsGrid.SelectedItem is MedicineDto product)
        {
            _ = viewModel.AddReturnProductAsync(product);
        }
    }

    private async void OnPostClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            await viewModel.PrimaryActionAsync();
        }
    }

    private void OnRailSearch(object sender, RoutedEventArgs e) => FocusSearch();

    private void OnRemoveLineClick(object sender, RoutedEventArgs e) => RemoveSelectedLine();

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } window)
        {
            window.Close();
        }
    }

    private void FocusSearch()
    {
        var box = ViewModel?.SelectedTab switch
        {
            2 => (TextBox)ReturnSearchBox,
            0 => ProductSearchBox,
            _ => OrderSearchBox
        };

        box.Focus();
        box.SelectAll();
    }

    private void RemoveSelectedLine()
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        switch (viewModel.SelectedTab)
        {
            case 0 when NewLinesGrid.SelectedItem is NewOrderLine newLine:
                viewModel.RemoveNewLine(newLine);
                break;
            case 2 when ReturnLinesGrid.SelectedItem is ReturnLineItem returnLine:
                viewModel.RemoveReturnLine(returnLine);
                break;
        }
    }
}
