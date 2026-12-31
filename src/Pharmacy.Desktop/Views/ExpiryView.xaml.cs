using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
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
        DataContextChanged += (_, _) => ApplyCostColumns();
        // The cards are built from the rows a read brings back, and a capture can open this screen with the
        // rows already in hand: every layout pass puts the column back in step with the read that filled it.
        LayoutUpdated += (_, _) => ApplyCostColumns();
        Loaded += async (_, _) =>
        {
            ApplyCostColumns();
            if (DataContext is ExpiryViewModel viewModel && !viewModel.IsLoaded)
            {
                await viewModel.LoadAsync();

                // The cards are built from the rows the read brought back, so the grids only exist once the
                // layout pass after it has run: the column is applied there, not here.
                await Dispatcher.InvokeAsync(ApplyCostColumns, DispatcherPriority.Loaded);
            }
        };
    }

    /// <summary>
    /// The cost column is the permission's and the rest of the screen is not. The three cards are built from a
    /// template, so their grids are found in the visual tree and each one's cost column is found by the figure
    /// it binds: a DataGridColumn is not a framework element and cannot carry a name or a binding source of its
    /// own, so there is nothing in the markup to point at.
    /// </summary>
    private void ApplyCostColumns()
    {
        var visibility = ViewModel?.ShowsValueAtRisk == true ? Visibility.Visible : Visibility.Collapsed;
        foreach (var grid in Descendants<DataGrid>(this))
        {
            foreach (var column in grid.Columns.Where(candidate =>
                         candidate is DataGridTextColumn { Binding: Binding { Path.Path: "ValueAtRisk" } }))
            {
                if (column.Visibility != visibility)
                {
                    column.Visibility = visibility;
                }
            }
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var deeper in Descendants<T>(child))
            {
                yield return deeper;
            }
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
