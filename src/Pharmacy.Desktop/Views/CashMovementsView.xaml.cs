using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Cash;

namespace Pharmacy.Desktop.Views;

public partial class CashMovementsView : UserControl
{
    public CashMovementsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is CashMovementsViewModel viewModel)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private CashMovementsViewModel? ViewModel => DataContext as CashMovementsViewModel;

    private void OnAmountIconClick(object sender, RoutedEventArgs e)
    {
        AmountBox.Focus();
        AmountBox.SelectAll();
    }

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
                await viewModel.AddAsync();
                break;
        }
    }

    private async void OnReasonKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.AddAsync();
        }
    }
}
