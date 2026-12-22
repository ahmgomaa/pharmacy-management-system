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

        // Nothing opened the editor: the view model raised EditRequested and no one listened, so New, Edit,
        // Enter and double-click all did nothing. ModuleRegistry sets the DataContext after construction,
        // so the subscription has to follow the DataContext rather than happen in the constructor.
        DataContextChanged += (_, _) =>
        {
            if (DataContext is CustomersViewModel viewModel)
            {
                viewModel.EditRequested -= OnEditRequested;
                viewModel.EditRequested += OnEditRequested;
            }
        };
    }

    private void OnEditRequested(CustomerEditViewModel editor)
    {
        var dialog = new CustomerDialog { DataContext = editor, Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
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
                // Only the grid turns Enter into Edit. A focused button or the search box keeps its own Enter,
                // which is what a keyboard user expects when they tab onto Refresh.
                if (CustomersGrid.IsKeyboardFocusWithin)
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
