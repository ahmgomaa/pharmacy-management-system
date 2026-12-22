using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Shifts;

namespace Pharmacy.Desktop.Views;

public partial class ShiftView : UserControl
{
    public ShiftView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is ShiftViewModel viewModel)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private ShiftViewModel? ViewModel => DataContext as ShiftViewModel;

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
                await viewModel.CloseAsync();
                break;
        }
    }
}
