using System.Windows.Controls;
using Pharmacy.Desktop.Core.Modules.DayClose;

namespace Pharmacy.Desktop.Views;

public partial class DayCloseView : UserControl
{
    public DayCloseView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is DayCloseViewModel viewModel && !viewModel.HasReport && !viewModel.IsBusy)
            {
                await viewModel.LoadAsync();
            }
        };
    }
}
