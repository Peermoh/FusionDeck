using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace PCOptimizer.Services;

/// <summary>
/// Installable skins: a .pcskin file is plain JSON (colours, shapes, font, menu layout) – it holds no code,
/// so installing one can only change how PC Optimizer looks. Installed copies live in %LocalAppData%\PCOptimizer\Skins.
/// "Export" writes any skin (built-in ones too) as a .pcskin, which is the easiest starting point for making your own.
/// </summary>
public static class SkinFiles
{
    public static readonly string Folder = Path.Combine(AppSettings.Folder, "Skins");
    public const string Extension = ".pcskin";
    private const long MaxBytes = 64 * 1024;

    public sealed class SkinDoc
    {
        public int Format { get; set; } = 1;
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        /// <summary>Segoe Fluent Icons code point, e.g. "E790".</summary>
        public string Icon { get; set; } = "E790";
        /// <summary>sidebar, rail, top, dock or text.</summary>
        public string Menu { get; set; } = "sidebar";
        public string Font { get; set; } = "Segoe UI";
        /// <summary>normal, upper or lower.</summary>
        public string Titles { get; set; } = "normal";
        /// <summary>Dark or Light – the colours you don't list come from it.</summary>
        public string Base { get; set; } = "Dark";
        public Dictionary<string, double> Corners { get; set; } = new();
        public Dictionary<string, string> Colors { get; set; } = new();
        /// <summary>One colour, or two for a gradient.</summary>
        public List<string>? Background { get; set; }
        public List<string>? Meter { get; set; }
        public List<string>? Rail { get; set; }
        public double SwitchSlant { get; set; }
        public string? Glow { get; set; }
        public bool TextSwitches { get; set; }
        /// <summary>plain, colour, badge, glow or command (menu icon style).</summary>
        public string? Icons { get; set; }
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly string[] CornerNames = { "card", "panel", "button", "tab", "row", "switch", "knob", "meter" };
    private static readonly double[] DefaultCorners = { 14, 10, 7, 16, 8, 10, 7, 3 };

    public static List<SkinService.Skin> LoadInstalled()
    {
        var list = new List<SkinService.Skin>();
        try
        {
            if (!Directory.Exists(Folder)) return list;
            foreach (var f in Directory.GetFiles(Folder, "*" + Extension))
                try { list.Add(Read(f) with { File = f }); } catch { /* a broken file is skipped; Settings shows only good ones */ }
        }
        catch { }
        return list;
    }

    /// <summary>Reads and checks a .pcskin file. Throws with a readable message when something is wrong.</summary>
    public static SkinService.Skin Read(string file)
    {
        if (new FileInfo(file).Length > MaxBytes) throw new InvalidDataException("The file is too big to be a skin (over 64 KB).");
        var doc = JsonSerializer.Deserialize<SkinDoc>(File.ReadAllText(file), Json) ?? throw new InvalidDataException("The file is empty.");
        return ToSkin(doc);
    }

    private static Color Col(string v, string what)
    {
        try { return (Color)ColorConverter.ConvertFromString(v.Trim()); }
        catch { throw new InvalidDataException($"\"{v}\" isn't a colour ({what}). Use #RRGGBB or #AARRGGBB."); }
    }

    private static Brush? Paint(List<string>? c, string what, double angle)
    {
        if (c == null || c.Count == 0) return null;
        if (c.Count == 1) { var b = new SolidColorBrush(Col(c[0], what)); b.Freeze(); return b; }
        var g = new LinearGradientBrush(Col(c[0], what), Col(c[1], what), angle); g.Freeze(); return g;
    }

    public static SkinService.Skin ToSkin(SkinDoc d)
    {
        var name = (d.Name ?? "").Trim();
        if (name.Length is 0 or > 40 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new InvalidDataException("The skin needs a name (up to 40 letters, no \\ / : * ? \" < > |).");
        var nav = (d.Menu ?? "").ToLowerInvariant() switch
        {
            "sidebar" => SkinService.NavKind.Sidebar, "rail" => SkinService.NavKind.Rail, "top" => SkinService.NavKind.Top,
            "dock" => SkinService.NavKind.Dock, "text" => SkinService.NavKind.Text,
            _ => throw new InvalidDataException($"Menu \"{d.Menu}\" isn't known – use sidebar, rail, top, dock or text."),
        };
        var titles = (d.Titles ?? "normal").ToLowerInvariant() switch
        {
            "upper" => SkinService.TitleCase.Upper, "lower" => SkinService.TitleCase.Lower, _ => SkinService.TitleCase.Normal,
        };
        string? baseTheme = (d.Base ?? "Dark").Equals("light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        var radii = CornerNames.Select((n, i) => d.Corners.TryGetValue(n, out var v) ? Math.Clamp(v, 0, 40) : DefaultCorners[i]).ToArray();
        var colors = new Dictionary<string, string>();
        foreach (var (k, v) in d.Colors ?? new())
        {
            var key = k.EndsWith("Brush") ? k : k + "Brush";
            if (Application.Current?.Resources[key] is not SolidColorBrush) continue; // only colours the app has
            Col(v, k);
            colors[key] = v;
        }
        string glyph = "";
        if (int.TryParse(d.Icon, System.Globalization.NumberStyles.HexNumber, null, out var cp) && cp is >= 0xE000 and <= 0xF8FF) glyph = ((char)cp).ToString();
        var font = string.IsNullOrWhiteSpace(d.Font) || d.Font.Length > 120 ? "Segoe UI" : d.Font;
        return new SkinService.Skin(name, (d.Description ?? "").Trim() is { Length: > 0 } desc ? (desc.Length > 200 ? desc[..200] : desc) : "Installed skin.",
            glyph, nav, font + ", Segoe UI", titles, radii, baseTheme, colors,
            Paint(d.Background, "background", 35), Paint(d.Meter, "meter", 0), Paint(d.Rail, "rail", 90),
            Math.Clamp(d.SwitchSlant, -25, 25), d.Glow is { Length: > 0 } gl ? Col(gl, "glow") : null, d.TextSwitches)
        {
            IconsSet = Enum.TryParse<SkinService.IconStyle>(d.Icons, true, out var ic) && Enum.IsDefined(ic) ? ic : null,
        };
    }

    private static List<string>? Stops(Brush? b) => b switch
    {
        SolidColorBrush s => new() { s.Color.ToString() },
        GradientBrush g when g.GradientStops.Count > 0 => g.GradientStops.Select(x => x.Color.ToString()).Take(2).ToList(),
        _ => null,
    };

    public static SkinDoc ToDoc(SkinService.Skin s) => new()
    {
        Name = s.Name, Description = s.Desc, Icon = ((int)s.Glyph[0]).ToString("X4"),
        Menu = s.Nav.ToString().ToLowerInvariant(), Font = s.Font.Split(',')[0].Trim(), Titles = s.Case.ToString().ToLowerInvariant(),
        Base = s.Base ?? "Dark",
        Corners = CornerNames.Select((n, i) => (n, s.Radii[i])).ToDictionary(x => x.n, x => x.Item2),
        Colors = (s.Colors ?? new()).ToDictionary(kv => kv.Key.Replace("Brush", ""), kv => kv.Value),
        Background = Stops(s.Window), Meter = Stops(s.Meter), Rail = Stops(s.Rail),
        SwitchSlant = s.Skew, Glow = s.Glow?.ToString(), TextSwitches = s.TextSwitch,
        Icons = s.Icons.ToString().ToLowerInvariant(),
    };

    public static void Export(SkinService.Skin s, string file) => File.WriteAllText(file, JsonSerializer.Serialize(ToDoc(s), Json));

    /// <summary>Copies a checked skin file into the Skins folder. Returns the skin.</summary>
    public static SkinService.Skin Install(string file)
    {
        var skin = Read(file);
        if (SkinService.IsBuiltIn(skin.Name)) throw new InvalidDataException($"\"{skin.Name}\" is the name of a built-in skin – rename it in the file first.");
        Directory.CreateDirectory(Folder);
        var dest = Path.Combine(Folder, skin.Name + Extension);
        File.Copy(file, dest, overwrite: true);
        return skin with { File = dest };
    }

    public static void Remove(SkinService.Skin s) { if (s.File != null && File.Exists(s.File)) File.Delete(s.File); }
}
