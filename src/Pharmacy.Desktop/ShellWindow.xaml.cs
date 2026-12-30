using System.Windows;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Shell;

namespace Pharmacy.Desktop;

public partial class ShellWindow : Window
{
    private readonly System.Windows.Threading.DispatcherTimer _idleTimer;

    public ShellWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += OnClosed;

        // One beat a second, the same beat as the clock in the status band. The window is the only thing that
        // knows whether somebody is still at the till, so the window is what asks.
        _idleTimer = new System.Windows.Threading.DispatcherTimer(
            TimeSpan.FromSeconds(1),
            System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => CheckIdle(),
            Dispatcher);
    }

    private ShellViewModel? ViewModel => DataContext as ShellViewModel;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel?.Start();

        if (ViewModel is not null)
        {
            _idleTimer.Start();
        }
    }

    /// <summary>
    /// security.session_idle_timeout_minutes was seeded and read by nothing, so a till left open stayed signed
    /// in. The session now ends where the person left it. A capture never signs itself out: it is a run of
    /// frames with nobody at the keyboard, and closing the window mid-run would photograph nothing.
    /// </summary>
    private void CheckIdle()
    {
        if (App.IsCapture || ViewModel is not { Idle.HasExpired: true })
        {
            return;
        }

        _idleTimer.Stop();
        App.SignOutForIdleness();
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        ViewModel?.Touch();
        base.OnPreviewKeyDown(e);
    }

    protected override void OnPreviewMouseDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        ViewModel?.Touch();
        base.OnPreviewMouseDown(e);
    }

    protected override void OnPreviewMouseWheel(System.Windows.Input.MouseWheelEventArgs e)
    {
        ViewModel?.Touch();
        base.OnPreviewMouseWheel(e);
    }

    /// <summary>Opens one drop-down of the menu bar, used by the screenshot harness.</summary>
    public void OpenMenu(int index)
    {
        if (MainMenu.Items.Count > index && MainMenu.Items[index] is System.Windows.Controls.MenuItem item)
        {
            item.IsSubmenuOpen = true;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _idleTimer.Stop();
        ViewModel?.Dispose();
    }

    private void OnToggleLanguage(object sender, RoutedEventArgs e) => Loc.Instance.Toggle();
}
