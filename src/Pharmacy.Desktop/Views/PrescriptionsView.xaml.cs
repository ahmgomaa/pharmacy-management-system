using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Prescriptions;

namespace Pharmacy.Desktop.Views;

public partial class PrescriptionsView : UserControl
{
    public PrescriptionsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is PrescriptionsViewModel viewModel)
            {
                await viewModel.LoadAsync();
                await viewModel.LoadRegisterAsync();
            }
        };

        DataContextChanged += (_, _) =>
        {
            if (DataContext is PrescriptionsViewModel viewModel)
            {
                viewModel.EditRequested -= OnEditRequested;
                viewModel.EditRequested += OnEditRequested;
            }
        };
    }

    private PrescriptionsViewModel? ViewModel => DataContext as PrescriptionsViewModel;

    public void ShowRegisterTab() => Tabs.SelectedIndex = 1;

    public void ShowPrescriptionsTab() => Tabs.SelectedIndex = 0;

    private void OnEditRequested(PrescriptionEditViewModel editor)
    {
        var dialog = new PrescriptionDialog { DataContext = editor, Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
    }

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
                if (Tabs.SelectedIndex == 0)
                {
                    SearchBox.Focus();
                    SearchBox.SelectAll();
                }
                else
                {
                    RegisterSearchBox.Focus();
                    RegisterSearchBox.SelectAll();
                }

                break;
            case Key.F5:
                e.Handled = true;
                await viewModel.RefreshAsync();
                break;
            case Key.F9:
                e.Handled = true;
                if (Tabs.SelectedIndex == 0)
                {
                    await viewModel.DispenseAsync();
                }

                break;
        }
    }

    private async void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.LoadAsync();
        }
    }

    private async void OnRegisterSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.LoadRegisterAsync();
        }
    }

    private async void OnReceiptKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.DispenseAsync();
        }
    }

    private async void OnPrescriptionSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is { } viewModel && PrescriptionsGrid.SelectedItem is PrescriptionDto prescription)
        {
            viewModel.Selected = prescription;
            await viewModel.LoadItemsAsync();
        }
    }
}
