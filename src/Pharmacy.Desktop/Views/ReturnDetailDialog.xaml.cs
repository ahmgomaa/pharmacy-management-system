using System.Windows;
using System.Windows.Input;

namespace Pharmacy.Desktop.Views;

public partial class ReturnDetailDialog : Window
{
    public ReturnDetailDialog() => InitializeComponent();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.F9 or Key.Enter)
        {
            e.Handled = true;
            Close();
        }
    }
}
