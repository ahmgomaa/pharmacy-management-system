using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Returns;

namespace Pharmacy.Desktop.Views;

public partial class ReturnView : UserControl
{
    public ReturnView() => InitializeComponent();

    private ReturnViewModel? ViewModel => DataContext as ReturnViewModel;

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
                ReceiptBox.Focus();
                ReceiptBox.SelectAll();
                break;
            case Key.F9:
                e.Handled = true;
                await viewModel.PostAsync();
                break;
            case Key.Escape:
                e.Handled = true;
                viewModel.Clear();
                ReceiptBox.Focus();
                break;
        }
    }

    private async void OnReceiptKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.FindAsync();
        }
    }
}
