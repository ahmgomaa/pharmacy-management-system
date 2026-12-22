using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Receiving;

namespace Pharmacy.Desktop.Views;

public partial class ReceivingView : UserControl
{
    public ReceivingView() => InitializeComponent();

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

    private async void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.SearchAsync();
        }
    }

    private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is { } viewModel && ResultsList.SelectedItem is MedicineDto product)
        {
            viewModel.AddProduct(product);
        }
    }
}
