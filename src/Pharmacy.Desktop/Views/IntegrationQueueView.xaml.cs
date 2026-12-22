using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Admin;

namespace Pharmacy.Desktop.Views;

public partial class IntegrationQueueView : UserControl
{
    public IntegrationQueueView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is IntegrationQueueViewModel viewModel)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private IntegrationQueueViewModel? ViewModel => DataContext as IntegrationQueueViewModel;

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
            case Key.F9:
                e.Handled = true;
                await viewModel.RetrySelectedAsync();
                break;
        }
    }
}
