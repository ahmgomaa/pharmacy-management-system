using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using Pharmacy.Desktop.Core.Modules.Products;

namespace Pharmacy.Desktop.Views;

public partial class ProductImportWindow : Window
{
    public ProductImportWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ProductImportViewModel viewModel)
            {
                viewModel.FileRequested += ChooseFile;
                viewModel.SaveNeedsListRequested += SaveNeedsList;
            }
        };
    }

    private ProductImportViewModel? ViewModel => DataContext as ProductImportViewModel;

    private void ChooseFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Items file",
            Filter = "Spreadsheets (*.csv;*.xlsx)|*.csv;*.xlsx|CSV (*.csv)|*.csv|Excel workbook (*.xlsx)|*.xlsx",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            ViewModel?.SetFile(dialog.FileName);
        }
    }

    /// <summary>Writes the rows that need a pack size as a file he can open in a spreadsheet.</summary>
    private void SaveNeedsList()
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Items that need a pack size",
            FileName = "items-needing-a-pack-size.csv",
            Filter = "CSV (*.csv)|*.csv",
            DefaultExt = ".csv"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            System.IO.File.WriteAllText(dialog.FileName, viewModel.BuildNeedsListCsv());
            viewModel.SetStatus(string.Format("Saved {0} rows to {1}", viewModel.NeedsRows.Count, dialog.FileName));
        }
        catch (Exception exception)
        {
            viewModel.SetStatus(exception.GetBaseException().Message);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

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
                await viewModel.PreviewAsync();
                break;
            case Key.F9:
                e.Handled = true;
                await viewModel.ImportAsync();
                break;
            case Key.Escape:
                e.Handled = true;
                Close();
                break;
        }
    }
}
