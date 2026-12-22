using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCOptimizer.Helpers;

namespace PCOptimizer.Controls;

/// <summary>
/// Row pieces for the Performance tools (Windows tweaks, memory users, power plans, reports):
/// a coloured icon tile, a state row with a left marker that lights up when something is changed or worth a look,
/// and a glass header for a section. Colours come from the theme, so every skin keeps its own palette.
/// </summary>
internal static class RowParts
{
    internal static Color ToneColor(ListUi.Tone tone)
    {
        string key = tone switch
        {
            ListUi.Tone.Good => "GoodBrush", ListUi.Tone.Warn => "WarnBrush", ListUi.Tone.Bad => "BadBrush",
            ListUi.Tone.Accent => "AccentLightBrush", _ => "SubTextBrush",
        };
        return Application.Current?.TryFindResource(key) is SolidColorBrush b ? b.Color : Color.FromRgb(0x9A, 0xA3, 0xAF);
    }

    static SolidColorBrush Wash(ListUi.Tone tone, byte alpha)
    {
        var c = ToneColor(tone);
        return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    /// <summary>A rounded square with a Segoe Fluent glyph on a faint wash of the tone colour.</summary>
    internal static Border GlyphTile(string glyph, ListUi.Tone tone = ListUi.Tone.Accent, double size = 36)
    {
        var c = ToneColor(tone);
        var t = new TextBlock
        {
            Text = glyph, FontSize = size * 0.46, Foreground = new SolidColorBrush(c),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.28),
            Background = Wash(tone, 0x26), BorderBrush = Wash(tone, 0x40), BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center, Child = t,
        };
    }

    /// <summary>Title in semibold 14 with a grey 12.5 line under it.</summary>
    internal static StackPanel TitleBlock(string title, string? detail, object? tip = null)
    {
        var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var t = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        s.Children.Add(t);
        if (!string.IsNullOrWhiteSpace(detail))
        {
            var d = new TextBlock { Text = detail, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, ToolTip = tip, Margin = new Thickness(0, 2, 0, 0) };
            d.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
            s.Children.Add(d);
        }
        return s;
    }

    /// <summary>A small line in the tone colour with an icon in front (a reason, a warning, a result).</summary>
    internal static TextBlock Note(string text, ListUi.Tone tone, string glyph = "\uE946")
    {
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0), Foreground = new SolidColorBrush(ToneColor(tone)) };
        var g = new System.Windows.Documents.Run(glyph + "  ");
        g.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "IconFont");
        tb.Inlines.Add(g);
        tb.Inlines.Add(new System.Windows.Documents.Run(text));
        return tb;
    }

    /// <summary>
    /// One list row: [marker][icon][text …][state][controls]. The thin left marker and a faint wash show
    /// at a glance that the row is changed (Good) or worth a look (Warn). Pass null for parts a row does not have.
    /// </summary>
    internal static Border Row(UIElement? icon, UIElement text, UIElement? state, UIElement? controls, ListUi.Tone mark = ListUi.Tone.Neutral, bool dim = false)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bool lit = mark != ListUi.Tone.Neutral;
        var marker = new Border { CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 4, 0, 4), Background = lit ? new SolidColorBrush(ToneColor(mark)) : Brushes.Transparent };
        g.Children.Add(marker);
        if (icon != null)
        {
            if (icon is FrameworkElement fe) fe.Margin = new Thickness(10, 0, 12, 0);
            Grid.SetColumn(icon, 1); g.Children.Add(icon);
        }
        Grid.SetColumn(text, 2); g.Children.Add(text);
        if (state != null)
        {
            if (state is FrameworkElement se) { se.Margin = new Thickness(8, 0, 12, 0); se.VerticalAlignment = VerticalAlignment.Center; }
            Grid.SetColumn(state, 3); g.Children.Add(state);
        }
        if (controls != null) { Grid.SetColumn(controls, 4); g.Children.Add(controls); }
        if (dim) { text.Opacity = 0.75; if (icon != null) icon.Opacity = 0.5; if (controls != null) controls.Opacity = 0.55; }
        var b = new Border
        {
            Child = g, Padding = new Thickness(0, 9, 4, 9), BorderThickness = new Thickness(0, 0, 0, 1), Margin = new Thickness(0, 0, 0, 0),
            Background = lit ? Wash(mark, 0x12) : Brushes.Transparent,
        };
        b.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return b;
    }

    /// <summary>Glass picture + section title (16 semibold) for a card. The title keeps its text so search jumps still find it.</summary>
    internal static StackPanel Header(string glass, TextBlock title)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var img = ListUi.Glass(glass, 30); img.Margin = new Thickness(0, 0, 10, 0);
        p.Children.Add(img); p.Children.Add(title);
        return p;
    }

    /// <summary>A thin horizontal bar (0..1) in the tone colour on a faint track.</summary>
    internal static Grid Bar(double fraction, ListUi.Tone tone, double height = 6)
    {
        fraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        var g = new Grid { Height = height, VerticalAlignment = VerticalAlignment.Center };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fraction, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - fraction, GridUnitType.Star) });
        var track = new Border { CornerRadius = new CornerRadius(height / 2), Background = Wash(ListUi.Tone.Neutral, 0x30) };
        Grid.SetColumnSpan(track, 2); g.Children.Add(track);
        g.Children.Add(new Border { CornerRadius = new CornerRadius(height / 2), Background = new SolidColorBrush(ToneColor(tone)) });
        return g;
    }

    /// <summary>"Windows 11 Home (24H2, build 26100)" from the registry; "this version of Windows" when unreadable.</summary>
    internal static string WindowsName()
    {
        try
        {
            const string k = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            var product = Microsoft.Win32.Registry.GetValue(k, "ProductName", null) as string ?? "";
            var display = Microsoft.Win32.Registry.GetValue(k, "DisplayVersion", null) as string;
            var buildText = Microsoft.Win32.Registry.GetValue(k, "CurrentBuild", null) as string ?? Microsoft.Win32.Registry.GetValue(k, "CurrentBuildNumber", null) as string;
            int.TryParse(buildText, out int build);
            // Windows 11 still reports "Windows 10" in ProductName; the build number tells them apart.
            if (build >= 22000 && product.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase)) product = "Windows 11" + product[10..];
            if (product.Length == 0) return "this version of Windows";
            var extra = string.Join(", ", new[] { display, build > 0 ? "build " + build : null }.Where(x => !string.IsNullOrEmpty(x)));
            return extra.Length > 0 ? $"{product} ({extra})" : product;
        }
        catch { return "this version of Windows"; }
    }
}
