using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Expiry;

namespace Pharmacy.Desktop.Views;

public partial class ExpiryView : UserControl
{
    public ExpiryView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is ExpiryViewModel viewModel && !viewModel.IsLoaded)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private ExpiryViewModel? ViewModel => DataContext as ExpiryViewModel;

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5 && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.LoadAsync();
        }
    }
}
