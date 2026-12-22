using System.Windows;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Expenses;

namespace Pharmacy.Desktop.Views;

public partial class ExpenseDialog : Window
{
    public ExpenseDialog() => InitializeComponent();

    private ExpenseEditViewModel? ViewModel => DataContext as ExpenseEditViewModel;

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel && await viewModel.SaveAsync())
        {
            DialogResult = true;
            Close();
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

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
                    DialogResult = true;
                    Close();
                }

                break;
            case Key.Escape:
                e.Handled = true;
                DialogResult = false;
                Close();
                break;
        }
    }
}
