using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCOptimizer.Helpers;

/// <summary>
/// Shared pieces for the "inside" list pages (startup apps, services, files, programs …), so every list page
/// looks the same: a grey hint in empty search boxes, coloured advice pills, glass row icons, column headers
/// and a framed list card.
/// </summary>
public static class ListUi
{
    internal enum Tone { Neutral, Good, Warn, Bad, Accent }

    // ---- grey hint in an empty text box ------------------------------------------------------------------

    /// <summary>Grey text shown inside an empty text box (drawn by the TextBox template in App.xaml).</summary>
    public static readonly DependencyProperty HintProperty =
        DependencyProperty.RegisterAttached("Hint", typeof(string), typeof(ListUi), new PropertyMetadata(""));
    public static string GetHint(DependencyObject o) => (string)o.GetValue(HintProperty);
    public static void SetHint(DependencyObject o, string v) => o.SetValue(HintProperty, v);

    /// <summary>
    /// Called once at start-up: a single-line text box with no hint of its own uses its tooltip as the hint,
    /// so search boxes are never shown as an empty unexplained field.
    /// </summary>
    internal static void UseTooltipsAsHints()
    {
        EventManager.RegisterClassHandler(typeof(TextBox), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is TextBox t && !t.AcceptsReturn && string.IsNullOrEmpty(GetHint(t)) && t.ToolTip is string tip && tip.Length is > 0 and < 60)
                SetHint(t, tip);
        }));
    }

    // ---- pills ---------------------------------------------------------------------------------------------

    static Color ToneColor(Tone tone) => tone switch
    {
        Tone.Good => Res("GoodBrush", Color.FromRgb(0x4A, 0xDE, 0x80)),
        Tone.Warn => Res("WarnBrush", Color.FromRgb(0xF5, 0xB0, 0x4A)),
        Tone.Bad => Res("BadBrush", Color.FromRgb(0xF8, 0x71, 0x71)),
        Tone.Accent => Res("AccentLightBrush", Color.FromRgb(0x9D, 0xA9, 0xFF)),
        _ => Res("SubTextBrush", Color.FromRgb(0xB4, 0xB8, 0xD0)),
    };

    static Color Res(string key, Color fallback) =>
        Application.Current?.TryFindResource(key) is SolidColorBrush b ? b.Color : fallback;

    /// <summary>A small rounded label: coloured text on a faint wash of the same colour (keeps text contrast high).</summary>
    internal static Border Pill(string text, Tone tone = Tone.Neutral, double fontSize = 12.5)
    {
        var c = ToneColor(tone);
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x2E, c.R, c.G, c.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, c.R, c.G, c.B)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 3, 10, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text, FontSize = fontSize, FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(c), TextWrapping = TextWrapping.Wrap,
            },
        };
    }

    // ---- icons ---------------------------------------------------------------------------------------------

    /// <summary>A glass picture (see GlassArt) at the given size, for list rows and side cards.</summary>
    internal static Image Glass(string name, double size = 36)
    {
        var font = Application.Current?.TryFindResource("IconFont") as FontFamily ?? new FontFamily("Segoe Fluent Icons");
        var img = new Image { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center, Stretch = Stretch.Uniform };
        try { img.Source = GlassArt.Tile(name, null, "", font); } catch { /* a picture that cannot be drawn is skipped */ }
        return img;
    }

    /// <summary>A round letter badge (first letter of a name) for rows that have no real icon, e.g. a program.</summary>
    internal static Border Letter(string name, double size = 36)
    {
        var letter = string.IsNullOrWhiteSpace(name) ? "?" : name.Trim()[0].ToString().ToUpperInvariant();
        int h = 0; foreach (var ch in name ?? "") h = h * 31 + ch;
        string[] names = ["gauge", "fan", "rocket", "shield", "game", "wifi", "chart", "battery", "bulb", "monitor"];
        var (a, b) = GlassArt.ColorsOf(names[Math.Abs(h % names.Length)]);
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.28),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new LinearGradientBrush(a, b, 45),
            Child = new TextBlock
            {
                Text = letter, FontSize = size * 0.46, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    // ---- headers and cards ---------------------------------------------------------------------------------

    /// <summary>Upper-case, spaced, grey column title as used over the tables in the mock-ups.</summary>
    internal static TextBlock ColumnTitle(string text) => new()
    {
        Text = text.ToUpperInvariant(), FontSize = 11.5, FontWeight = FontWeights.SemiBold,
        Foreground = Application.Current?.TryFindResource("SubTextBrush") as Brush ?? Brushes.Gray,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A framed card in the page style (card colour, thin border, large radius).</summary>
    internal static Border Card(UIElement child, Thickness? padding = null)
    {
        var b = new Border { Child = child, Padding = padding ?? new Thickness(18), BorderThickness = new Thickness(1) };
        b.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        b.SetResourceReference(Border.CornerRadiusProperty, "CardRadius");
        return b;
    }

    /// <summary>"Name …… value" row for a details side card.</summary>
    internal static Grid InfoRow(string label, string value, Tone tone = Tone.Neutral)
    {
        var g = new Grid { Margin = new Thickness(0, 7, 0, 7) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var l = new TextBlock { Text = label, Margin = new Thickness(0, 0, 12, 0) };
        l.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        var v = new TextBlock { Text = value, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.Wrap };
        if (tone == Tone.Neutral) v.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        else v.Foreground = new SolidColorBrush(ToneColor(tone));
        Grid.SetColumn(v, 1);
        g.Children.Add(l); g.Children.Add(v);
        return g;
    }

    // ---- "active" and "take a look" markers ----------------------------------------------------------------

    /// <summary>A small green "✓ Active" pill (or any other text) for the option, mode or card that is in use.</summary>
    internal static Border ActiveBadge(string text = "Active")
    {
        var pill = Pill("\u2713 " + text, Tone.Good, 12);
        System.Windows.Automation.AutomationProperties.SetName(pill, text);
        return pill;
    }

    /// <summary>
    /// "● On" (green) or "○ Off" (grey) pill, so a state reads at a glance and not only by colour.
    /// </summary>
    internal static Border StatePill(bool on, string? onText = null, string? offText = null) =>
        Pill(on ? "\u25CF " + (onText ?? "On") : "\u25CB " + (offText ?? "Off"), on ? Tone.Good : Tone.Neutral, 12);

    static readonly DependencyProperty SavedLookProperty =
        DependencyProperty.RegisterAttached("SavedLook", typeof(object[]), typeof(ListUi), new PropertyMetadata(null));

    /// <summary>
    /// Marks a card as the active / chosen one: green outline, a thicker green bar down its left edge and a
    /// faint green wash. <c>false</c> puts the card's own look back.
    /// </summary>
    internal static void MarkActive(Border card, bool active)
    {
        var saved = (object[]?)card.GetValue(SavedLookProperty);
        if (active)
        {
            if (saved == null)
            {
                card.SetValue(SavedLookProperty, new object[]
                {
                    card.ReadLocalValue(Border.BorderBrushProperty), card.ReadLocalValue(Border.BorderThicknessProperty), card.ReadLocalValue(Border.BackgroundProperty),
                    card.Background,
                });
            }
            var g = ToneColor(Tone.Good);
            card.SetResourceReference(Border.BorderBrushProperty, "GoodBrush");
            card.BorderThickness = new Thickness(4, 1.5, 1.5, 1.5);
            // the green wash is laid over the card's own colour, so text keeps the skin's contrast
            var under = (saved?[3] ?? card.Background) as SolidColorBrush;
            var baseColor = under?.Color ?? Res("CardBrush", Color.FromRgb(0x1C, 0x20, 0x29));
            byte Mix(byte c, byte t) => (byte)(c + (t - c) * 0.10);
            card.Background = new SolidColorBrush(Color.FromArgb((byte)Math.Max(baseColor.A, (byte)40), Mix(baseColor.R, g.R), Mix(baseColor.G, g.G), Mix(baseColor.B, g.B)))
                { Opacity = under?.Opacity ?? 1 };
        }
        else if (saved != null)
        {
            Restore(card, Border.BorderBrushProperty, saved[0]);
            Restore(card, Border.BorderThicknessProperty, saved[1]);
            Restore(card, Border.BackgroundProperty, saved[2]);
            card.ClearValue(SavedLookProperty);
        }
    }

    static void Restore(DependencyObject o, DependencyProperty p, object value)
    {
        if (value == DependencyProperty.UnsetValue) { o.ClearValue(p); return; }
        try { o.SetValue(p, value); } // also puts a resource reference (e.g. CardBrush) back
        catch { o.ClearValue(p); }
    }

    /// <summary>
    /// "Worth a look": a short glow that pulses twice around something that changed or needs checking (follows the
    /// Animation choice; with animations off nothing moves). For a lasting marker use the "AttentionCard" style.
    /// </summary>
    internal static void Attention(FrameworkElement element) => Motion.Attention(element);

    /// <summary>Gives a border the "AttentionCard" look (warning tint and a bar on the left) and plays <see cref="Attention"/>.</summary>
    internal static void MarkAttention(Border card, bool on = true)
    {
        if (on) { card.SetResourceReference(FrameworkElement.StyleProperty, "AttentionCard"); Attention(card); }
        else card.ClearValue(FrameworkElement.StyleProperty);
    }
}
