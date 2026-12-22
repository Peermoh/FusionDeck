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

    public static async Task<string> RunAsync(MainWindow w, bool allSkins, Action<string> progress, bool everyScreen = false)
    {
        var root = Path.Combine(Path.GetTempPath(), "PCOptimizer-design-check");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);
        var report = new StringBuilder();
        report.AppendLine($"FusionDeck {typeof(App).Assembly.GetName().Version} design check – {DateTime.Now:g}");
        report.AppendLine($"Window {w.ActualWidth:0}×{w.ActualHeight:0}, DPI scale {VisualTreeHelper.GetDpi(w).DpiScaleX:0.##}, skin in use: {SkinService.Current.Name}");
        report.AppendLine("Rule: text needs 4.5:1 contrast (3:1 for 18 px+ or bold 14 px+).\n");

        var original = w.Background;
        var tags = (everyScreen ? w.AllPageTags() : w.PageTags()).Where(t => !Skip.Contains(t)).ToList();
        if (everyScreen) foreach (var kit in PCOptimizer.Views.ToolkitView.Pages.Keys) if (!tags.Contains(kit)) tags.Add(kit);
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
                    await WaitLoaded(w.PageRoot);
                    string name = $"{tags.IndexOf(tag) + 1:00}-{tag}";
                    if (!everyScreen)
                    {
                        Save(w, Path.Combine(dir, name + ".png"));
                        issues += Note(report, tag, Inspect(w.PageRoot, w));
                        continue;
                    }
                    // Every screen: each tab of a tool page, with every folded section opened, pictured top to bottom.
                    var tools = w.PageRoot is UserControl uc ? PCOptimizer.Helpers.ToolSelection.For(uc) : null;
                    var tabs = w.PageRoot is PCOptimizer.Views.ToolkitView && PCOptimizer.Views.ToolkitView.Pages.TryGetValue(tag, out var spec) ? spec.Tabs
                        : tools?.Names.ToArray() is { Length: > 0 } names ? names
                        : FeatureTabs(w.PageRoot) is { Length: > 0 } pageTabs ? pageTabs : new[] { "" };
                    for (int i = 0; i < tabs.Length; i++)
                    {
                        if (tabs[i].Length > 0)
                        {
                            progress($"{tag}: {tabs[i]}…");
                            if (w.PageRoot is PCOptimizer.Views.ToolkitView tk) tk.OpenTool(tabs[i]);
                            else if (tools != null) tools.Select(tabs[i]);
                            else if (w.PageRoot is DependencyObject page && PCOptimizer.Helpers.Jump.FindTab(page, tabs[i]) is System.Windows.Controls.RadioButton radio) radio.IsChecked = true;
                            await Settle();
                            await WaitLoaded(w.PageRoot);
                        }
                        string shot = tabs[i].Length > 0 ? $"{name}-{i + 1}-{Safe(tabs[i])}" : name;
                        MainScroll(w)?.ScrollToTop();
                        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                        Save(w, Path.Combine(dir, shot + "-window.png"));
                        var opened = OpenAll(w.PageRoot);
                        await Settle();
                        SaveFull(w, Path.Combine(dir, shot + "-full.png"));
                        await SaveScrolled(w, dir, shot, progress);
                        issues += Note(report, tabs[i].Length > 0 ? $"{tag} / {tabs[i]}" : tag, Inspect(w.PageRoot, w));
                        foreach (var e in opened) e.IsExpanded = false;
                    }
                    if (tools != null && w.PageRoot is UserControl back) PCOptimizer.Helpers.ToolSelection.Mount(back);
                    else if (tabs.Length > 1 && w.PageRoot is DependencyObject first && PCOptimizer.Helpers.Jump.FindTab(first, tabs[0]) is System.Windows.Controls.RadioButton firstTab) firstTab.IsChecked = true;
                }
                report.AppendLine();
            }
            if (everyScreen) issues += await CaptureExtras(w, Path.Combine(root, "extras"), report, progress);
        }
        finally
        {
            if (allSkins) { SetColours(w, SkinService.Current); w.Background = original; }
            if (startTag != null) w.Navigate(startTag);
            AppSettings.Current.UiScale = zoom; w.ApplyZoom();
        }
        report.Insert(0, $"Issues found: {issues}\n");
        File.WriteAllText(Path.Combine(root, "report.txt"), report.ToString());

        var zip = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"FusionDeck-{(everyScreen ? "screens" : "design-check")}-{DateTime.Now:yyyyMMdd-HHmm}.zip");
        if (File.Exists(zip)) File.Delete(zip);
        ZipFile.CreateFromDirectory(root, zip);
        try { Directory.Delete(root, true); } catch { }
        ActivityLog.Add("Design check", $"{issues} issue(s), saved {zip}");
        return zip;
    }

    /// <summary>
    /// The parts that are not a menu page: the Appearance page, the folded side menu, the Simple panel and the desktop gadget.
    /// Each is put back the way it was afterwards.
    /// </summary>
    private static async Task<int> CaptureExtras(MainWindow w, string dir, StringBuilder report, Action<string> progress)
    {
        Directory.CreateDirectory(dir);
        int issues = 0;
        report.AppendLine("== Other screens ==");
        try
        {
            progress("Appearance…");
            w.Navigate("studio"); await Settle();
            Save(w, Path.Combine(dir, "01-appearance-window.png")); SaveFull(w, Path.Combine(dir, "01-appearance-full.png"));
            issues += Note(report, "appearance", Inspect(w.PageRoot, w));
            w.Navigate("dashboard"); await Settle();
        }
        catch (Exception ex) { report.AppendLine($"  [appearance] could not be pictured: {ex.Message}"); }

        if (w.CanFoldPane)
        {
            bool was = w.PaneOpen;
            try
            {
                progress("Side menu folded and open…");
                w.SetPaneForCapture(false); await Settle(); await Task.Delay(400);
                Save(w, Path.Combine(dir, "02-menu-folded.png"));
                w.SetPaneForCapture(true); await Settle(); await Task.Delay(400);
                Save(w, Path.Combine(dir, "03-menu-open.png"));
            }
            catch (Exception ex) { report.AppendLine($"  [side menu] could not be pictured: {ex.Message}"); }
            finally { w.SetPaneForCapture(was); }
        }

        var simple = Application.Current.Windows.OfType<PCOptimizer.Windows.SimpleWindow>().FirstOrDefault();
        bool madeSimple = simple == null;
        try
        {
            progress("Simple panel…");
            if (simple == null) { simple = new PCOptimizer.Windows.SimpleWindow { ShowActivated = false, ShowInTaskbar = false }; simple.Show(); }
            await Settle(); await Task.Delay(1500); // live readings fill in
            Save(simple, Path.Combine(dir, "04-simple-panel.png"));
            if (Descendants(simple).OfType<ScrollViewer>().FirstOrDefault() is ScrollViewer sv && sv.Content is FrameworkElement body) SaveElement(body, simple.Background, Path.Combine(dir, "04-simple-panel-full.png"));
            issues += Note(report, "simple panel", Inspect(simple, simple));
        }
        catch (Exception ex) { report.AppendLine($"  [simple panel] could not be pictured: {ex.Message}"); }
        finally { if (madeSimple) simple?.Close(); }

        issues += await CaptureWindows(w, dir, report, progress);

        if (Application.Current is App app)
        {
            bool shown = app.GadgetVisible;
            try
            {
                progress("Desktop gadget…");
                if (!shown) app.SetGadgetVisible(true);
                await Settle(); await Task.Delay(2500); // first readings
                if (Application.Current.Windows.OfType<PCOptimizer.Windows.GadgetWindow>().FirstOrDefault() is { } g)
                {
                    // The gadget is see-through: picture it over a dark desktop-like colour (on light grey it looked unreadable
                    // and gave false "hard to read" warnings).
                    var desk = new SolidColorBrush(Color.FromRgb(0x1E, 0x24, 0x30));
                    Save(g, Path.Combine(dir, "05-gadget.png"), desk);
                    issues += Note(report, "gadget", Inspect(g, g, desk.Color));
                }
            }
            catch (Exception ex) { report.AppendLine($"  [gadget] could not be pictured: {ex.Message}"); }
            finally { if (!shown) app.SetGadgetVisible(false); }
        }
        report.AppendLine();
        return issues;
    }

    /// <summary>
    /// The separate windows and a confirmation box, each opened for a moment and closed again. Nothing in them is
    /// pressed: the firewall prompt is a preview for a made-up program, the recovery key is a dummy and is never saved.
    /// </summary>
    private static async Task<int> CaptureWindows(MainWindow w, string dir, StringBuilder report, Action<string> progress)
    {
        int issues = 0;
        var shots = new (string Name, Func<Window> Make, Action<Window>? Before)[]
        {
            ("06-confirm-dialog", () => new SkinDialog(w, "Example question: apply this change?\n\nThis box is only pictured – nothing is changed.", "Example", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No), null),
            ("07-firewall-prompt", () => PCOptimizer.Windows.AskNetworkWindow.Preview(), null),
            ("08-browser-extension", () => new PCOptimizer.Windows.BrowserExtensionWindow(), null),
            ("09-driver-helper", () => new PCOptimizer.Windows.DriverHelperWindow(), null),
            ("10-recovery-key", () => new PCOptimizer.Windows.RecoveryKeyWindow("EXAMPLE-0000-0000-0000-0000", "Example only – this key is not real and is not saved.", () => false),
                x => { if (x is PCOptimizer.Windows.RecoveryKeyWindow rk) rk.SavedBox.IsChecked = true; }),
        };
        foreach (var (name, make, before) in shots)
        {
            Window? win = null;
            try
            {
                progress($"Window: {name[3..]}…");
                win = make();
                win.ShowActivated = false;
                win.ShowInTaskbar = false;
                if (win.Owner == null && w.IsVisible) win.Owner = w;
                win.Show();
                await Settle();
                Save(win, Path.Combine(dir, name + ".png"));
                issues += Note(report, name[3..], Inspect(win, win));
            }
            catch (Exception ex) { report.AppendLine($"  [{name[3..]}] could not be pictured: {ex.Message}"); }
            finally
            {
                try { if (win != null) { before?.Invoke(win); win.Close(); } } catch { }
            }
        }
        report.AppendLine("  (The vault Backup window is left out on purpose, like the Vault and Passwords pages: it shows your cloud account names.)");
        report.AppendLine("  (The tray menu is a Windows menu, not a FusionDeck window, so it can't be pictured from inside the app.)");
        return issues;
    }

    private static void SaveElement(FrameworkElement el, Brush? background, string file)
    {
        if (el.ActualWidth < 1 || el.ActualHeight < 1) return;
        var dpi = VisualTreeHelper.GetDpi(el);
        double width = el.ActualWidth, height = el.ActualHeight;
        var bmp = new RenderTargetBitmap((int)(width * dpi.DpiScaleX), (int)(height * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(background ?? Brushes.Black, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(el) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, width, height) }, null, new Rect(0, 0, width, height));
        }
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    private static int Note(StringBuilder report, string where, List<string> found)
    {
        foreach (var f in found.Distinct().Take(40)) report.AppendLine($"  [{where}] {f}");
        return found.Count;
    }

    /// <summary>Opens every folded section on the page; returns the ones opened so they can be folded again.</summary>
    private static List<Expander> OpenAll(DependencyObject? root)
    {
        var opened = new List<Expander>();
        if (root == null) return opened;
        // Opening one can reveal more inside it, so repeat a few times.
        for (int pass = 0; pass < 3; pass++)
        {
            bool any = false;
            if (root is UIElement u) u.UpdateLayout();
            foreach (var e in Descendants(root).OfType<Expander>().ToList())
                if (!e.IsExpanded && e.IsVisible) { e.IsExpanded = true; opened.Add(e); any = true; }
            if (!any) break;
        }
        return opened;
    }

    /// <summary>The whole length of the page's main scroll area, not just what fits in the window.</summary>
    /// <summary>The page's own scroll area (the menu on the left has one too).</summary>
    private static ScrollViewer? MainScroll(Window w) =>
        (w as MainWindow)?.PageRoot is DependencyObject r ? Descendants(r).OfType<ScrollViewer>()
            .Where(s => s.IsVisible && s.Content is FrameworkElement && s.TemplatedParent is not System.Windows.Controls.Primitives.TextBoxBase && s.ActualHeight > 120).OrderByDescending(s => s.ExtentHeight * s.ActualWidth).FirstOrDefault() : null;

    /// <summary>
    /// Scrolls the page down one screen at a time and takes a real window shot at each stop,
    /// so everything below the fold is pictured exactly as it looks on screen.
    /// </summary>
    private static async Task SaveScrolled(Window w, string dir, string shot, Action<string> progress)
    {
        var scroll = MainScroll(w);
        if (scroll == null || scroll.ScrollableHeight < 1 || scroll.ViewportHeight < 50) return;
        double step = Math.Max(50, scroll.ViewportHeight * 0.85); // a little overlap so nothing falls between two shots
        int count = (int)Math.Min(40, Math.Ceiling(scroll.ScrollableHeight / step)); // cap very long pages
        for (int n = 1; n <= count; n++)
        {
            progress($"{shot}: scrolling {n}/{count}…");
            scroll.ScrollToVerticalOffset(Math.Min(scroll.ScrollableHeight, n * step));
            await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(250);
            Save(w, Path.Combine(dir, $"{shot}-scroll{n:00}.png"));
            if (scroll.VerticalOffset >= scroll.ScrollableHeight - 1) break;
        }
        scroll.ScrollToTop();
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void SaveFull(Window w, string file)
    {
        var scroll = MainScroll(w);
        if (scroll?.Content is not FrameworkElement content || content.ActualWidth < 1 || content.ActualHeight < 120) { Save(w, file); return; }
        var dpi = VisualTreeHelper.GetDpi(w);
        double width = content.ActualWidth, height = content.ActualHeight;
        double scale = Math.Min(dpi.DpiScaleX, 14000 / height); // keep very long pages within a size image viewers open
        var bmp = new RenderTargetBitmap(Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(w.Background, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, width, height) }, null, new Rect(0, 0, width, height));
        }
        bmp.Render(visual);
        if (Blank(bmp)) { Save(w, file); return; } // some pages don't draw through a brush: fall back to the window shot
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    /// <summary>True when the picture is one flat colour (nothing was drawn).</summary>
    private static bool Blank(BitmapSource bmp)
    {
        int wPx = bmp.PixelWidth, hPx = bmp.PixelHeight;
        var row = new byte[wPx * 4];
        uint first = 0; bool haveFirst = false;
        for (int y = 0; y < hPx; y += Math.Max(1, hPx / 60))
        {
            bmp.CopyPixels(new Int32Rect(0, y, wPx, 1), row, row.Length, 0);
            for (int x = 0; x < wPx; x += Math.Max(1, wPx / 60))
            {
                uint px = BitConverter.ToUInt32(row, x * 4);
                if (!haveFirst) { first = px; haveFirst = true; }
                else if (px != first) return false;
            }
        }
        return true;
    }

    private static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    /// <summary>
    /// Lists that fill in the background (startup services, installed programs…) show a spinner or a "Reading…" line
    /// first. Wait – up to 12 s – until that is gone, so the picture shows the loaded page.
    /// </summary>
    private static async Task WaitLoaded(DependencyObject? root)
    {
        if (root == null) return;
        static bool Busy(DependencyObject r) => Descendants(r).Any(d =>
            d is ProgressBar { IsIndeterminate: true, IsVisible: true } ||
            d is TextBlock { IsVisible: true } t && t.Text is { Length: > 0 and < 160 } x && x.TrimEnd().EndsWith("…") &&
                (x.StartsWith("Reading") || x.StartsWith("Loading") || x.StartsWith("Looking") || x.StartsWith("Scanning") || x.StartsWith("Checking")));
        for (int i = 0; i < 24 && Busy(root); i++) await Task.Delay(500);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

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

    private static void Save(Window w, string file, Brush? backdrop = null)
    {
        if (w.Content is not FrameworkElement root || root.ActualWidth < 1) return;
        var dpi = VisualTreeHelper.GetDpi(w);
        var bmp = new RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
        {
            if (backdrop != null) dc.DrawRectangle(backdrop, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            dc.DrawRectangle(w.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        bmp.Render(bg);
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    // ---------- checks ----------

    private static List<string> Inspect(DependencyObject? root, Window w, Color? backdrop = null)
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
                var bg = BackgroundOf(t, w, backdrop);
                var fg = Blend(fb.Color, EffectiveOpacity(t), bg);
                double r = Contrast(fg, bg);
                bool large = t.FontSize >= 18 || (t.FontSize >= 14 && t.FontWeight.ToOpenTypeWeight() >= 600);
                double need = t.FontFamily.Source.Contains("Icons") ? 3 : large ? 3 : 4.5;
                if (r < need) list.Add($"Hard to read ({r:0.0}:1, needs {need}:1): \"{text}\" – text {Hex(fg)} on {Hex(bg)}");
            }
            if (t.TextWrapping == TextWrapping.NoWrap && t.TextTrimming == TextTrimming.None && Overflows(t))
                list.Add($"Cut off: \"{text}\" (needs {TextWidth(t):0} px, has {t.ActualWidth:0} px)");
            else if (SpillsOutOfCard(t) is double over)
                list.Add($"Cut off by its card: \"{text}\" ({over:0} px past the edge)");
        }
        return list;
    }

    /// <summary>The tab names of a page with a tab bar (Startup, System Info, Firewall, Tor and VPN, Disk tools, Privacy), so each tab is pictured.</summary>
    static string[] FeatureTabs(object? page)
    {
        if (page is not FrameworkElement fe || fe.FindName("FeatureTabs") is not FrameworkElement bar) return Array.Empty<string>();
        return Descendants(bar).OfType<System.Windows.Controls.RadioButton>().Select(r => r.Content as string ?? "").Where(t => t.Length > 0).Distinct().ToArray();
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

    /// <summary>Text wider than the card it sits in is clipped by the card even when the text itself has room.</summary>
    private static double? SpillsOutOfCard(TextBlock t)
    {
        for (var p = VisualTreeHelper.GetParent(t); p != null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is not Border b || b.CornerRadius.TopLeft < 4 || b.ActualWidth < 40) continue;
            try
            {
                var box = t.TransformToAncestor(b).TransformBounds(new Rect(0, 0, Math.Min(t.ActualWidth, TextWidth(t) + t.Padding.Left + t.Padding.Right), t.ActualHeight));
                double over = box.Right - (b.ActualWidth - b.BorderThickness.Right);
                return over > 2 ? over : null;
            }
            catch (InvalidOperationException) { return null; }
        }
        return null;
    }

    private static bool IsEnabledChain(DependencyObject d) => d is not UIElement u || u.IsEnabled;

    private static double EffectiveOpacity(DependencyObject d)
    {
        double o = 1;
        for (var p = d; p != null; p = VisualTreeHelper.GetParent(p)) if (p is UIElement u) o *= u.Opacity;
        return o;
    }

    private static Color BackgroundOf(DependencyObject d, Window w, Color? backdrop = null)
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
        if (baseCol.A < 255)
        {
            // a see-through window: whatever is behind it (the dark backdrop used for the picture), then the window's tint
            var under = backdrop ?? Color.FromRgb(0x1E, 0x24, 0x30);
            baseCol = Blend(Color.FromRgb(baseCol.R, baseCol.G, baseCol.B), baseCol.A / 255.0, under);
        }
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
