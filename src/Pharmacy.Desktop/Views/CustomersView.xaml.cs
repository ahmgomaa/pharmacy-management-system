using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Customers;

namespace Pharmacy.Desktop.Views;

public partial class CustomersView : UserControl
{
    public CustomersView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is CustomersViewModel viewModel)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private CustomersViewModel? ViewModel => DataContext as CustomersViewModel;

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
                viewModel.NewCustomer();
                break;
            case Key.F4:
                e.Handled = true;
                viewModel.EditSelected();
                break;
            case Key.F5:
                e.Handled = true;
                await viewModel.LoadAsync();
                break;
            case Key.Enter:
                if (!SearchBox.IsKeyboardFocusWithin)
                {
                    e.Handled = true;
                    viewModel.EditSelected();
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
        if (CustomersGrid.SelectedItem is CustomerRow row && ViewModel is { } viewModel)
        {
            viewModel.Selected = row;
            viewModel.EditSelected();
        }
    }
}
