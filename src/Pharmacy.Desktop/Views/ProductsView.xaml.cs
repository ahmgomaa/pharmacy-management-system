using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Infrastructure;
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
                viewModel.EditRequested += ShowEditor;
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
                FocusSearch();
                break;
            case Key.F3:
                e.Handled = true;
                viewModel.SortCommand.Execute(null);
                break;
            case Key.F4:
                e.Handled = true;
                await viewModel.EditSelectedAsync();
                break;
            case Key.F5:
                e.Handled = true;
                await viewModel.LoadAsync();
                break;
            case Key.F7:
                e.Handled = true;
                await viewModel.QuarantineAsync();
                break;
            case Key.Enter:
                if (!SearchBox.IsKeyboardFocusWithin && ProductsGrid.IsKeyboardFocusWithin)
                {
                    e.Handled = true;
                    await viewModel.EditSelectedAsync();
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
        if (ProductsGrid.SelectedItem is ConsumptionDto product && ViewModel is { } viewModel)
        {
            viewModel.Selected = product;
            _ = viewModel.EditSelectedAsync();
        }
    }

    private void ShowEditor(ProductEditViewModel editor)
    {
        var dialog = new ProductDialog { DataContext = editor, Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
    }
}
