using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Purchasing;

namespace Pharmacy.Desktop.Views;

public partial class PurchaseInvoicesView : UserControl
{
    public PurchaseInvoicesView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is PurchaseInvoicesViewModel viewModel && viewModel.Invoices.Count == 0)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private async void OnOpenClick(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is PurchaseInvoicesViewModel viewModel)
        {
            await viewModel.OpenSelectedAsync();
        }
    }
}
