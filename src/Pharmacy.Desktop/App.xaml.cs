using System.IO;
using System.Windows;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Harness;

namespace Pharmacy.Desktop;

public partial class App : System.Windows.Application
{
    /// <summary>
    /// Where the harness is writing, when it is running. Set only in screenshot mode, so the handler
    /// below knows a crash belongs to a capture that must carry on rather than to a pharmacist's session.
    /// </summary>
    private static string? HarnessDirectory { get; set; }

    /// <summary>
    /// Whether this process is a screenshot run. A capture has nobody at the keyboard, so the idle timeout does
    /// not end its sessions: the frames are the proof, and a window that closed itself mid-run proves nothing.
    /// </summary>
    public static bool IsCapture { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        // Three doors, one file. An exception on the dispatcher is the one that closes the window; the other
        // two are a thread that dies and a task nobody awaited, and both used to vanish without a trace.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
            {
                CrashLog.Write(exception, "background thread");
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            CrashLog.Write(args.Exception, "unobserved task");
            args.SetObserved();
        };

        // The portable copy carries its own database engine and has to have it running before any screen asks
        // the database anything. Everything after that is the same program: the harness, or the sign-in screen.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _ = StartAsync(e.Args);
    }

    private async Task StartAsync(string[] args)
    {
        var engine = AppHost.PrepareEngine();
        try
        {
            if (engine is not null)
            {
                var setup = new FirstRunWindow(engine, AppHost.Loc);
                setup.Show();

                var connectionString = await setup.PrepareAsync(args);
                setup.Close();

                AppHost.Initialize(connectionString);

                // The engine chose its port at this first run, and the terminal has to remember it: anything that
                // reads the settings file instead of the running configuration would otherwise look for a
                // database on the built-in default port, where there is nothing to answer.
                var settings = new Core.Modules.Admin.ClientSettingsStore();
                var terminal = settings.Load();
                if (!string.Equals(terminal.DatabaseConnectionString, connectionString, StringComparison.Ordinal))
                {
                    settings.TrySave(terminal with { DatabaseConnectionString = connectionString }, out _);
                }
            }
            else
            {
                AppHost.Initialize();
            }
        }
        catch (Exception exception)
        {
            // A first run that cannot finish says what stopped it, in the program's own words, and leaves the
            // folders it made in place: the next launch carries on from there instead of starting again.
            var reason = exception.GetBaseException().ToString();
            if (engine is not null)
            {
                // A connection that was refused says nothing about why: whether the engine was up, and on which
                // port, is the difference between a wrong address and an engine that stopped.
                var target = AppHost.Config.DatabaseConnectionString;
                if (!string.IsNullOrWhiteSpace(engine.Settings.SuperuserPassword))
                {
                    target = target.Replace("Password=" + engine.Settings.SuperuserPassword, "Password=[redacted]",
                        StringComparison.Ordinal);
                }

                reason = $"engine port {engine.Settings.Port}, provisioned {engine.Settings.Provisioned}, "
                    + $"answering {await engine.IsAnsweringAsync(CancellationToken.None)}, "
                    + $"the screens use {target}"
                    + Environment.NewLine + reason;
            }
            var logDirectory = AppHost.Engine?.LogDir ?? AppContext.BaseDirectory;
            try
            {
                Directory.CreateDirectory(logDirectory);
                File.WriteAllText(Path.Combine(logDirectory, "startup-error.txt"), reason);
            }
            catch (IOException)
            {
                // If the reason cannot be written down it is still shown, and the run still stops here.
            }

            // A capture has nobody to dismiss a message box, so the reason goes where the workflow reads it.
            if (args.Contains("--screenshots", StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    File.WriteAllText(
                        Path.Combine(ScreenshotHarness.ResolveOutputDirectory(args), "startup-error.txt"), reason);
                }
                catch (IOException)
                {
                    // Nothing more to do: the log above already has it.
                }

                Shutdown(1);
                return;
            }

            MessageBox.Show(
                exception.GetBaseException().Message,
                AppHost.Loc.IsArabic ? "إعداد البرنامج" : "Setting up the program",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        if (args.Contains("--screenshots", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            RunScreenshotHarness(ScreenshotHarness.ResolveOutputDirectory(args));
            return;
        }

        ShutdownMode = ShutdownMode.OnLastWindowClose;
        ShowLogin();
    }

    /// <summary>
    /// Reports a crash that reached the dispatcher, then lets it end the program as it would have.
    /// The screen is whatever was open; the payload carries the exception type and stack only.
    /// </summary>
    private static void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        _ = Core.Modules.Admin.TelemetryReporter.UnhandledException(AppHost.Navigation.CurrentId ?? "shell", e.Exception);

        // In a capture, one screen must never end the run: the exception is written where the workflow
        // looks for a failed screen, and the harness goes on to the next one. A person's session is
        // left to end as it would have, because swallowing a crash in front of a pharmacist is worse.
        if (HarnessDirectory is { } directory)
        {
            try
            {
                File.AppendAllText(Path.Combine(directory, "error.txt"),
                    e.Exception.ToString() + Environment.NewLine);
            }
            catch (IOException)
            {
                // Nothing useful left to do if the file cannot be written; the run still continues.
            }

            e.Handled = true;
            return;
        }

        // A person's session: write it down, show them where it is, and keep the program open. Closing silently
        // in front of a pharmacist is the worst of the options - they lose the till, and we lose the reason.
        var logPath = CrashLog.Write(e.Exception, AppHost.Navigation.CurrentId ?? "shell");

        // The screen that threw shows the failure in its own frame; the rest of the program stays usable.
        try
        {
            AppHost.Navigation.ShowFailure(null, e.Exception);
        }
        catch (Exception)
        {
            // If even that fails, the message below still tells the person where the log is.
        }
        var message = e.Exception.GetBaseException().Message;
        var heading = AppHost.Loc.IsArabic ? "حدث خطأ" : "Something went wrong";
        var body = AppHost.Loc.IsArabic
            ? $"يمكنك متابعة العمل. تم حفظ التفاصيل في:\n{logPath}"
            : $"You can carry on working. The details were saved to:\n{logPath}";

        MessageBox.Show($"{message}\n\n{body}", heading, MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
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
        HarnessDirectory = directory;
        IsCapture = true;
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

    /// <summary>
    /// The engine this program started is stopped with it: a closed program must not leave a database running
    /// on the machine that nobody is watching.
    /// </summary>
    protected override void OnExit(ExitEventArgs e)
    {
        if (AppHost.Engine is { } engine)
        {
            try
            {
                engine.StopAsync().Wait(TimeSpan.FromSeconds(20));
            }
            catch (Exception)
            {
                // Closing is not the moment to argue with a database that will not stop.
            }
        }

        base.OnExit(e);
    }

    /// <summary>
    /// The idle timeout ended the session: the session goes, every shell closes, and the sign-in card comes back
    /// so the next person at the till has to prove who they are. The database session follows through
    /// SessionBinder, so nothing a screen does next can still be that person's.
    /// </summary>
    public static void SignOutForIdleness()
    {
        AppHost.Sessions.Clear();

        foreach (var shell in Current.Windows.OfType<ShellWindow>().ToList())
        {
            shell.Close();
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
