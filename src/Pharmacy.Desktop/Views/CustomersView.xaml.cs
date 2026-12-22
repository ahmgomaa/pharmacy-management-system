using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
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
                SearchBox.Focus();
                SearchBox.SelectAll();
                break;
            case Key.F9:
                e.Handled = true;
                await viewModel.LoadAsync();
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

    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (CustomersGrid.SelectedItem is CustomerDto customer && ViewModel is { } viewModel)
        {
            viewModel.Selected = customer;
            viewModel.EditSelected();
        }
    }
}
