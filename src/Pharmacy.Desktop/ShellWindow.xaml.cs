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

    private void OnClosed(object? sender, EventArgs e) => ViewModel?.Dispose();

    private void OnToggleLanguage(object sender, RoutedEventArgs e) => Loc.Instance.Toggle();
}
