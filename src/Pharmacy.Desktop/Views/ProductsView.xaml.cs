using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Products;

namespace Pharmacy.Desktop.Views;

public partial class ProductsView : UserControl
{
    public ProductsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is ProductsViewModel viewModel)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private ProductsViewModel? ViewModel => DataContext as ProductsViewModel;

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
            case Key.F3:
                e.Handled = true;
                viewModel.SortCommand.Execute(null);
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

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is { } viewModel && ProductsGrid.SelectedItem is Pharmacy.Desktop.Core.Infrastructure.ConsumptionDto product)
        {
            viewModel.Selected = product;
        }
    }
}
