using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace PCOptimizer.Services;

/// <summary>
/// Skins change the whole look, not just colours: the navigation (sidebar, icon rail, top tabs, bottom dock or text menu),
/// fonts, corner shapes, switch style, glow and title case. Applied once at start-up, before any window exists;
/// choosing another skin restarts the app (WPF freezes brushes and styles once they are used).
/// "Fluent" keeps the user's own theme and accent; the others bring their own colours.
/// </summary>
public static class SkinService
{
    public enum NavKind { Sidebar, Rail, Top, Dock, Text }
    public enum TitleCase { Normal, Upper, Lower }
    /// <summary>How menu icons are drawn: plain, one colour per page, white on a coloured tile, glowing, or short command words.</summary>
    public enum IconStyle { Plain, Colour, Badge, Glow, Command }

    public sealed record Skin(string Name, string Desc, string Glyph, NavKind Nav, string Font, TitleCase Case,
        double[] Radii, // card, panel, button, tab, row, switch, knob, meter
        string? Base, Dictionary<string, string>? Colors, Brush? Window, Brush? Meter, Brush? Rail,
        double Skew = 0, Color? Glow = null, bool TextSwitch = false)
    {
        /// <summary>Path of the .pcskin file for installed skins; null for built-in ones.</summary>
        public string? File { get; init; }
        /// <summary>Menu icon style; null = the built-in choice for this skin.</summary>
        public IconStyle? IconsSet { get; init; }
        public IconStyle Icons => IconsSet ?? Name switch
        {
            "Cockpit" or "Tiles" => IconStyle.Badge,
            "Neon" => IconStyle.Glow,
            "Terminal" => IconStyle.Command,
            _ => IconStyle.Colour, // like the coloured icons in Windows 11 Settings
        };
    }

    internal static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    internal static LinearGradientBrush Lin(string a, string b, double angle = 0) { var g = new LinearGradientBrush(C(a), C(b), angle); g.Freeze(); return g; }

    public static readonly Skin[] All =
    {
        new("Fluent", "Classic Windows 11 look: sidebar with labels, soft rounded cards. Uses your theme and accent below.", "",
            NavKind.Sidebar, "Segoe UI", TitleCase.Normal, new double[] { 14, 10, 7, 16, 8, 10, 7, 3 }, null, null, null, null, null),

        new("Aurora", "Midnight blue with cyan controls and violet meters.", "\uE945",
            NavKind.Sidebar, "Segoe UI Variable, Segoe UI", TitleCase.Normal, new double[] { 18, 14, 10, 16, 9, 12, 8, 5 }, "Dark",
            new()
            {
                ["BgBrush"] = "#090F20", ["SidebarBrush"] = "#10172D", ["CardBrush"] = "#151E37", ["CardHoverBrush"] = "#1E2B49",
                ["BorderBrush"] = "#2B395C", ["InputBrush"] = "#0C152D", ["PanelBrush"] = "#101932", ["ButtonBrush"] = "#243453",
                ["ButtonHoverBrush"] = "#304668", ["ButtonBorderBrush"] = "#42577C", ["AccentBrush"] = "#41DFE3", ["AccentHoverBrush"] = "#7FEFEF",
                ["AccentLightBrush"] = "#88F3F4", ["LabelBrush"] = "#C7BCFF", ["SelectedBrush"] = "#273E63", ["NavSelectedBrush"] = "#29365A",
                ["TextBrush"] = "#F1F5FF", ["SubTextBrush"] = "#B6C5DF", ["OnAccentBrush"] = "#061726"
            }, Lin("#101936", "#080D1B", 55), Lin("#41DFE3", "#AB94FF"), Lin("#131D3C","#111429",90)),

        new("Cockpit", "Dark navy dashboard with a floating dock at the bottom, LED switches and orange/cyan gauges.", "",
            NavKind.Dock, "Bahnschrift, Segoe UI", TitleCase.Normal, new double[] { 18, 12, 10, 18, 10, 4, 3, 0 }, "Dark",
            new()
            {
                ["BgBrush"] = "#0B1220", ["SidebarBrush"] = "#0E1628", ["CardBrush"] = "#111C33", ["CardHoverBrush"] = "#16233F",
                ["BorderBrush"] = "#1F2D4A", ["InputBrush"] = "#0A1222", ["PanelBrush"] = "#0E1628", ["ButtonBrush"] = "#15213B",
                ["ButtonHoverBrush"] = "#1C2B4B", ["ButtonBorderBrush"] = "#2A3B5F", ["AccentBrush"] = "#FF6A00", ["AccentHoverBrush"] = "#E25E00",
                ["AccentLightBrush"] = "#7DD3FC", ["LabelBrush"] = "#7DD3FC", ["SelectedBrush"] = "#1C2B4B", ["NavSelectedBrush"] = "#1A2A48",
                ["TextBrush"] = "#E6F0FF", ["SubTextBrush"] = "#9DB2D3", ["OnAccentBrush"] = "#1A0B00",
            },
            new RadialGradientBrush(C("#14264A"), C("#060B16")) { Center = new Point(0.5, 0.25), GradientOrigin = new Point(0.5, 0.25), RadiusX = 0.9, RadiusY = 0.9 },
            Lin("#FF6A00", "#7DD3FC"), null, 0, C("#FF6A00")),

        new("Neon", "Cyberpunk: thin icon rail, sharp corners, glowing icons and switches, UPPERCASE titles.", "",
            NavKind.Rail, "Segoe UI Semibold, Segoe UI", TitleCase.Upper, new double[] { 2, 2, 0, 0, 0, 0, 0, 0 }, "Dark",
            new()
            {
                ["BgBrush"] = "#07060C", ["SidebarBrush"] = "#0C0A14", ["CardBrush"] = "#110E1C", ["CardHoverBrush"] = "#1A1530",
                ["BorderBrush"] = "#2A2140", ["InputBrush"] = "#0A0812", ["PanelBrush"] = "#0D0B16", ["ButtonBrush"] = "#1A1430",
                ["ButtonHoverBrush"] = "#261D45", ["ButtonBorderBrush"] = "#3B2D63", ["AccentBrush"] = "#C026D3", ["AccentHoverBrush"] = "#A21CAF",
                ["AccentLightBrush"] = "#22D3EE", ["LabelBrush"] = "#22D3EE", ["SelectedBrush"] = "#2A1640", ["NavSelectedBrush"] = "#1D1233",
                ["TextBrush"] = "#F0E9FF", ["SubTextBrush"] = "#A59BC4",
            },
            null, Lin("#22D3EE", "#C026D3"), null, 0, C("#22D3EE")),

        new("Paper", "Warm light look with tabs across the top, pill buttons and iOS-style switches.", "",
            NavKind.Top, "Segoe UI", TitleCase.Normal, new double[] { 16, 12, 18, 18, 12, 11, 8, 4 }, "Light",
            new()
            {
                ["BgBrush"] = "#F6F4EF", ["SidebarBrush"] = "#FBFAF7", ["CardBrush"] = "#FFFFFF", ["CardHoverBrush"] = "#F3EFE6",
                ["BorderBrush"] = "#E5E0D5", ["InputBrush"] = "#FFFFFF", ["PanelBrush"] = "#F1EDE4", ["ButtonBrush"] = "#F1EDE4",
                ["ButtonHoverBrush"] = "#E8E1D3", ["ButtonBorderBrush"] = "#D9D2C3", ["AccentBrush"] = "#C2410C", ["AccentHoverBrush"] = "#9A3412",
                ["AccentLightBrush"] = "#9A3412", ["LabelBrush"] = "#9A3412", ["SelectedBrush"] = "#FDE4D6", ["NavSelectedBrush"] = "#FBE3D5",
                ["TextBrush"] = "#1F1B16", ["SubTextBrush"] = "#6B6257",
            },
            null, null, null),

        new("Terminal", "Hacker console: green monospace text, a > text menu, [ ON ]/[OFF ] switches, square frames.", "",
            NavKind.Text, "Consolas, Cascadia Mono, Courier New", TitleCase.Lower, new double[] { 0, 0, 0, 0, 0, 0, 0, 0 }, "Dark",
            new()
            {
                ["BgBrush"] = "#020806", ["SidebarBrush"] = "#030B08", ["CardBrush"] = "#04100B", ["CardHoverBrush"] = "#082017",
                ["BorderBrush"] = "#0F3A26", ["InputBrush"] = "#020806", ["PanelBrush"] = "#03100A", ["ButtonBrush"] = "#06180F",
                ["ButtonHoverBrush"] = "#0B2A1B", ["ButtonBorderBrush"] = "#1A5C3C", ["AccentBrush"] = "#39FF88", ["AccentHoverBrush"] = "#2EE67A",
                ["AccentLightBrush"] = "#39FF88", ["LabelBrush"] = "#8AFFB8", ["SelectedBrush"] = "#0B2A1B", ["NavSelectedBrush"] = "#0B2A1B",
                ["TextBrush"] = "#B8FFD6", ["SubTextBrush"] = "#5FAE85", ["OnAccentBrush"] = "#02140A",
                ["GoodBrush"] = "#39FF88", ["WarnBrush"] = "#FFD166", ["BadBrush"] = "#FF5C5C", ["DangerBgBrush"] = "#2A0A0A",
            },
            null, null, null, 0, null, true),

        new("Tiles", "Flat Metro style: square corners, thin icon strip, bold colour blocks, lowercase headings.", "",
            NavKind.Rail, "Segoe UI", TitleCase.Lower, new double[] { 0, 0, 0, 0, 0, 0, 0, 0 }, "Dark",
            new()
            {
                ["BgBrush"] = "#1D1D1D", ["SidebarBrush"] = "#111111", ["CardBrush"] = "#2B2B2B", ["CardHoverBrush"] = "#363636",
                ["BorderBrush"] = "#3A3A3A", ["InputBrush"] = "#1A1A1A", ["PanelBrush"] = "#222222", ["ButtonBrush"] = "#333333",
                ["ButtonHoverBrush"] = "#444444", ["ButtonBorderBrush"] = "#555555", ["AccentBrush"] = "#0067C0", ["AccentHoverBrush"] = "#005A9E",
                ["AccentLightBrush"] = "#4CC2FF", ["LabelBrush"] = "#4CC2FF", ["SelectedBrush"] = "#003E6B", ["NavSelectedBrush"] = "#0B3A5E",
                ["TextBrush"] = "#FFFFFF", ["SubTextBrush"] = "#B8B8B8",
            },
            null, null, null),

        new("Pastel", "Soft and friendly: pink-to-blue background, frosted cards, frosted icon rail, very round shapes.", "",
            NavKind.Rail, "Segoe UI", TitleCase.Normal, new double[] { 24, 18, 16, 20, 16, 11, 8, 6 }, "Light",
            new()
            {
                ["BgBrush"] = "#F7F3FF", ["SidebarBrush"] = "#FFFFFF", ["CardBrush"] = "#D9FFFFFF", ["CardHoverBrush"] = "#F2FFFFFF",
                ["BorderBrush"] = "#E9DEFA", ["InputBrush"] = "#E6FFFFFF", ["PanelBrush"] = "#FAF5FF", ["ButtonBrush"] = "#FFFFFF",
                ["ButtonHoverBrush"] = "#F5EDFF", ["ButtonBorderBrush"] = "#DDD0F5", ["AccentBrush"] = "#7C3AED", ["AccentHoverBrush"] = "#6D28D9",
                ["AccentLightBrush"] = "#51219B", ["LabelBrush"] = "#5B21B6", ["SelectedBrush"] = "#EDE4FF", ["NavSelectedBrush"] = "#EDE4FF",
                ["TextBrush"] = "#2E1F47", ["SubTextBrush"] = "#5B4B78",
            },
            Lin("#FBC2EB", "#A6C1EE", 35), Lin("#A78BFA", "#F472B6"), Lin("#F7F0FF", "#FFF0F7", 90)),
    };

    public static Skin Current { get; private set; } = All[0];

    /// <summary>Built-in skins plus the ones installed from .pcskin files.</summary>
    public static List<Skin> Available { get; } = Aurora.Names.Select(Aurora.Palette).Concat(All).Concat(SkinFiles.LoadInstalled()).GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

    public static bool IsBuiltIn(string name) => Aurora.Names.Contains(name,StringComparer.OrdinalIgnoreCase)||All.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public static Skin Find(string? name) => Available.FirstOrDefault(s => s.Name.Equals(name ?? "", StringComparison.OrdinalIgnoreCase)) ?? All[0];

    private static readonly string[] RadiusKeys = { "CardRadius", "PanelRadius", "ButtonRadius", "TabRadius", "RowRadius", "SwitchRadius", "KnobRadius", "MeterRadius" };

    /// <summary>Everything a skin sets – brushes, shapes, font, effects – as one dictionary
    /// (merged into the app at start-up, or given to the gadget alone when it has its own skin).</summary>
    public static ResourceDictionary BuildResources(Skin s, string theme, string accent)
    {
        var d = new ResourceDictionary();
        var pal = ThemeService.Palette(s.Base ?? theme, accent);
        if (s.Colors != null) foreach (var (k, v) in s.Colors) pal[k] = C(v);
        foreach (var (key, color) in pal) d[key] = new SolidColorBrush(color);
        d["MeterBrush"] = s.Meter ?? new SolidColorBrush(pal["AccentBrush"]);
        d["RailBrush"] = s.Rail ?? new SolidColorBrush(pal["SidebarBrush"]);
        for (int i = 0; i < RadiusKeys.Length; i++) d[RadiusKeys[i]] = new CornerRadius(s.Radii[i]);
        d["AppFont"] = new FontFamily(s.Font);
        d["SwitchSkew"] = s.Skew != 0 ? new SkewTransform(s.Skew, 0) : new TranslateTransform();
        d["GlyphGlow"] = s.Glow is Color g ? new DropShadowEffect { Color = g, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.9 } : new DropShadowEffect { BlurRadius = 0, ShadowDepth = 0, Opacity = 0 };
        d["KnobEffect"] = s.Glow is Color g2 ? new DropShadowEffect { Color = g2, BlurRadius = 10, ShadowDepth = 0, Opacity = 1 } : new DropShadowEffect { BlurRadius = 0, ShadowDepth = 0, Opacity = 0 };
        if (s.TextSwitch && Application.Current.Resources["TextSwitch"] is Style ts) d[typeof(CheckBox)] = ts;
        Aurora.EnsureEdge(d);
        return d;
    }

    /// <summary>Call once at start-up, before any window is created (replaces ThemeService.Apply).</summary>
    public static void Apply(string? skin, string theme, string accent)
    {
        var look=Aurora.Style;
        try{look.Validate();}catch{AppSettings.Current.Look=look=new();}
        var s=Find(look.Auto?Aurora.Scheduled(DateTime.Now):skin);
        Current=s=s with { Nav=look.Nav switch{"Left" or "Right"=>NavKind.Sidebar,"Top"=>NavKind.Top,"Floating"=>NavKind.Dock,_=>s.Nav} };
        var res = Application.Current.Resources;
        var d = BuildResources(s, theme, accent);
        Aurora.Apply(d,look);
        foreach (var key in d.Keys)
        {
            // keep the existing brush objects where possible (styles already point at them)
            if (res[key] is SolidColorBrush b && !b.IsFrozen && d[key] is SolidColorBrush nb) {b.Color = nb.Color;b.Opacity=nb.Opacity;}
            else res[key] = d[key];
        }
    }

    /// <summary>
    /// Copies a skin's colours into the application-wide resources (keeping the existing brush objects), so
    /// windows other than the main one – dialogs, pop-up windows, the gadget when it follows the app – show the
    /// skin chosen in Appearance and not the one the app started with.
    /// </summary>
    internal static void ShareWithAllWindows(ResourceDictionary d)
    {
        var res = Application.Current?.Resources;
        if (res == null) return;
        foreach (var key in d.Keys)
        {
            try
            {
                if (d[key] is SolidColorBrush nb && res[key] is SolidColorBrush b && !b.IsFrozen) { b.Color = nb.Color; b.Opacity = nb.Opacity; }
                else if (d[key] is Brush or CornerRadius or Thickness or FontFamily or double) res[key] = d[key];
            }
            catch { /* a value that cannot be shared keeps the start-up one */ }
        }
    }

    public static string Case(string text) => Case(Current, text);

    public static string Case(Skin skin, string text) => skin.Case switch
    {
        TitleCase.Upper => text.ToUpperInvariant(),
        TitleCase.Lower => text.ToLowerInvariant(),
        _ => text,
    };

    public static Brush WindowBackground => Current.Window ?? (Brush)Application.Current.FindResource("BgBrush");

    /// <summary>The skin the gadget uses: its own choice in Settings, or the app's skin.</summary>
    public static Skin GadgetSkin => string.IsNullOrEmpty(AppSettings.Current.GadgetSkin) ? Current : Find(AppSettings.Current.GadgetSkin);
}
