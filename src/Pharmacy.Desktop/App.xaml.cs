using System.IO;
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
            RunScreenshotHarness(ScreenshotHarness.ResolveOutputDirectory(e.Args));
            return;
        }

        ShowLogin();
    }

    /// <summary>
    /// Runs the screenshot harness and closes the application afterwards. The harness awaits on this
    /// thread, so blocking here on the task would deadlock the first await that really goes
    /// asynchronous and leave the process alive with nothing capturing; the dispatcher keeps pumping
    /// instead, and a watchdog stops a run that wedges rather than holding the CI runner for its
    /// whole timeout.
    /// </summary>
    private void RunScreenshotHarness(string directory)
    {
        var harness = ScreenshotHarness.RunAsync(directory);

        var watchdog = new System.Windows.Threading.DispatcherTimer(
            TimeSpan.FromMinutes(8),
            System.Windows.Threading.DispatcherPriority.Normal,
            (_, _) =>
            {
                File.WriteAllText(Path.Combine(directory, "timeout.txt"),
                    "The screenshot run did not finish within eight minutes and was stopped.");
                Shutdown();
            },
            Dispatcher);
        watchdog.Start();

        if (!harness.IsCompleted && SynchronizationContext.Current is not null)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            harness.ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
        else
        {
            harness.GetAwaiter().GetResult();
        }

        watchdog.Stop();
        Shutdown();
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
