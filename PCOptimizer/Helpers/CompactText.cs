using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PCOptimizer.Helpers;

/// <summary>
/// Long grey help paragraphs on the pages show two lines with "…"; clicking (or hovering) shows the rest.
/// Pages stay calm, and nothing is lost. Off in Settings → General. Text inside expanders and dialogs is left alone.
/// </summary>
public static class CompactText
{
    private const int MinLength = 150;

    public static void Install() =>
        EventManager.RegisterClassHandler(typeof(TextBlock), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!Services.AppSettings.Current.ShortExplanations || sender is not TextBlock t) return;
        if (t.Tag as string == "compact" || t.TextWrapping == TextWrapping.NoWrap) return;
        if (!ReferenceEquals(t.Style, Application.Current.TryFindResource("Sub"))) return;
        if (t.Text.Length < MinLength) return;
        if (Window.GetWindow(t) is not MainWindow) return;
        for (DependencyObject? p = t; p != null; p = VisualTreeHelper.GetParent(p) ?? LogicalTreeHelper.GetParent(p))
            if (p is Expander or ToolTip or Popup or ListBoxItem) return;

        t.Tag = "compact";
        double line = double.IsNaN(t.LineHeight) || t.LineHeight <= 0 ? t.FontSize * 1.4 : t.LineHeight;
        t.MaxHeight = line * 2 + 2;
        t.TextTrimming = TextTrimming.WordEllipsis;
        t.Cursor = Cursors.Hand;
        t.ToolTip = new ToolTip { Content = new TextBlock { Text = t.Text, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 } };
        t.MouseLeftButtonUp += (_, _) =>
        {
            bool open = double.IsInfinity(t.MaxHeight);
            t.MaxHeight = open ? line * 2 + 2 : double.PositiveInfinity;
            t.ToolTip = open ? new ToolTip { Content = new TextBlock { Text = t.Text, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 } } : null;
        };
    }
}
