using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Pharmacy.Desktop.Core.Modules.Products;

namespace Pharmacy.Desktop.Views;

/// <summary>
/// The import screen. It is a screen inside the shell, reachable from Inventory, and the same control is
/// hosted in a window for the paths that open it that way. The view owns the two file dialogs and the keys;
/// the view model owns the list, the counts and the write.
/// </summary>
public partial class ProductImportView : UserControl
{
    /// <summary>
    /// Whether the Close buttons are shown. A window closes; a screen in the shell is left by picking
    /// another screen, so it has nothing to close.
    /// </summary>
    public static readonly DependencyProperty ShowCloseButtonProperty =
        DependencyProperty.Register(nameof(ShowCloseButton), typeof(bool), typeof(ProductImportView),
            new PropertyMetadata(false));

    public ProductImportView()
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

    /// <summary>Raised when the person closes the screen; a hosting window closes itself.</summary>
    public event EventHandler? CloseRequested;

    public bool ShowCloseButton
    {
        get => (bool)GetValue(ShowCloseButtonProperty);
        set => SetValue(ShowCloseButtonProperty, value);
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

        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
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

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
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

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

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
            case Key.Escape when ShowCloseButton:
                e.Handled = true;
                CloseRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }
}
