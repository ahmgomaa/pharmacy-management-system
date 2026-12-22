using System.Windows;
using System.Windows.Controls;

namespace Pharmacy.Desktop.Views.Controls;

/// <summary>
/// The screen template every screen uses: a header block for the document's fields, the main grid,
/// a totals strip under it, and an action row of buttons each showing its F-key.
/// Its look comes from the one theme file, so a screen only supplies content.
/// </summary>
public sealed class ScreenLayout : Control
{
    static ScreenLayout() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(ScreenLayout), new FrameworkPropertyMetadata(typeof(ScreenLayout)));

    public static readonly DependencyProperty HeaderContentProperty =
        DependencyProperty.Register(nameof(HeaderContent), typeof(object), typeof(ScreenLayout));

    public static readonly DependencyProperty MainContentProperty =
        DependencyProperty.Register(nameof(MainContent), typeof(object), typeof(ScreenLayout));

    public static readonly DependencyProperty TotalsContentProperty =
        DependencyProperty.Register(nameof(TotalsContent), typeof(object), typeof(ScreenLayout));

    public static readonly DependencyProperty ActionContentProperty =
        DependencyProperty.Register(nameof(ActionContent), typeof(object), typeof(ScreenLayout));

    public object? HeaderContent
    {
        get => GetValue(HeaderContentProperty);
        set => SetValue(HeaderContentProperty, value);
    }

    public object? MainContent
    {
        get => GetValue(MainContentProperty);
        set => SetValue(MainContentProperty, value);
    }

    public object? TotalsContent
    {
        get => GetValue(TotalsContentProperty);
        set => SetValue(TotalsContentProperty, value);
    }

    public object? ActionContent
    {
        get => GetValue(ActionContentProperty);
        set => SetValue(ActionContentProperty, value);
    }
}
