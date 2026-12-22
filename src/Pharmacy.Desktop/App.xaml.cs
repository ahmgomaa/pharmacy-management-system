using System.IO;
using System.Windows;
using Pharmacy.Desktop.Harness;

namespace Pharmacy.Desktop;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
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
    /// Reports a crash that reached the dispatcher, then lets it end the program as it would have.
    /// The screen is whatever was open; the payload carries the exception type and stack only.
    /// </summary>
    private static void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e) =>
        _ = Core.Modules.Admin.TelemetryReporter.UnhandledException(AppHost.Navigation.CurrentId ?? "shell", e.Exception);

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

        // A screen that threw wrote a sidecar and drew a blank frame. That is a red run, not a picture.
        if (ScreenshotHarness.Failures > 0)
        {
            Environment.ExitCode = 1;
            Shutdown(1);
            return;
        }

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
