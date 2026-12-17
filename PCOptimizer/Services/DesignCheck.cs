using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PCOptimizer.Services;

/// <summary>
/// Design check: opens every page, takes a picture of it, and checks what a person would notice –
/// text too faint to read against what's behind it, and text cut off. With "all skins", the colours of every
/// skin are tried live (the menu layout of a skin needs a restart, so only colours/shapes change in that pass).
/// Everything goes into one zip on the Desktop, ready to share for feedback. Nothing on the PC is changed.
/// The Vault and Passwords pages are skipped so no private content is pictured.
/// </summary>
public static class DesignCheck
{
    private static readonly HashSet<string> Skip = new() { "vault", "passwords" };

    public static async Task<string> RunAsync(MainWindow w, bool allSkins, Action<string> progress)
    {
        var root = Path.Combine(Path.GetTempPath(), "PCOptimizer-design-check");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);
        var report = new StringBuilder();
        report.AppendLine($"PC Optimizer {typeof(App).Assembly.GetName().Version} design check – {DateTime.Now:g}");
        report.AppendLine($"Window {w.ActualWidth:0}×{w.ActualHeight:0}, DPI scale {VisualTreeHelper.GetDpi(w).DpiScaleX:0.##}, skin in use: {SkinService.Current.Name}");
        report.AppendLine("Rule: text needs 4.5:1 contrast (3:1 for 18 px+ or bold 14 px+).\n");

        var original = w.Background;
        var tags = w.PageTags().Where(t => !Skip.Contains(t)).ToList();
        var startTag = w.CurrentTag;
        var skins = allSkins ? SkinService.Available.ToList() : new List<SkinService.Skin> { SkinService.Current };
        int issues = 0;
        double zoom = AppSettings.Current.UiScale; // screenshots at 100 %
        AppSettings.Current.UiScale = 1; w.ApplyZoom();
        try
        {
            foreach (var skin in skins)
            {
                if (allSkins) SetColours(w, skin);
                var dir = Path.Combine(root, Safe(skin.Name));
                Directory.CreateDirectory(dir);
                report.AppendLine($"== Skin: {skin.Name}{(allSkins && skin != SkinService.Current ? " (colours only)" : "")} ==");
                foreach (var tag in tags)
                {
                    progress($"{skin.Name}: {tag}…");
                    w.Navigate(tag);
                    await Settle();
                    Save(w, Path.Combine(dir, $"{tags.IndexOf(tag) + 1:00}-{tag}.png"));
                    var found = Inspect(w.PageRoot, w);
                    issues += found.Count;
                    foreach (var f in found.Distinct().Take(40)) report.AppendLine($"  [{tag}] {f}");
                }
                report.AppendLine();
            }
        }
        finally
        {
            if (allSkins) { SetColours(w, SkinService.Current); w.Background = original; }
            if (startTag != null) w.Navigate(startTag);
            AppSettings.Current.UiScale = zoom; w.ApplyZoom();
        }
        report.Insert(0, $"Issues found: {issues}\n");
        File.WriteAllText(Path.Combine(root, "report.txt"), report.ToString());

        var zip = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"PCOptimizer-design-check-{DateTime.Now:yyyyMMdd-HHmm}.zip");
        if (File.Exists(zip)) File.Delete(zip);
        ZipFile.CreateFromDirectory(root, zip);
        try { Directory.Delete(root, true); } catch { }
        ActivityLog.Add("Design check", $"{issues} issue(s), saved {zip}");
        return zip;
    }

    private static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private static async Task Settle()
    {
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(900);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void SetColours(MainWindow w, SkinService.Skin skin)
    {
        var res = Application.Current.Resources;
        var d = SkinService.BuildResources(skin, AppSettings.Current.Theme, AppSettings.Current.Accent);
        foreach (var key in d.Keys)
        {
            if (key is Type) continue; // check box style: needs a restart
            res[key] = d[key];
        }
        w.Background = skin.Window ?? (Brush)res["BgBrush"];
    }

    private static void Save(Window w, string file)
    {
        if (w.Content is not FrameworkElement root || root.ActualWidth < 1) return;
        var dpi = VisualTreeHelper.GetDpi(w);
        var bmp = new RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(w.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bmp.Render(bg);
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    // ---------- checks ----------

    private static List<string> Inspect(DependencyObject? root, Window w)
    {
        var list = new List<string>();
        if (root == null) return list;
        foreach (var t in Descendants(root).OfType<TextBlock>())
        {
            if (!t.IsVisible || t.ActualWidth < 1 || string.IsNullOrWhiteSpace(t.Text)) continue;
            if (!IsEnabledChain(t)) continue; // greyed-out controls may be faint on purpose
            string text = t.Text.Length > 50 ? t.Text[..50] + "…" : t.Text;
            if (t.Foreground is SolidColorBrush fb)
            {
                var bg = BackgroundOf(t, w);
                var fg = Blend(fb.Color, EffectiveOpacity(t), bg);
                double r = Contrast(fg, bg);
                bool large = t.FontSize >= 18 || (t.FontSize >= 14 && t.FontWeight.ToOpenTypeWeight() >= 600);
                double need = t.FontFamily.Source.Contains("Icons") ? 3 : large ? 3 : 4.5;
                if (r < need) list.Add($"Hard to read ({r:0.0}:1, needs {need}:1): \"{text}\" – text {Hex(fg)} on {Hex(bg)}");
            }
            if (t.TextWrapping == TextWrapping.NoWrap && t.TextTrimming == TextTrimming.None && Overflows(t))
                list.Add($"Cut off: \"{text}\" (needs {TextWidth(t):0} px, has {t.ActualWidth:0} px)");
        }
        return list;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject d)
    {
        int n = VisualTreeHelper.GetChildrenCount(d);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Descendants(c)) yield return x;
        }
    }

    private static bool IsEnabledChain(DependencyObject d) => d is not UIElement u || u.IsEnabled;

    private static double EffectiveOpacity(DependencyObject d)
    {
        double o = 1;
        for (var p = d; p != null; p = VisualTreeHelper.GetParent(p)) if (p is UIElement u) o *= u.Opacity;
        return o;
    }

    private static Color BackgroundOf(DependencyObject d, Window w)
    {
        var layers = new List<Color>();
        for (var p = VisualTreeHelper.GetParent(d); p != null; p = VisualTreeHelper.GetParent(p))
        {
            // Only what is really painted: a control's own Background is often a theme default that our templates never draw.
            Brush? b = p switch { Border x => x.Background, Panel x => x.Background, _ => null };
            var c = b switch
            {
                SolidColorBrush s => s.Color,
                GradientBrush g when g.GradientStops.Count > 0 => Average(g),
                _ => (Color?)null,
            };
            if (c is not { } col || col.A == 0) continue;
            double op = b!.Opacity * ((p as UIElement)?.Opacity ?? 1);
            layers.Add(Color.FromArgb((byte)(col.A * op), col.R, col.G, col.B));
            if (layers[^1].A == 255) break;
        }
        var baseCol = w.Background is SolidColorBrush wb ? wb.Color : w.Background is GradientBrush wg && wg.GradientStops.Count > 0 ? Average(wg) : Colors.Black;
        var result = Color.FromRgb(baseCol.R, baseCol.G, baseCol.B);
        for (int i = layers.Count - 1; i >= 0; i--) result = Blend(Color.FromRgb(layers[i].R, layers[i].G, layers[i].B), layers[i].A / 255.0, result);
        return result;
    }

    private static Color Average(GradientBrush g)
    {
        double r = 0, gr = 0, b = 0, a = 0; int n = g.GradientStops.Count;
        foreach (var s in g.GradientStops) { r += s.Color.R; gr += s.Color.G; b += s.Color.B; a += s.Color.A; }
        return Color.FromArgb((byte)(a / n), (byte)(r / n), (byte)(gr / n), (byte)(b / n));
    }

    private static Color Blend(Color fg, double alpha, Color bg)
    {
        alpha *= fg.A / 255.0;
        byte m(byte f, byte b) => (byte)Math.Round(f * alpha + b * (1 - alpha));
        return Color.FromRgb(m(fg.R, bg.R), m(fg.G, bg.G), m(fg.B, bg.B));
    }

    private static double Lum(Color c)
    {
        double ch(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * ch(c.R) + 0.7152 * ch(c.G) + 0.0722 * ch(c.B);
    }

    private static double Contrast(Color a, Color b)
    {
        double x = Lum(a), y = Lum(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static double TextWidth(TextBlock t) =>
        new FormattedText(t.Text, CultureInfo.CurrentUICulture, t.FlowDirection, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch),
            t.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(t).PixelsPerDip).WidthIncludingTrailingWhitespace;

    private static bool Overflows(TextBlock t) => TextWidth(t) > t.ActualWidth + t.Padding.Left + t.Padding.Right + 2;
}
