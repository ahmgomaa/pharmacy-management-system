using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.Operations;

namespace Pharmacy.Desktop.Views;

public partial class AuditLogView : UserControl
{
    public AuditLogView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is AuditLogViewModel viewModel && viewModel.Rows.Count == 0)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private AuditLogViewModel? ViewModel => DataContext as AuditLogViewModel;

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
        }
    }
}
