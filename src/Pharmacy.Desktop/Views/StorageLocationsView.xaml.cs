using System.Windows;
using System.Windows.Input;
using Pharmacy.Desktop.Core.Modules.BasicData;

namespace Pharmacy.Desktop.Views;

public partial class StorageLocationsView
{
    public StorageLocationsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MasterListViewModel<StorageLocationRow> viewModel)
            {
                viewModel.EditRequested -= OnEditRequested;
                viewModel.EditRequested += OnEditRequested;
            }
        };
    }

    private void OnSearchIconClick(object sender, RoutedEventArgs e) => SearchBox.Focus();

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is MasterListViewModel<StorageLocationRow> viewModel)
        {
            e.Handled = true;
            viewModel.SearchCommand.Execute(null);
        }
    }

    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MasterListViewModel<StorageLocationRow> viewModel)
        {
            viewModel.EditCommand.Execute(null);
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MasterListViewModel<StorageLocationRow> viewModel)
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
            case Key.F3:
                e.Handled = true;
                viewModel.NewCommand.Execute(null);
                break;
            case Key.F4:
                e.Handled = true;
                viewModel.EditCommand.Execute(null);
                break;
            case Key.F5:
                e.Handled = true;
                viewModel.RefreshCommand.Execute(null);
                break;
            case Key.F6:
                e.Handled = true;
                viewModel.DeactivateCommand.Execute(null);
                break;
        }
    }

    private void OnEditRequested(MasterEditViewModel editor)
    {
        var dialog = new MasterDialog { Owner = Window.GetWindow(this), DataContext = editor };
        dialog.ShowDialog();
    }
}
