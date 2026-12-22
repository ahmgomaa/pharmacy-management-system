using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Patients;

namespace Pharmacy.Desktop.Views;

public partial class ControlledReportView : UserControl
{
    public ControlledReportView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is ControlledReportViewModel viewModel && viewModel.Entries.Count == 0)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private ControlledReportViewModel? ViewModel => DataContext as ControlledReportViewModel;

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
