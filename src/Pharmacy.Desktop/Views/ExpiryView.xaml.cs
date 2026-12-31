using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Expiry;

namespace Pharmacy.Desktop.Views;

public partial class ExpiryView : UserControl
{
    public ExpiryView()
    {
        InitializeComponent();

        // A column is not in the visual tree, so it cannot bind its own visibility: the money column is the
        // permission's, and the view applies it here the moment it knows which account is signed in. The rest of
        // the screen is the shelf's working list and stays.
        DataContextChanged += (_, _) => ApplyCostColumn();
        Loaded += async (_, _) =>
        {
            ApplyCostColumn();
            if (DataContext is ExpiryViewModel viewModel && !viewModel.IsLoaded)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private void ApplyCostColumn() =>
        ValueAtRiskColumn.Visibility = ViewModel?.ShowsValueAtRisk == true ? Visibility.Visible : Visibility.Collapsed;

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
