using System.Windows;

namespace Pharmacy.Desktop.Views;

/// <summary>
/// The import screen in a window of its own, for the paths that open it as a dialog. The screen is
/// <see cref="ProductImportView"/>: one control, so the dialog and the menu item cannot drift apart.
/// </summary>
public partial class ProductImportWindow : Window
{
    public ProductImportWindow()
    {
        InitializeComponent();
        Import.CloseRequested += (_, _) => Close();
    }
}
