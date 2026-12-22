using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pharmacy.Desktop.Core.Navigation;

namespace Pharmacy.Desktop;

/// <summary>
/// Shows a screen's failure where the screen was, from inside the screen. A view that reads on activation can
/// still meet a database or a server that is not there, and the person has to see that in the frame they were
/// looking at rather than lose the window.
/// </summary>
public static class ScreenFailures
{
    public static void Show(FrameworkElement view, Exception exception, string? screenId = null)
    {
        var failure = ScreenFailureViewModel.For(screenId ?? view.GetType().Name, exception);

        // The shell hosts every screen in one ContentControl; replacing its content puts the failure exactly
        // where the screen was, with the menu and the rest of the program still around it.
        if (FindHost(view) is { } host)
        {
            host.Content = failure;
        }
    }

    private static ContentControl? FindHost(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is ContentControl control && control.Content is FrameworkElement)
            {
                return control;
            }

            element = element is FrameworkElement fe ? fe.Parent ?? VisualTreeHelper.GetParent(fe) : null;
        }

        return null;
    }
}
