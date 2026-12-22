using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.StockCount;

namespace Pharmacy.Desktop.Views;

public partial class StockCountView : UserControl
{
    public StockCountView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is StockCountViewModel viewModel && viewModel.Approvers.Count == 0)
            {
                await viewModel.LoadApproversAsync();
            }

            if (DataContext is StockCountViewModel counter && StockCountHandoff.Take() is { } pending)
            {
                counter.AddCountedBatch(pending);
            }
        };
    }

    private StockCountViewModel? ViewModel => DataContext as StockCountViewModel;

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
                SearchBox.Focus();
                SearchBox.SelectAll();
                break;
            case Key.F5:
                e.Handled = true;
                await viewModel.RefreshAsync();
                break;
            case Key.F9:
                e.Handled = true;
                await viewModel.AdvanceAsync();
                break;
            case Key.Escape:
                if (LinesGrid.SelectedItem is StockCountLine line)
                {
                    e.Handled = true;
                    viewModel.RemoveLine(line);
                }

                break;
        }
    }

    private async void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.SearchAsync();
        }
    }

    private async void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is { } viewModel && ResultsGrid.SelectedItem is MedicineDto product)
        {
            await viewModel.AddProductAsync(product);
        }
    }

    private void OnGridKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ViewModel is { } viewModel && LinesGrid.SelectedItem is StockCountLine line)
        {
            e.Handled = true;
            viewModel.RemoveLine(line);
        }
    }

    private void OnRailSearch(object sender, System.Windows.RoutedEventArgs e)
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnRailRemove(object sender, System.Windows.RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel && LinesGrid.SelectedItem is StockCountLine line)
        {
            viewModel.RemoveLine(line);
        }
    }

    private void OnExitClick(object sender, System.Windows.RoutedEventArgs e)
    {
        if (System.Windows.Window.GetWindow(this) is { } window)
        {
            window.Close();
        }
    }
}
