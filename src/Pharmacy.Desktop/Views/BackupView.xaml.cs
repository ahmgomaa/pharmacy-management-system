using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Backup;

namespace Pharmacy.Desktop.Views;

public partial class BackupView : UserControl
{
    public BackupView()
    {
        InitializeComponent();

        if (DataContext is BackupViewModel viewModel)
        {
            Wire(viewModel);
        }

        DataContextChanged += (_, _) =>
        {
            if (DataContext is BackupViewModel changed)
            {
                Wire(changed);
            }
        };

        Loaded += async (_, _) =>
        {
            if (DataContext is BackupViewModel viewModel)
            {
                await viewModel.LoadAsync();
            }
        };
    }

    private BackupViewModel? ViewModel => DataContext as BackupViewModel;

    private void Wire(BackupViewModel viewModel)
    {
        viewModel.PickFolder = () =>
        {
            var dialog = new OpenFolderDialog
            {
                Title = Loc.Instance["backup.folder"],
                Multiselect = false
            };

            if (!string.IsNullOrWhiteSpace(viewModel.Folder) && System.IO.Directory.Exists(viewModel.Folder))
            {
                dialog.InitialDirectory = viewModel.Folder;
            }

            return dialog.ShowDialog() == true ? dialog.FolderName : null;
        };

        viewModel.ConfirmRestore = preview => MessageBox.Show(
            viewModel.DescribeRestore(preview),
            Loc.Instance["backup.confirm.title"],
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private async void OnBrowse(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        viewModel.Pick();
        await viewModel.SaveSettingsAsync();
    }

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
            case Key.F9:
                e.Handled = true;
                await viewModel.CreateBackupAsync();
                break;
            case Key.F8:
                e.Handled = true;
                await viewModel.RestoreAsync();
                break;
        }
    }
}
