using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Compliance;

namespace Pharmacy.Desktop.Views;

public partial class TaxDocumentsView : UserControl
{
    public TaxDocumentsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is TaxDocumentsViewModel viewModel)
            {
                await viewModel.LoadAsync();
                await viewModel.LoadSettingsAsync();
            }
        };
    }

    private TaxDocumentsViewModel? ViewModel => DataContext as TaxDocumentsViewModel;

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
                if (viewModel.ActiveTab == 0)
                {
                    await viewModel.RetryAsync();
                }
                else
                {
                    await viewModel.SaveSettingsAsync();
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
}
