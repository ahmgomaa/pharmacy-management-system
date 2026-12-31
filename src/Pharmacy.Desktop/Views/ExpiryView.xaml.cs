using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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

    /// <summary>
    /// The cost column is found by the figure it binds rather than by name: a DataGridColumn is not a framework
    /// element, so it cannot carry an x:Name of its own.
    /// </summary>
    private void ApplyCostColumn()
    {
        var column = AlertsGrid.Columns.FirstOrDefault(candidate =>
            candidate is DataGridTextColumn { Binding: Binding { Path.Path: "ValueAtRisk" } });
        if (column is not null)
        {
            column.Visibility = ViewModel?.ShowsValueAtRisk == true ? Visibility.Visible : Visibility.Collapsed;
        }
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
