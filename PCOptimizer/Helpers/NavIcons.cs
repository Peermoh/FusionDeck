using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using PCOptimizer.Services;

namespace PCOptimizer.Helpers;

/// <summary>
/// Draws the menu icons the way the skin asks: one colour per page (like Windows 11 Settings),
/// white on coloured tiles (Cockpit, Tiles), glowing (Neon) or short command words (Terminal).
/// </summary>
public static class NavIcons
{
    // one hue per page, grouped by menu section; (on dark background, on light background / tile)
    private static readonly Dictionary<string, (string Light, string Deep)> Hues = new()
    {
        ["speed"]=("#FBBF24","#B45309"),["hardware"]=("#C4B5FD","#7C3AED"),["connections"]=("#22D3EE","#0369A1"),
        ["care"]=("#34D399","#047857"),["protect"]=("#FB7185","#BE123C"),["insight"]=("#93C5FD","#1D4ED8"),
        ["dashboard"] = ("#60A5FA", "#2563EB"), ["cleaner"] = ("#34D399", "#047857"), ["startup"] = ("#FBBF24", "#B45309"),
        ["privacy"] = ("#C084FC", "#7E22CE"), ["tools"] = ("#22D3EE", "#0E7490"),
        ["sysinfo"] = ("#93C5FD", "#1D4ED8"), ["performance"] = ("#FB923C", "#C2410C"), ["thermal"] = ("#F87171", "#B91C1C"),
        ["asus"] = ("#F472B6", "#BE185D"),
        ["network"] = ("#38BDF8", "#0369A1"), ["torvpn"] = ("#A78BFA", "#6D28D9"), ["firewall"] = ("#4ADE80", "#15803D"),
        ["vault"] = ("#FCD34D", "#A16207"), ["passwords"] = ("#F9A8D4", "#BE185D"),
        ["log"] = ("#7DD3FC", "#0369A1"), ["selftest"] = ("#86EFAC", "#15803D"), ["settings"] = ("#CBD5E1", "#475569"),
    };

    private static readonly Dictionary<string, string> Words = new()
    {
        ["dashboard"] = "~/", ["cleaner"] = "rm", ["startup"] = "init", ["privacy"] = "shred", ["tools"] = "df",
        ["sysinfo"] = "uname", ["performance"] = "top", ["thermal"] = "temp", ["asus"] = "asus", ["network"] = "ping",
        ["torvpn"] = "tor", ["firewall"] = "fw", ["vault"] = "gpg", ["passwords"] = "pass", ["log"] = "log",
        ["selftest"] = "test", ["settings"] = "cfg",
    };

    private static Brush Solid(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }

    /// <summary>True when the page background is light (then darker hues are used for coloured icons).</summary>
    private static bool LightBackground()
    {
        var c = ThemeService.GetColor("BgBrush");
        return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255 > 0.55;
    }

    private static void AnimateIcon(object sender,RoutedEventArgs e)
    {
        if (!Motion.Enabled || sender is not RadioButton button ||
            button.Template?.FindName("glyph",button) is not TextBlock icon) return;
        FrameworkElement visual=button.Template.FindName("art",button) as FrameworkElement??icon;
        var scale=new ScaleTransform(1,1);
        visual.RenderTransformOrigin=new Point(.5,.5);
        visual.RenderTransform=scale;
        var pulse=new System.Windows.Media.Animation.DoubleAnimation(1,1.14,TimeSpan.FromMilliseconds(105))
            { AutoReverse=true, FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,pulse);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,pulse);
    }

    public static void Apply(RadioButton rb)
    {
        if (rb.Tag is not string tag || !Hues.TryGetValue(tag, out var hue)) return;
        rb.MouseEnter -= AnimateIcon;
        rb.MouseEnter += AnimateIcon;
        rb.Checked -= AnimateIcon;
        rb.Checked += AnimateIcon;
        rb.ApplyTemplate();
        if (rb.Template?.FindName("glyph", rb) is not TextBlock glyph)
        {   // template not built yet: try again once it is
            void Again(object? s, RoutedEventArgs e) { rb.Loaded -= Again; Apply(rb); }
            rb.Loaded += Again;
            return;
        }
        var plate = rb.Template.FindName("plate", rb) as Border;
        if(rb.Template.FindName("art",rb) is Image art && Icon.GetGlyph(rb) is {Length:>0} mark){
            var label=tag switch{"speed"=>"CPU Monitor","hardware"=>"Live Sensors","insight"=>"Performance timeline",_=>tag};
            var color=((SolidColorBrush)Solid(LightBackground()?hue.Deep:hue.Light)).Color;
            if(Aurora.Style.Icons!="Theme"&&rb.TryFindResource(Aurora.Style.Icons=="Accent"?"AccentBrush":"TextBrush") is SolidColorBrush tint)color=tint.Color;
            art.Source=LauncherArt.Picture(new MainWindow.LaunchItem(label,tag,mark),color,glyph.FontFamily,new());
            glyph.Visibility=Visibility.Collapsed;
            return;
        }
        var style = SkinService.Current.Icons;
        bool light = LightBackground();
        glyph.ClearValue(TextBlock.ForegroundProperty);
        glyph.ClearValue(UIElement.EffectProperty);
        plate?.ClearValue(Border.BackgroundProperty);

        switch (style)
        {
            case SkinService.IconStyle.Colour:
                glyph.Foreground = Solid(light ? hue.Deep : hue.Light);
                break;
            case SkinService.IconStyle.Badge when plate != null:
                plate.Background = new LinearGradientBrush(
                    ((SolidColorBrush)Solid(hue.Deep)).Color, Blend(hue.Deep, hue.Light, 0.35), 45);
                glyph.Foreground = Brushes.White;
                glyph.FontSize = Math.Round(plate.Width * 0.5);
                break;
            case SkinService.IconStyle.Glow:
                glyph.Foreground = Solid(light ? hue.Deep : hue.Light);
                glyph.Effect = new DropShadowEffect { Color = ((SolidColorBrush)Solid(hue.Light)).Color, BlurRadius = 10, ShadowDepth = 0, Opacity = 0.9 };
                break;
            case SkinService.IconStyle.Command when rb.Template.FindName("caret", rb) is TextBlock:
                // text menu (Terminal): a short command word in front of the page name
                glyph.Text = Words.TryGetValue(tag, out var w) ? w : "";
                glyph.Foreground = Solid(light ? hue.Deep : hue.Light);
                glyph.Visibility = Visibility.Visible;
                break;
            case SkinService.IconStyle.Command:
                glyph.Foreground = Solid(light ? hue.Deep : hue.Light);
                break;
        }
    }

    private static Color Blend(string a, string b, double t)
    {
        var x = (Color)ColorConverter.ConvertFromString(a); var y = (Color)ColorConverter.ConvertFromString(b);
        byte m(byte p, byte q) => (byte)(p + (q - p) * t);
        return Color.FromRgb(m(x.R, y.R), m(x.G, y.G), m(x.B, y.B));
    }

    /// <summary>The hue of a page (for the page header badge), or null.</summary>
    public static (Color Deep, Color Light)? HueOf(string tag) => Hues.TryGetValue(tag, out var h)
        ? ((Color)ColorConverter.ConvertFromString(h.Deep), (Color)ColorConverter.ConvertFromString(h.Light)) : null;
}
