using System.Windows;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Prescriptions;

namespace Pharmacy.Desktop.Views;

public partial class PrescriptionDialog : Window
{
    public PrescriptionDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is PrescriptionEditViewModel viewModel)
            {
                viewModel.Cancelled += Close;
            }
        };
    }

    private PrescriptionEditViewModel? ViewModel => DataContext as PrescriptionEditViewModel;

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel && await viewModel.SaveAsync())
        {
            Close();
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private async void OnCustomerSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.SearchCustomersAsync();
        }
    }

    private async void OnMedicineKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.AddMedicineAsync();
            MedicineBox.Focus();
        }
    }
}
