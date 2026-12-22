using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace PCOptimizer.Helpers;

/// <summary>
/// Clicking anywhere on a list row that has a tick box ticks it – not only the small box itself.
/// Works for every list in the app: clicks on buttons, boxes, text fields or drop-downs inside the row keep
/// their own meaning. The tick box gets a real click, so whatever it does when clicked still happens.
/// </summary>
public static class RowClick
{
    private static readonly MethodInfo? OnClick = typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
    private static ListBoxItem? _downOn;

    /// <summary>
    /// Set on a list whose row click means "show details" or whose box is an on/off switch that changes the PC:
    /// there a row click only selects, and the box must be clicked itself (so reading a row never ticks or switches anything).
    /// </summary>
    public static readonly DependencyProperty OffProperty =
        DependencyProperty.RegisterAttached("Off", typeof(bool), typeof(RowClick), new PropertyMetadata(false));
    public static bool GetOff(DependencyObject o) => (bool)o.GetValue(OffProperty);
    public static void SetOff(DependencyObject o, bool v) => o.SetValue(OffProperty, v);

    public static void Install()
    {
        EventManager.RegisterClassHandler(typeof(ListBoxItem), UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler((s, _) => _downOn = s as ListBoxItem), true);
        EventManager.RegisterClassHandler(typeof(ListBoxItem), UIElement.PreviewMouseLeftButtonUpEvent,
            new MouseButtonEventHandler(OnUp), true);
    }

    private static void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem item || !ReferenceEquals(_downOn, item)) return;
        _downOn = null;
        if (ItemsControl.ItemsControlFromItemContainer(item) is { } owner && GetOff(owner)) return;
        if(item.DataContext is Services.FoundFile && ItemsControl.ItemsControlFromItemContainer(item) is ListBox {Name:"FileList"})return;
        // a click on something that already reacts to clicks: leave it alone
        for (var d = e.OriginalSource as DependencyObject; d != null && d != item; d = Parent(d))
            if (d is ButtonBase or TextBoxBase or PasswordBox or ComboBox or Slider or ScrollBar or Thumb or Hyperlink) return;
        var box = FindCheckBox(item);
        if (box == null || !box.IsEnabled || !box.IsVisible) return;
        OnClick?.Invoke(box, null); // toggles and raises Click, exactly like clicking the box
    }

    private static DependencyObject? Parent(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    private static CheckBox? FindCheckBox(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is CheckBox cb) return cb;
            if (c is ListBox) continue; // a list inside the row has its own rows
            if (FindCheckBox(c) is { } found) return found;
        }
        return null;
    }
}
