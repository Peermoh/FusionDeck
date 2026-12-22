using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace PCOptimizer.Helpers;

/// <summary>
/// Screen readers announce a control by its automation name. Icon-only buttons, bare switches and text boxes have none,
/// so they were read out as "button" / "check box" / "edit". When a control is shown without a name, this gives it
/// one from its tooltip (or a label next to it) – nothing visible changes.
/// </summary>
public static class AccessibleNames
{
    public static void Register()
    {
        EventManager.RegisterClassHandler(typeof(ButtonBase), FrameworkElement.LoadedEvent, new RoutedEventHandler(Named));
        EventManager.RegisterClassHandler(typeof(TextBox), FrameworkElement.LoadedEvent, new RoutedEventHandler(Named));
        EventManager.RegisterClassHandler(typeof(PasswordBox), FrameworkElement.LoadedEvent, new RoutedEventHandler(Named));
        EventManager.RegisterClassHandler(typeof(Slider), FrameworkElement.LoadedEvent, new RoutedEventHandler(Named));
        EventManager.RegisterClassHandler(typeof(ComboBox), FrameworkElement.LoadedEvent, new RoutedEventHandler(Named));
    }

    static void Named(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el) return;
        try
        {
            if (!string.IsNullOrEmpty(AutomationProperties.GetName(el)) || AutomationProperties.GetLabeledBy(el) != null) return;
            if (el is ContentControl cc && cc.Content is string text && Readable(text)) return; // already read out from its text
            string? name = el.ToolTip as string;
            if (string.IsNullOrWhiteSpace(name) && el.ToolTip is ToolTip { Content: string tip }) name = tip;
            if (string.IsNullOrWhiteSpace(name) && el is ContentControl { Content: TextBlock { Text: var t } } && Readable(t)) name = t;
            if (string.IsNullOrWhiteSpace(name) && el.Tag is string tag && Readable(tag) && tag.Contains(' ')) name = tag;
            if (string.IsNullOrWhiteSpace(name)) name = LabelBefore(el);
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();
            int cut = name.IndexOfAny(['.', '\n', '–']);
            if (cut > 12) name = name[..cut].Trim();          // first phrase only: a name, not the whole help text
            if (name.Length > 80) name = name[..80];
            AutomationProperties.SetName(el, name);
        }
        catch { }
    }

    /// <summary>Plain words – not a lone icon-font glyph (those are private-use characters a reader can't say).</summary>
    static bool Readable(string text) => text.Any(char.IsLetterOrDigit) && !text.All(c => c is >= '\uE000' and <= '\uF8FF' || char.IsWhiteSpace(c));

    /// <summary>The text right before a control in the same row, e.g. "Page animation" in front of its drop-down.</summary>
    static string? LabelBefore(FrameworkElement el)
    {
        if (el.Parent is not Panel panel) return null;
        int i = panel.Children.IndexOf(el);
        for (int k = i - 1; k >= 0 && k >= i - 2; k--)
            if (panel.Children[k] is TextBlock { Text: var t } && Readable(t)) return t;
        return null;
    }
}
