using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Pharmacy.Desktop.Core.Modules.Reports;

namespace Pharmacy.Desktop.Views;

public partial class ReportsView : UserControl
{
    public ReportsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is ReportsViewModel viewModel)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private ReportsViewModel? ViewModel => DataContext as ReportsViewModel;

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        if (e.Key == Key.F5)
        {
            e.Handled = true;
            await viewModel.LoadAsync();
        }
    }

    /// <summary>A click on a group row opens or closes it; it never picks the row, so open and selected cannot be confused.</summary>
    private void OnItemRowClick(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is not { } viewModel || e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        if (FindRow(source)?.Item is ItemSalesViewRow { IsGroup: true } group)
        {
            e.Handled = true;
            viewModel.ToggleGroupCommand.Execute(group);
        }
    }

    private static DataGridRow? FindRow(DependencyObject? node)
    {
        while (node is not null and not DataGridRow)
        {
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }

        return node as DataGridRow;
    }

    private async void OnMovementKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.LoadMovementsAsync();
        }
    }

    private async void OnDateKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.LoadAsync();
        }
    }
}
