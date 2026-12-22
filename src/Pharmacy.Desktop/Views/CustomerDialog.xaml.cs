using System.Windows;
using Pharmacy.Desktop.Core.Modules.Customers;

namespace Pharmacy.Desktop.Views;

public partial class CustomerDialog : Window
{
    public CustomerDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is CustomerEditViewModel viewModel)
            {
                viewModel.Cancelled += Close;
            }
        };
    }

    private CustomerEditViewModel? ViewModel => DataContext as CustomerEditViewModel;

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel && await viewModel.SaveAsync())
        {
            Close();
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
