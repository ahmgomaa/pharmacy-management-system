using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Expenses;

namespace Pharmacy.Desktop.Views;

public partial class ExpensesView : UserControl
{
    public ExpensesView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ExpensesViewModel viewModel)
            {
                viewModel.EditRequested += OnEditRequested;
            }
        };

        Loaded += async (_, _) =>
        {
            if (DataContext is ExpensesViewModel viewModel)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private ExpensesViewModel? ViewModel => DataContext as ExpensesViewModel;

    private async void OnEditRequested(object? sender, ExpenseRowDto? existing)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var categories = await viewModel.CategoriesAsync();
        var containers = await viewModel.ContainersAsync();
        var editor = new ExpenseEditViewModel(viewModel.Api, Loc.Instance, categories, containers, existing,
            viewModel.Writer);
        var dialog = new ExpenseDialog { DataContext = editor, Owner = Window.GetWindow(this) };

        var accepted = dialog.ShowDialog() == true;
        if (accepted)
        {
            await viewModel.LoadAsync();
        }
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.F3:
                e.Handled = true;
                viewModel.NewExpense();
                break;
            case Key.F4:
                e.Handled = true;
                await viewModel.EditSelectedAsync();
                break;
            case Key.F5:
                e.Handled = true;
                await viewModel.LoadAsync();
                break;
        }
    }

    private async void OnFilterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.LoadAsync();
        }
    }

    private async void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ExpensesGrid.SelectedItem is ExpenseRow row && ViewModel is { } viewModel)
        {
            viewModel.Selected = row;
            await viewModel.EditSelectedAsync();
        }
    }
}
