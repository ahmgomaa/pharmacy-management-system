using System.Windows;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Shell;

namespace Pharmacy.Desktop;

public partial class ShellWindow : Window
{
    public ShellWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private ShellViewModel? ViewModel => DataContext as ShellViewModel;

    private void OnLoaded(object sender, RoutedEventArgs e) => ViewModel?.Start();

    /// <summary>Opens one drop-down of the menu bar, used by the screenshot harness.</summary>
    public void OpenMenu(int index)
    {
        if (MainMenu.Items.Count > index && MainMenu.Items[index] is System.Windows.Controls.MenuItem item)
        {
            item.IsSubmenuOpen = true;
        }
    }

    private void OnClosed(object? sender, EventArgs e) => ViewModel?.Dispose();

    private void OnToggleLanguage(object sender, RoutedEventArgs e) => Loc.Instance.Toggle();
}
