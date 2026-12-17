using System.Windows;
using System.Windows.Media;

namespace PCOptimizer.Services;

/// <summary>
/// Colour themes. Every colour in the app comes from the brushes in App.xaml; this rewrites them at start-up,
/// before any window exists. (WPF freezes a brush the first time a style uses it, so a change of theme restarts the app.)
/// </summary>
public static class ThemeService
{
    public static readonly string[] Themes = { "Dark", "Black (OLED)", "Light" };
    public static readonly (string Name, string Accent, string Hover, string Light, string Deep)[] Accents =
    {
        ("Blue",   "#2563EB", "#1D4ED8", "#60A5FA", "#1E3A8A"),
        ("Purple", "#7C3AED", "#6D28D9", "#A78BFA", "#4C1D95"),
        ("Green",  "#15803D", "#166534", "#4ADE80", "#14532D"),   // darker shades so white text on buttons stays readable
        ("Orange", "#C2410C", "#9A3412", "#FB923C", "#7C2D12"),
        ("Pink",   "#DB2777", "#BE185D", "#F472B6", "#831843"),
        ("Teal",   "#0F766E", "#115E59", "#2DD4BF", "#134E4A"),
    };

    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static Dictionary<string, Color> Palette(string theme, string accent)
    {
        var a = Accents.FirstOrDefault(x => x.Name == accent);
        if (a.Name == null) a = Accents[0];
        Color acc = C(a.Accent), hover = C(a.Hover), light = C(a.Light), deep = C(a.Deep);
        var p = theme switch
        {
            "Light" => new Dictionary<string, string>
            {
                ["BgBrush"] = "#F3F4F6", ["SidebarBrush"] = "#FFFFFF", ["CardBrush"] = "#FFFFFF", ["CardHoverBrush"] = "#EEF1F5",
                ["BorderBrush"] = "#D5DAE1", ["TextBrush"] = "#111827", ["SubTextBrush"] = "#4B5563", ["InputBrush"] = "#FFFFFF",
                ["PanelBrush"] = "#F8FAFC", ["LipBrush"] = "#C7CDD6", ["DangerBgBrush"] = "#FEE2E2", ["DangerFgBrush"] = "#B91C1C",
                ["ButtonBrush"] = "#F9FAFB", ["ButtonHoverBrush"] = "#EEF2F7", ["ButtonBorderBrush"] = "#C3CAD4", ["WarnBgBrush"] = "#FEF3C7",
                ["GoodBrush"] = "#15803D", ["WarnBrush"] = "#B45309", ["BadBrush"] = "#DC2626",
            },
            "Black (OLED)" => new Dictionary<string, string>
            {
                ["BgBrush"] = "#000000", ["SidebarBrush"] = "#07080A", ["CardBrush"] = "#0E1014", ["CardHoverBrush"] = "#181B22",
                ["BorderBrush"] = "#22262E", ["TextBrush"] = "#E6E8EB", ["SubTextBrush"] = "#9AA3AF", ["InputBrush"] = "#050607",
                ["PanelBrush"] = "#0A0B0E", ["LipBrush"] = "#000000", ["DangerBgBrush"] = "#2A1216", ["DangerFgBrush"] = "#FCA5A5",
                ["ButtonBrush"] = "#1A1E27", ["ButtonHoverBrush"] = "#262C3A", ["ButtonBorderBrush"] = "#363D4E", ["WarnBgBrush"] = "#2A210C",
                ["GoodBrush"] = "#22C55E", ["WarnBrush"] = "#F59E0B", ["BadBrush"] = "#F87171",
            },
            _ => new Dictionary<string, string>
            {
                ["BgBrush"] = "#0F1115", ["SidebarBrush"] = "#151820", ["CardBrush"] = "#1C2029", ["CardHoverBrush"] = "#252A35",
                ["BorderBrush"] = "#2A303C", ["TextBrush"] = "#E6E8EB", ["SubTextBrush"] = "#9AA3AF", ["InputBrush"] = "#11141A",
                ["PanelBrush"] = "#151820", ["LipBrush"] = "#0A0C10", ["DangerBgBrush"] = "#3A1D22", ["DangerFgBrush"] = "#FCA5A5",
                ["ButtonBrush"] = "#2B3242", ["ButtonHoverBrush"] = "#36405A", ["ButtonBorderBrush"] = "#46506A", ["WarnBgBrush"] = "#3A2E12",
                ["GoodBrush"] = "#22C55E", ["WarnBrush"] = "#F59E0B", ["BadBrush"] = "#F87171",
            },
        };
        var r = p.ToDictionary(kv => kv.Key, kv => C(kv.Value));
        bool isLight = theme == "Light";
        r["AccentBrush"] = acc;
        r["AccentHoverBrush"] = hover;
        r["AccentLightBrush"] = isLight ? hover : light;
        r["LabelBrush"] = isLight ? hover : Mix(light, Colors.White, 0.35);
        r["SelectedBrush"] = isLight ? Mix(acc, Colors.White, 0.82) : deep;
        r["NavSelectedBrush"] = isLight ? Mix(acc, Colors.White, 0.88) : Mix(deep, r["SidebarBrush"], 0.55);
        r["OnAccentBrush"] = Colors.White;
        return r;
    }

    /// <summary>Call once at start-up, before any window is created.</summary>
    public static void Apply(string theme, string accent)
    {
        var res = Application.Current.Resources;
        foreach (var (key, color) in Palette(theme, accent))
        {
            if (res[key] is SolidColorBrush b && !b.IsFrozen) b.Color = color;
            else res[key] = new SolidColorBrush(color);
        }
    }

    public static Brush Get(string key) => (Brush)Application.Current.FindResource(key);
    public static Color GetColor(string key) => ((SolidColorBrush)Application.Current.FindResource(key)).Color;
}
