using System.Windows;

namespace Pharmacy.Desktop.Views;

/// <summary>
/// Asks which invoice is being corrected. The number is the whole input: the sale itself is read back from the
/// terminal's own tables, so this dialog decides nothing about what the till then shows.
/// </summary>
public partial class EditInvoiceDialog : Window
{
    public EditInvoiceDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => InvoiceBox.Focus();
    }

    /// <summary>The invoice number the pharmacist typed, once Open is pressed.</summary>
    public string InvoiceNumber => InvoiceBox.Text.Trim();

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(InvoiceNumber))
        {
            InvoiceBox.Focus();
            return;
        }

        DialogResult = true;
    }
}
