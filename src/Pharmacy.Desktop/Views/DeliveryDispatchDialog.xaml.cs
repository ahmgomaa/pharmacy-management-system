using System.Windows;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Delivery;

namespace Pharmacy.Desktop.Views;

public partial class DeliveryDispatchDialog : Window
{
    public DeliveryDispatchDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is DeliveryDispatchViewModel viewModel)
            {
                viewModel.Cancelled += Close;
                _ = viewModel.LoadCouriersAsync();
            }
        };
    }

    private DeliveryDispatchViewModel? ViewModel => DataContext as DeliveryDispatchViewModel;

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel && await viewModel.SaveAsync())
        {
            Close();
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.F9:
                e.Handled = true;
                if (await viewModel.SaveAsync())
                {
                    Close();
                }

                break;
            case Key.Escape:
                e.Handled = true;
                Close();
                break;
        }
    }
}
