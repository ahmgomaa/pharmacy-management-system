using System.Windows;
using Pharmacy.Desktop.Harness;

namespace Pharmacy.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppHost.Initialize();

        if (e.Args.Contains("--screenshots", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var directory = ScreenshotHarness.ResolveOutputDirectory(e.Args);
            ScreenshotHarness.RunAsync(directory).GetAwaiter().GetResult();
            Shutdown();
            return;
        }

        ShowLogin();
    }

    public static void ShowLogin()
    {
        var window = new LoginWindow { DataContext = AppHost.CreateLoginViewModel() };
        window.Show();
    }

    public static void ShowShell(Core.Infrastructure.UserSession session)
    {
        var window = new ShellWindow { DataContext = AppHost.CreateShellViewModel(session) };
        window.Show();
    }
}
