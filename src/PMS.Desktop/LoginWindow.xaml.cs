using System.Windows;
using PMS.Desktop.Core.Infrastructure;
using PMS.Desktop.Core.Modules.Login;

namespace PMS.Desktop;

public partial class LoginWindow : Window
{
    public LoginWindow()
    {
        InitializeComponent();
        ServerText.Text = AppHost.Config.ApiBaseUrl;
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => UsernameFocus();
    }

    private LoginViewModel? ViewModel => DataContext as LoginViewModel;

    private void UsernameFocus()
    {
        MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is LoginViewModel previous)
        {
            previous.SignedIn -= OnSignedIn;
        }

        if (e.NewValue is LoginViewModel current)
        {
            current.SignedIn += OnSignedIn;
        }
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.Password = PasswordInput.Password;
        }
    }

    private void OnSignedIn(object? sender, UserSession session)
    {
        App.ShowShell(session);
        Close();
    }
}
