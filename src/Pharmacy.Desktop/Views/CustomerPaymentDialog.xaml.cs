using System.Windows;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Receivables;

namespace Pharmacy.Desktop.Views;

public partial class CustomerPaymentDialog : Window
{
    public CustomerPaymentDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is CustomerPaymentViewModel viewModel)
            {
                viewModel.Cancelled += Close;
            }
        };
    }

    private CustomerPaymentViewModel? ViewModel => DataContext as CustomerPaymentViewModel;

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
