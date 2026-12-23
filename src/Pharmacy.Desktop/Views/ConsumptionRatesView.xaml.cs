using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Inventory;

namespace Pharmacy.Desktop.Views;

public partial class ConsumptionRatesView : UserControl
{
    public ConsumptionRatesView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is ConsumptionRatesViewModel viewModel)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private ConsumptionRatesViewModel? ViewModel => DataContext as ConsumptionRatesViewModel;

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.F5:
                e.Handled = true;
                await viewModel.LoadAsync();
                break;
            case Key.Enter:
                e.Handled = true;
                await viewModel.LoadAsync();
                break;
        }
    }
}
