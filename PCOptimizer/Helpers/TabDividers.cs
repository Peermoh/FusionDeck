using System.Windows;
using System.Windows.Controls;

namespace PCOptimizer.Helpers;

/// <summary>Shows a thin divider before every tab in a group except the first visible one.</summary>
public static class TabDividers
{
    public static readonly DependencyProperty ShowProperty =
        DependencyProperty.RegisterAttached("Show", typeof(bool), typeof(TabDividers), new FrameworkPropertyMetadata(false));
    public static bool GetShow(DependencyObject o) => (bool)o.GetValue(ShowProperty);
    public static void SetShow(DependencyObject o, bool v) => o.SetValue(ShowProperty, v);

    public static void Install()
    {
        EventManager.RegisterClassHandler(typeof(RadioButton), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => Update((RadioButton)s)));
    }

    private static bool IsTab(RadioButton r) => r.Style != null && ReferenceEquals(r.Style, Application.Current.TryFindResource("Tab"));

    private static void Update(RadioButton r)
    {
        if (!IsTab(r) || r.Parent is not Panel p) return;
        if (!GetHooked(r)) { SetHooked(r, true); r.IsVisibleChanged += (_, _) => Update(r); }
        bool first = true;
        foreach (var c in p.Children.OfType<RadioButton>().Where(IsTab))
        {
            if (c.Visibility != Visibility.Visible) { SetShow(c, false); continue; }
            SetShow(c, !first);
            first = false;
        }
    }

    private static readonly DependencyProperty HookedProperty =
        DependencyProperty.RegisterAttached("Hooked", typeof(bool), typeof(TabDividers), new PropertyMetadata(false));
    private static bool GetHooked(DependencyObject o) => (bool)o.GetValue(HookedProperty);
    private static void SetHooked(DependencyObject o, bool v) => o.SetValue(HookedProperty, v);
}
