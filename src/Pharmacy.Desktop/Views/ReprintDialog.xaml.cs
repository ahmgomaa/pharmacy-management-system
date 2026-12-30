using System.Windows;

namespace Pharmacy.Desktop.Views;

/// <summary>
/// Asks which invoice to reprint. The number is the whole input: the sheet itself comes back from the
/// terminal's own tables, so this dialog decides nothing about what the receipt says.
/// </summary>
public partial class ReprintDialog : Window
{
    public ReprintDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => InvoiceBox.Focus();
    }

    /// <summary>The invoice number the pharmacist typed, once Print is pressed.</summary>
    public string InvoiceNumber => InvoiceBox.Text.Trim();

    private void OnPrint(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(InvoiceNumber))
        {
            InvoiceBox.Focus();
            return;
        }

        DialogResult = true;
    }
}
