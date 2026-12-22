using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Receivables;

namespace Pharmacy.Desktop.Views;

public partial class ReceivablesView : UserControl
{
    public ReceivablesView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ReceivablesViewModel viewModel)
            {
                viewModel.PaymentRequested += OnPaymentRequested;
            }
        };
        Loaded += async (_, _) =>
        {
            if (DataContext is ReceivablesViewModel viewModel)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private void OnPaymentRequested(CustomerPaymentViewModel editor)
    {
        var dialog = new CustomerPaymentDialog { DataContext = editor, Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
    }

    private ReceivablesViewModel? ViewModel => DataContext as ReceivablesViewModel;

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.F2:
                e.Handled = true;
                FocusSearch();
                break;
            case Key.F5:
                e.Handled = true;
                await viewModel.LoadAsync();
                break;
            case Key.F9:
                e.Handled = true;
                viewModel.OpenPayment();
                break;
            case Key.Enter:
                if (!SearchBox.IsKeyboardFocusWithin)
                {
                    e.Handled = true;
                    viewModel.OpenPayment();
                }

                break;
        }
    }

    private void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnSearchIconClick(object sender, RoutedEventArgs e) => FocusSearch();

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            FocusSearch();
        }
    }

    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DebtorsGrid.SelectedItem is ReceivableRow row && ViewModel is { } viewModel)
        {
            viewModel.Selected = row;
            viewModel.OpenPayment();
        }
    }
}
