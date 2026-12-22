using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Compliance;

namespace Pharmacy.Desktop.Views;

public partial class TrackAndTraceView : UserControl
{
    public TrackAndTraceView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is TrackAndTraceViewModel viewModel)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private TrackAndTraceViewModel? ViewModel => DataContext as TrackAndTraceViewModel;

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
                await viewModel.LoadAsync();
                break;
            case Key.F9:
                e.Handled = true;
                await viewModel.RetryAsync();
                break;
            case Key.F7:
                e.Handled = true;
                await QuarantineSelectedAsync(viewModel);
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

    private async void OnQuarantineClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            await QuarantineSelectedAsync(viewModel);
        }
    }

    /// <summary>
    /// Quarantining takes a batch off the shelf, so it names the batch and the consequence before it runs.
    /// </summary>
    private async Task QuarantineSelectedAsync(TrackAndTraceViewModel viewModel)
    {
        if (viewModel.Selected is not { } selected || selected.BatchBlocked)
        {
            await viewModel.QuarantineAsync();
            return;
        }

        var loc = Loc.Instance;
        var prompt = string.Format(loc["compliance.trace.quarantinePrompt"], selected.BatchNumber);
        var answer = MessageBox.Show(prompt, loc["compliance.trace.quarantineConfirm"], MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No);

        if (answer == MessageBoxResult.Yes)
        {
            await viewModel.QuarantineAsync();
        }
    }
}
