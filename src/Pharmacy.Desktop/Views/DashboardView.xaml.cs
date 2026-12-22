using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Dashboard;

namespace Pharmacy.Desktop.Views;

public partial class DashboardView : UserControl
{
    public DashboardView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is DashboardViewModel viewModel)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private DashboardViewModel? ViewModel => DataContext as DashboardViewModel;

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        if (e.Key == Key.F5)
        {
            e.Handled = true;
            await viewModel.LoadAsync();
        }
    }
}
