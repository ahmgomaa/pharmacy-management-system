using System.Windows;
using System.Windows.Controls;
using Pharmacy.Desktop.Core.Modules.Login;

namespace Pharmacy.Desktop;

/// <summary>
/// Shown instead of the shell when the password the installer generated has not been replaced yet. There is
/// no cancel: closing it ends the sign-in rather than letting the person past it.
/// </summary>
public partial class ChangePasswordWindow : Window
{
    public ChangePasswordWindow()
    {
        InitializeComponent();
    }

    private ChangePasswordViewModel? ViewModel => DataContext as ChangePasswordViewModel;

    private void OnCurrentChanged(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.CurrentPassword = CurrentInput.Password;
        }
    }

    private void OnNewChanged(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.NewPassword = NewInput.Password;
        }
    }

    private void OnConfirmChanged(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.ConfirmPassword = ConfirmInput.Password;
        }
    }
}
