using System.Windows;
using System.Text.RegularExpressions;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Login;

namespace Pharmacy.Desktop;

public partial class LoginWindow : Window
{
    public LoginWindow()
    {
        InitializeComponent();

        // What the sign-in screen is actually talking to. An installed terminal has no server, and printing
        // an address nothing listens on would send whoever is debugging it to the wrong place.
        if (AppHost.ServerConfigured)
        {
            ServerLabel.Text = Loc.Instance["login.server"];
            ServerText.Text = AppHost.Config.ApiBaseUrl;
        }
        else
        {
            ServerLabel.Text = Loc.Instance["login.database"];
            ServerText.Text = DatabaseAddress(AppHost.Config.DatabaseConnectionString);
        }

        DataContextChanged += OnDataContextChanged;
        Loaded += async (_, _) =>
        {
            // The tills this terminal offers, read once as the door opens: a picker that fills in after the
            // pharmacist has typed their password is a question asked too late to answer.
            if (ViewModel is { } viewModel)
            {
                await viewModel.LoadRegistersAsync();
            }

            UsernameFocus();
        };
    }

    private LoginViewModel? ViewModel => DataContext as LoginViewModel;

    /// <summary>The database as "host:port", which is what a person can check against the service list.</summary>
    private static string DatabaseAddress(string connectionString)
    {
        var host = Regex.Match(connectionString, @"(?:^|;)\s*Host\s*=\s*([^;]+)", RegexOptions.IgnoreCase).Groups[1].Value.Trim();
        var port = Regex.Match(connectionString, @"(?:^|;)\s*Port\s*=\s*([^;]+)", RegexOptions.IgnoreCase).Groups[1].Value.Trim();
        if (string.IsNullOrWhiteSpace(host))
        {
            return connectionString;
        }

        return string.IsNullOrWhiteSpace(port) ? host + ":5432" : host + ":" + port;
    }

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
        // A password we generated does not get past this point: the shell opens only after it is replaced,
        // and closing the window ends the sign-in rather than skipping it.
        if (session.MustChangePassword)
        {
            var change = AppHost.CreateChangePasswordViewModel(session);
            var window = new ChangePasswordWindow { DataContext = change, Owner = this };
            var changed = false;
            change.Changed += (_, _) =>
            {
                changed = true;
                window.Close();
            };
            window.ShowDialog();

            if (!changed)
            {
                return;
            }
        }

        App.ShowShell(session);
        Close();
    }
}
