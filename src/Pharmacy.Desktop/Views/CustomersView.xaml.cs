using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
        DataContextChanged += (_, args) =>
        {
            (args.OldValue as CustomersViewModel)?.Dispose();

            if (DataContext is CustomersViewModel viewModel)
            {
                viewModel.EditRequested -= OnEditRequested;
                viewModel.EditRequested += OnEditRequested;
            }
        };

        Unloaded += (_, _) => (DataContext as CustomersViewModel)?.Dispose();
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

    private static bool IsInsideRow(DependencyObject? source)
    {
        for (var current = source; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is DataGridRow)
            {
                return true;
            }

            if (current is DataGrid)
            {
                return false;
            }
        }

        return false;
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
        // The handler sits on the grid, so a double-click on a column header or a scrollbar arrives here too
        // and used to open whichever row happened to be selected. Only a real row counts.
        if (!IsInsideRow(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (CustomersGrid.SelectedItem is CustomerRow row && ViewModel is { } viewModel)
        {
            viewModel.Selected = row;
            viewModel.EditSelected();
        }
    }
}
