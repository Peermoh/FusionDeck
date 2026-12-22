using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PCOptimizer.Controls;

/// <summary>
/// A small "?" in a circle. Hover (or focus) shows the full explanation, so pages keep one short line
/// and the longer text stays one hover away. Screen readers get the text as the help text.
/// Usage in XAML: &lt;c:HelpTip Text="…"/&gt;; in code: new HelpTip { Text = "…" }.
/// </summary>
public class HelpTip : Border
{
    bool hot;

    /// <summary>The explanation shown on hover / focus (empty hides the "?").</summary>
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(HelpTip),
        new PropertyMetadata("", (d, e) => ((HelpTip)d).Apply((string?)e.NewValue ?? "")));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value ?? "");
    }

    void Apply(string text)
    {
        var tip = new ToolTip { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 } };
        ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetHelpText(this, text);
        Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    public HelpTip()
    {
        Width = Height = 16;
        CornerRadius = new CornerRadius(8);
        Visibility = Visibility.Collapsed;
        BorderThickness = new Thickness(1.2);
        Margin = new Thickness(6, 0, 0, 0);
        VerticalAlignment = VerticalAlignment.Center;
        Cursor = Cursors.Help;
        Focusable = true;
        Background = Brushes.Transparent;
        SetResourceReference(BorderBrushProperty, "SubTextBrush");
        ToolTipService.SetShowDuration(this, 30000);
        ToolTipService.SetInitialShowDelay(this, 150);
        System.Windows.Automation.AutomationProperties.SetName(this, "Help");
        MouseEnter += (_, _) => { hot = true; SetResourceReference(BorderBrushProperty, "AccentBrush"); InvalidateVisual(); };
        MouseLeave += (_, _) => { hot = false; SetResourceReference(BorderBrushProperty, "SubTextBrush"); InvalidateVisual(); };
        // keyboard: focus opens the tip, like hover
        FocusVisualStyle = TryFindResource("FocusRing") as Style;
        GotKeyboardFocus += (_, _) => { if (ToolTip is ToolTip t) { t.PlacementTarget = this; t.IsOpen = true; } };
        LostKeyboardFocus += (_, _) => { if (ToolTip is ToolTip t) t.IsOpen = false; };
    }

    // The "?" is drawn, not a child TextBlock, so report exports that read a page's text don't pick it up.
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var brush = TryFindResource(hot ? "AccentBrush" : "SubTextBrush") as Brush ?? Brushes.Gray;
        var ft = new FormattedText("?", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 10.5, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(ft, new Point((ActualWidth - ft.Width) / 2, (ActualHeight - ft.Height) / 2));
    }

    /// <summary>A title followed by a (?) tip, on one line.</summary>
    internal static StackPanel With(UIElement title, string help)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(title);
        p.Children.Add(new HelpTip { Text = help });
        return p;
    }
}
