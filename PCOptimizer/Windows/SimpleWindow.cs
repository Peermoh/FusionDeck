using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Windows;

/// <summary>
/// The Simple panel: a status header and a grid of large icon tiles (Mode, Battery, Screen, Keyboard, Clean, Internet,
/// Temperature limit, More). Each tile shows its current value; clicking it opens that tile's choices in place, under its
/// row (one open at a time; Esc or clicking the tile again closes it). Rows only appear when this PC supports them
/// (Services/DeviceCaps). Every change asks first. Follows the app skin (own title bar, skin brushes).
/// Reads temperature and the fan every 3 s while it is open and not minimised, nothing otherwise.
/// </summary>
public sealed class SimpleWindow : Window
{
    static AppSettings S => AppSettings.Current;
    static string? openTile; // remembered while the app runs
    readonly StackPanel rows = new();
    readonly TextBlock status = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 2, 10) };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly Stat tempStat = new("therm", "temperature"), fanStat = new("fan", "fan"), powerStat = new("plug", "power");
    bool? boost;
    string? powerMode;
    bool cleaning, fixing;
    string? lastClean;      // "Freed 1.2 GB" after a clean in this panel (never a guess)
    string? focusTag;       // keeps keyboard focus on the same choice after the panel is redrawn
    bool animateOpen, focusOpen;
    Border? openPanel;

    const string Efficiency = "Best power efficiency", Balanced = "Balanced", Performance = "Best performance";

    static bool Motion => S.MotionMode != 0 && SystemParameters.ClientAreaAnimation;

    public SimpleWindow()
    {
        Title = "FusionDeck – Simple";
        Width = 432; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.CanMinimize;
        WindowStyle = WindowStyle.None;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 36, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        ApplySkin();
        SetResourceReference(BackgroundProperty, "BgBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(FontFamilyProperty, "AppFont");
        FontSize = 13;
        try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.ico")); } catch { }

        // ---- title bar (skin coloured, minimise + close only)
        var bar = new DockPanel { Height = 36, LastChildFill = true };
        bar.SetResourceReference(Panel.BackgroundProperty, "BgBrush");
        var close = Caption("\uE8BB", "Close", "CaptionClose", () => Close());
        var min = Caption("\uE921", "Minimize", "CaptionButton", () => WindowState = WindowState.Minimized);
        DockPanel.SetDock(close, Dock.Right); DockPanel.SetDock(min, Dock.Right);
        bar.Children.Add(close); bar.Children.Add(min);
        var logo = ListUi.Glass("pulse", 20); logo.Margin = new Thickness(12, 0, 8, 0);
        bar.Children.Add(logo);
        var caption = new TextBlock { Text = "FusionDeck · Simple", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        bar.Children.Add(caption);

        // ---- body
        var root = new StackPanel { Margin = new Thickness(16, 6, 16, 14) };

        var head = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 12) };
        var full = new Button { Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock { Text = "Open full app  →" }, ToolTip = "Open the full app on its Home page" };
        AutomationProperties.SetName(full, "Open the full FusionDeck app");
        full.Click += (_, _) => { (Application.Current as App)?.ShowMainWindow(force: true); Close(); };
        DockPanel.SetDock(full, Dock.Right);
        head.Children.Add(full);
        var appArt = ListUi.Glass("pulse", 40); appArt.Margin = new Thickness(-4, 0, 8, 0);
        DockPanel.SetDock(appArt, Dock.Left);
        head.Children.Add(appArt);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = DeviceInfo.Friendly, FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var sub = new TextBlock { Text = "FusionDeck · Simple", FontSize = 12 };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        names.Children.Add(sub);
        head.Children.Add(names);
        root.Children.Add(head);

        // live readings: temperature · fan · power, one line of three chips
        var stats = new UniformGrid { Rows = 1, Margin = new Thickness(0, 0, -6, 12) };
        AutomationProperties.SetName(stats, "Live readings");
        stats.Children.Add(tempStat.View); stats.Children.Add(fanStat.View); stats.Children.Add(powerStat.View);
        if (AsusAcpi.Instance == null) fanStat.View.Visibility = Visibility.Collapsed; // no fan reading on this PC: no chip
        root.Children.Add(stats);

        status.SetResourceReference(TextBlock.ForegroundProperty, "AccentLightBrush");
        status.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        root.Children.Add(status);
        root.Children.Add(rows);

        var foot = new DockPanel { Margin = new Thickness(2, 6, 2, 0), LastChildFill = false };
        var start = new CheckBox { Content = "Open Simple at start", IsChecked = S.SimpleStart, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
        AutomationProperties.SetName(start, "Open this panel instead of the full app");
        start.ToolTip = "Open this panel instead of the full app";
        start.Click += (_, _) => { S.SimpleStart = start.IsChecked == true; S.Save(); };
        foot.Children.Add(start);
        var all = Link("All tools", OpenAllTools, "\uE8A9"); all.Margin = new Thickness(14, 0, 0, 0);
        all.ToolTip = "Open the full app with the tool menu and search ready";
        AutomationProperties.SetName(all, "All tools");
        var settings = Link("Settings", () => OpenTool("settings"), "\uE713");
        settings.ToolTip = "Open FusionDeck's settings page";
        AutomationProperties.SetName(settings, "App settings");
        DockPanel.SetDock(all, Dock.Right); DockPanel.SetDock(settings, Dock.Right);
        foot.Children.Add(all); foot.Children.Add(settings);
        root.Children.Add(foot);

        var scroll = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = Math.Max(300, Math.Min(760, SystemParameters.WorkArea.Height - 80)) };
        var layout = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        layout.Children.Add(bar); layout.Children.Add(scroll);
        var frame = new Border { Child = layout, BorderThickness = new Thickness(1) };
        frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        Content = frame;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || openTile == null) return;
            string was = openTile;
            Toggle(was);   // closes it and puts focus back on its tile
            e.Handled = true;
        };
        Activated += (_, _) => ApplySkin(); // the skin may have changed in the full app
        timer.Tick += async (_, _) => await SafeTick.Run("Simple panel", ReadLive);
        Loaded += async (_, _) =>
        {
            powerMode = PerformanceService.GetPowerMode();
            Build(); await ReadLive(); if (!closed) timer.Start();
            boost = await ReadBoost();
            Build();
        };
        Closed += (_, _) => { closed = true; timer.Stop(); };
        StateChanged += (_, _) => { if (!closed) timer.IsEnabled = WindowState != WindowState.Minimized; };
    }

    /// <summary>The same colours, shapes and font the full window paints with (it keeps its own copy in its resources).</summary>
    void ApplySkin()
    {
        try
        {
            var look = Aurora.Style;
            var skin = look.Auto ? SkinService.Find(Aurora.Scheduled(DateTime.Now)) : SkinService.Find(S.Skin);
            var d = SkinService.BuildResources(skin, S.Theme, S.Accent);
            Aurora.Apply(d, look);
            foreach (var key in d.Keys) Resources[key] = d[key];
        }
        catch { /* falls back to the application colours */ }
    }

    static Button Caption(string glyph, string name, string style, Action click)
    {
        var b = new Button { Content = glyph, ToolTip = name };
        b.SetResourceReference(StyleProperty, style);
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    async Task ReadLive()
    {
        var a = AsusAcpi.Instance;
        var r = await Task.Run(() => (TemperatureService.ReadCelsius(), a?.FanRpm(AsusAcpi.CpuFan)));
        if (r.Item1 is double t)
            tempStat.Set($"{t:0} °C", t < 60 ? "cool" : t < 80 ? "warm" : "hot", t < 60 ? null : t < 80 ? "WarnBrush" : "BadBrush");
        else tempStat.Set("—", "temperature", null);
        if (r.Item2 is int c) fanStat.Set(c == 0 ? "Off" : $"{c:N0}", c == 0 ? "fan stopped" : "RPM fan", null);
        else fanStat.Set("—", "fan", null);

        bool plugged = AsusControl.OnCharger;
        var ps = System.Windows.Forms.SystemInformation.PowerStatus;
        bool noBattery = ps.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery);
        float pct = ps.BatteryLifePercent;
        string value = noBattery ? "AC" : pct is >= 0 and <= 1 ? $"{pct * 100:0} %" : "—";
        string cap = noBattery ? "no battery" : plugged ? "plugged in" : "on battery";
        powerStat.Set(value, cap, !noBattery && !plugged && pct is >= 0 and < 0.2f ? "WarnBrush" : null);
        powerStat.Art(plugged ? "plug" : "battery");
    }

    static async Task<bool?> ReadBoost()
    {
        try { var (_, b, _) = await CpuLimits.CurrentAsync(); return b; } catch { return null; }
    }

    // ---------- layout ----------

    /// <summary>One live reading chip: picture, big value, small caption.</summary>
    sealed class Stat
    {
        public readonly Border View;
        readonly TextBlock value = new() { Text = "—", FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock caption = new() { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly Image art;
        string picture;
        public Stat(string picture, string label)
        {
            this.picture = picture;
            art = ListUi.Glass(picture, 30);
            art.Margin = new Thickness(0, 0, 8, 0);
            caption.Text = label;
            caption.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
            value.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(value); text.Children.Add(caption);
            var row = new DockPanel();
            DockPanel.SetDock(art, Dock.Left);
            row.Children.Add(art); row.Children.Add(text);
            View = new Border { Child = row, Padding = new Thickness(10, 8, 8, 8), Margin = new Thickness(0, 0, 6, 0), BorderThickness = new Thickness(1) };
            View.SetResourceReference(Border.BackgroundProperty, "InputBrush");
            View.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            View.SetResourceReference(Border.CornerRadiusProperty, "PanelRadius");
            AutomationProperties.SetName(View, label);
        }
        public void Set(string v, string c, string? brush)
        {
            value.Text = v; caption.Text = c;
            if (brush != null) value.SetResourceReference(TextBlock.ForegroundProperty, brush);
            else value.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            AutomationProperties.SetName(View, $"{c}: {v}");
            View.ToolTip = $"{v} · {c}";
        }
        public void Art(string name)
        {
            if (name == picture) return;
            picture = name;
            try { art.Source = GlassArt.Tile(name, null, "", Application.Current?.TryFindResource("IconFont") as FontFamily ?? new FontFamily("Segoe Fluent Icons")); } catch { }
        }
    }

    /// <summary>A tile: name, picture, current value; Changed = a non-default value FusionDeck itself recorded setting (green dot);
    /// Differs = live Windows state is not the default but FusionDeck has no record of setting it (accent dot); Custom = no preset matches (amber value).</summary>
    sealed record TileInfo(string Key, string Name, string Picture, string Value, string Help, Action<StackPanel> Fill, bool Changed = false, bool Custom = false, bool Differs = false, string? ValueTip = null);

    static Button Link(string text, Action click, string? glyph = null)
    {
        object content = text;
        if (glyph != null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var ic = new TextBlock { Text = glyph, FontSize = 13, Margin = new Thickness(0, 1, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            ic.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            sp.Children.Add(ic); sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            content = sp;
        }
        var b = new Button { Content = content, Margin = new Thickness(0), Padding = new Thickness(0), MinHeight = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(BorderBrushProperty, "BgBrush");
        b.SetResourceReference(ForegroundProperty, "AccentLightBrush");
        b.Click += (_, _) => click();
        return b;
    }

    void Build()
    {
        status.Visibility = string.IsNullOrEmpty(status.Text) ? Visibility.Collapsed : Visibility.Visible;
        rows.Children.Clear();
        openPanel = null;
        var a = AsusAcpi.Instance;
        var tiles = new List<TileInfo>();

        // MODE – the one main choice
        if (powerMode != null)
        {
            string? now = CurrentMode(a);
            // Only the fan mode is recorded by FusionDeck; the Windows power mode is read live and may have been set elsewhere.
            bool fanByUs = a != null && S.AsusFanMode is AsusAcpi.ModeSilent or AsusAcpi.ModeTurbo && now is "Quiet" or "Max";
            tiles.Add(new TileInfo("Mode", "Mode", "gauge", now ?? "Custom", "Windows power mode and the fans together", p =>
            {
                Choices(p, "Mode", new[]
                {
                    new Opt("Quiet", now == "Quiet", () => SetMode("Quiet"), "cool & silent", "moon"),
                    new Opt("Balanced", now == "Balanced", () => SetMode("Balanced"), "everyday", "gauge"),
                    new Opt("Max", now == "Max", () => SetMode("Max"), a != null ? "needs charger" : "fastest", "bolt"),
                });
                if (now == null) Hint(p, "Custom: your own mix under More › Advanced. Pick a mode to go back to a preset.", "WarnBrush");
                else Hint(p, a != null ? "Sets the Windows power mode and the fans together. Asks before changing." : "Sets the Windows power mode. Asks before changing.");
            }, Changed: fanByUs, Custom: now == null, Differs: !fanByUs && now is "Quiet" or "Max"));
        }

        // BATTERY
        if (BatteryLimit.Problem() == null)
        {
            int? lim = S.BatteryChargeLimit is >= 40 and <= 100 ? S.BatteryChargeLimit : null;   // 0 = not set by FusionDeck
            tiles.Add(new TileInfo("Battery", "Battery", "battery", lim is { } l ? $"{l} %" : "—", "Stop charging at", p =>
            {
                Label(p, "Stop charging at");
                Choices(p, "Stop charging at", new[]
                {
                    new Opt("60 %", lim == 60, () => Charge(60), "longest life"),
                    new Opt("80 %", lim == 80, () => Charge(80), "recommended"),
                    new Opt("100 %", lim == 100, () => Charge(100), "full charge"),
                });
                Hint(p, lim == null ? "Not set by FusionDeck, so the current limit is unknown. 80 % keeps the battery healthy for longer when the laptop is mostly plugged in."
                                    : "80 % keeps the battery healthy for longer when the laptop is mostly plugged in.");
            }, Changed: lim < 100, ValueTip: lim == null ? "Not set by FusionDeck" : null));
        }

        // SCREEN
        var rates = new List<int>();
        try { rates = DisplayRate.Rates().Distinct().OrderBy(x => x).ToList(); } catch { }
        if (rates.Count > 1)
        {
            int now = 0; try { now = DisplayRate.Current(); } catch { }
            var pick = rates.Count > 3 ? new List<int> { rates[0], rates[^1] } : rates;
            tiles.Add(new TileInfo("Screen", "Screen", "monitor", now > 0 ? $"{now} Hz" : "—", "Refresh rate", p =>
            {
                Label(p, "Refresh rate");
                Choices(p, "Refresh rate", pick.Select(hz => new Opt($"{hz} Hz", hz == now, () => Refresh(hz),
                    hz == pick[0] ? "saves battery" : hz == pick[^1] ? "smoothest" : null)).ToArray());
                Hint(p, "A lower rate saves battery; a higher one makes motion smoother. The screen may flicker for a moment.");
            }));
        }

        // KEYBOARD
        if (AsusControl.HasKeyboard)
        {
            int? k = AsusControl.KeyboardLevelRead;   // null = read failed or out of range
            string[] levels = { "Off", "Low", "Medium", "High" };
            tiles.Add(new TileInfo("Keyboard", "Keyboard", "keyboard", k is { } kv ? levels[kv] : "—", "Keyboard light", p =>
            {
                Label(p, "Keyboard light");
                Choices(p, "Keyboard light", levels.Select((l, i) => new Opt(l, k == i, () => Keyboard(i))).ToArray());
            }));
        }

        // QUICK ACTIONS
        tiles.Add(new TileInfo("Clean", "Clean", "trash", cleaning ? "Cleaning…" : lastClean ?? "Junk files", "Clean junk files", p =>
            Action(p, cleaning ? "Cleaning…" : "Clean junk files", "Temporary files, caches and logs. You see the size and confirm first.", Clean)));
        tiles.Add(new TileInfo("Internet", "Internet", "wifi", fixing ? "Fixing…" : "Quick fix", "Fix internet connection", p =>
            Action(p, fixing ? "Fixing…" : "Fix internet connection", "Clears the website address cache and asks the router for a new address.", FixInternet)));

        // TEMPERATURE LIMIT
        if (DeviceCaps.TemperatureGuard)
            tiles.Add(new TileInfo("Temp", "Temp limit", "therm", S.ThermalGuardEnabled ? $"{S.ThermalThreshold} °C" : "Off", "Temperature limit", FillGuard, Changed: S.ThermalGuardEnabled));

        // MORE – the separate knobs
        string dns = "";
        try { dns = NetworkService.CurrentDnsServers(); } catch { }
        var dnsNow = NetworkService.Providers.FirstOrDefault(p => dns.Contains(p.Primary));
        // Green only for what FusionDeck recorded (boost off on the CPU page, an undervolt it applied); live boost/DNS state it has no record of gets the neutral accent.
        bool advByUs = S.CpuBoostOff || CurveTrial.KeptOffset != 0;
        bool advDiffers = !advByUs && (boost == false || dnsNow != null);
        tiles.Add(new TileInfo("More", "More", "more", "Advanced", "Power mode, fans, CPU boost, undervolt, DNS", p => BuildAdvanced(p, a, dnsNow), Changed: advByUs, Differs: advDiffers));

        if (openTile != null && tiles.All(t => t.Key != openTile)) openTile = null;

        const int perRow = 4;
        var grid = new StackPanel();
        AutomationProperties.SetName(grid, "Quick settings");
        for (int i = 0; i < tiles.Count; i += perRow)
        {
            var row = new UniformGrid { Columns = perRow, Margin = new Thickness(0, 0, -8, 0) };
            var chunk = tiles.Skip(i).Take(perRow).ToList();
            foreach (var t in chunk) row.Children.Add(Tile(t));
            rows.Children.Add(row);
            if (chunk.FirstOrDefault(t => t.Key == openTile) is { } open) rows.Children.Add(OptionsPanel(open));
        }

        RestoreFocus();
    }

    Button Tile(TileInfo t)
    {
        bool open = openTile == t.Key;
        var art = ListUi.Glass(t.Picture, 46);
        art.HorizontalAlignment = HorizontalAlignment.Center;
        art.Margin = new Thickness(0, 0, 0, 6);
        var name = new TextBlock { Text = t.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var value = new TextBlock { Text = t.Value, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
        value.SetResourceReference(TextBlock.ForegroundProperty, t.Custom ? "WarnBrush" : t.Changed ? "GoodBrush" : t.Differs ? "AccentLightBrush" : "SubTextBrush");
        if (t.Custom) value.FontWeight = FontWeights.SemiBold;
        if (t.ValueTip != null) value.ToolTip = t.ValueTip;
        var stack = new StackPanel();
        stack.Children.Add(art); stack.Children.Add(name); stack.Children.Add(value);
        var body = new Grid();
        body.Children.Add(stack);
        if (t.Changed || t.Custom || t.Differs)
        {
            var dot = new Ellipse { Width = 9, Height = 9, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -4, -6, 0), StrokeThickness = 1.5 };
            dot.SetResourceReference(Shape.FillProperty, t.Custom ? "WarnBrush" : t.Changed ? "GoodBrush" : "AccentBrush");
            dot.SetResourceReference(Shape.StrokeProperty, "CardBrush");
            dot.ToolTip = t.Custom ? "Custom mix – no preset matches" : t.Changed ? "Changed by FusionDeck" : "Not the Windows default";
            body.Children.Add(dot);
        }
        var b = new Button { Content = body, Padding = new Thickness(6, 10, 6, 10), Margin = new Thickness(0, 0, 8, 8), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Tag = "tile|" + t.Key, ToolTip = t.Help };
        b.SetResourceReference(BackgroundProperty, open ? "SelectedBrush" : "CardBrush");
        b.SetResourceReference(BorderBrushProperty, open ? "AccentBrush" : "BorderBrush");
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        string state = t.Custom ? ", custom – no preset matches" : t.Changed ? ", changed by FusionDeck" : t.Differs ? ", not the Windows default" : t.ValueTip != null ? ", " + t.ValueTip.ToLowerInvariant() : "";
        AutomationProperties.SetName(b, $"{t.Name}: {t.Value}{state}");
        AutomationProperties.SetHelpText(b, (open ? "Options shown. Press again or Esc to close. " : "Shows the options. ") + t.Help);
        AutomationProperties.SetItemStatus(b, open ? "Expanded" : "Collapsed");
        b.Click += (_, _) => Toggle(t.Key);
        return b;
    }

    void Toggle(string key)
    {
        bool opening = openTile != key;
        openTile = opening ? key : null;
        animateOpen = opening; focusOpen = opening;
        focusTag = opening ? null : "tile|" + key;
        Build();
    }

    /// <summary>The open tile's options, shown in place under its row.</summary>
    Border OptionsPanel(TileInfo t)
    {
        var body = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var x = new Button { Content = "\uE711", Padding = new Thickness(0), Width = 30, Height = 30, MinHeight = 0, Margin = new Thickness(0), Background = Brushes.Transparent, ToolTip = "Close (Esc)", Tag = "close|" + t.Key };
        x.SetResourceReference(FontFamilyProperty, "IconFont");
        x.SetResourceReference(BorderBrushProperty, "CardBrush");
        x.SetResourceReference(ForegroundProperty, "SubTextBrush");
        AutomationProperties.SetName(x, $"Close {t.Name} options");
        x.Click += (_, _) => Toggle(t.Key);
        DockPanel.SetDock(x, Dock.Right);
        head.Children.Add(x);
        var art = ListUi.Glass(t.Picture, 26); art.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(art, Dock.Left);
        head.Children.Add(art);
        var title = new TextBlock { Text = t.Help, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        head.Children.Add(title);
        body.Children.Add(head);
        t.Fill(body);

        var panel = new Border { Child = body, Padding = new Thickness(14, 10, 14, 14), Margin = new Thickness(0, 0, 0, 10), BorderThickness = new Thickness(1) };
        panel.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        panel.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        panel.SetResourceReference(Border.CornerRadiusProperty, "CardRadius");
        AutomationProperties.SetName(panel, $"{t.Name} options");
        openPanel = panel;

        if (animateOpen && Motion)
        {
            var move = new TranslateTransform(0, -8);
            panel.RenderTransform = move;
            panel.Opacity = 0;
            var time = new Duration(TimeSpan.FromMilliseconds(170));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time) { EasingFunction = ease });
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-8, 0, time) { EasingFunction = ease });
        }
        animateOpen = false;
        return panel;
    }

    void FillGuard(StackPanel adv)
    {
        Choices(adv, "Temperature limit", new[] { new Opt("Off", !S.ThermalGuardEnabled, () => Guard(false)), new Opt($"On · {S.ThermalThreshold} °C", S.ThermalGuardEnabled, () => Guard(true)) });
        if (S.ThermalGuardEnabled)
        {
            var bar = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var value = new TextBlock { Text = $"{S.ThermalThreshold} °C", Width = 52, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
            DockPanel.SetDock(value, Dock.Right);
            var slider = new Slider { Minimum = 60, Maximum = 95, Value = Math.Clamp(S.ThermalThreshold, 60, 95), SmallChange = 1, LargeChange = 5 };
            AutomationProperties.SetName(slider, "Temperature limit in degrees");
            slider.ValueChanged += (_, e) => value.Text = $"{e.NewValue:0} °C";
            slider.PreviewMouseUp += (_, _) => SaveThreshold((int)slider.Value);
            slider.KeyUp += (_, ke) => { if (ke.Key is System.Windows.Input.Key.Left or System.Windows.Input.Key.Right or System.Windows.Input.Key.Up or System.Windows.Input.Key.Down or System.Windows.Input.Key.Home or System.Windows.Input.Key.End or System.Windows.Input.Key.PageUp or System.Windows.Input.Key.PageDown) SaveThreshold((int)slider.Value); };
            bar.Children.Add(value); bar.Children.Add(slider);
            adv.Children.Add(bar);
        }
        Hint(adv, S.ThermalGuardEnabled ? "Slows the CPU down when it reaches this temperature. Recommended: keep it on." : "Off: only the CPU's own limit (about 95 °C) applies.");
    }

    void BuildAdvanced(StackPanel adv, AsusAcpi? a, DnsProvider? current)
    {
        bool first = true;
        double Top() { double t = first ? 0 : 12; first = false; return t; }
        if (powerMode != null)
        {
            Label(adv, "Windows power mode", Top());
            Choices(adv, "Windows power mode", new[] { new Opt("Efficiency", powerMode == Efficiency, () => Power(Efficiency)), new Opt("Balanced", powerMode == Balanced, () => Power(Balanced)), new Opt("Performance", powerMode == Performance, () => Power(Performance)) });
        }
        if (a != null)
        {
            int mode = S.AsusFanMode;
            Label(adv, "Fan mode", Top());
            Choices(adv, "Fan mode", new[] { new Opt("Silent", mode == AsusAcpi.ModeSilent, () => FanMode(AsusAcpi.ModeSilent)), new Opt("Balanced", mode == AsusAcpi.ModeBalanced, () => FanMode(AsusAcpi.ModeBalanced)), new Opt("Turbo", mode == AsusAcpi.ModeTurbo, () => FanMode(AsusAcpi.ModeTurbo)) });
        }
        if (boost != null && !S.CpuBoostOff)
        {
            Label(adv, "CPU boost", Top());
            Choices(adv, "CPU boost", new[] { new Opt("On", boost == true, () => Boost(true), "faster"), new Opt("Off", boost == false, () => Boost(false), "cooler") });
        }
        if (DeviceCaps.Undervolt)
        {
            int kept = CurveTrial.KeptOffset, passed = S.CurveKeptOffset;
            if (kept != 0 || passed < 0)
            {
                int target = kept != 0 ? kept : passed;
                Label(adv, "CPU undervolt", Top());
                Choices(adv, "CPU undervolt", new[] { new Opt("Off", kept == 0, () => Undervolt(0)), new Opt($"On · {target}", kept != 0, () => Undervolt(target)) });
                Hint(adv, kept != 0 ? "On. Goes back to 0 when FusionDeck exits." : $"Offset {passed} passed its check on this PC.");
            }
        }
        var picks = NetworkService.Providers.Where(p => p.Name is "Cloudflare" or "Google" or "Quad9").ToList();
        var dnsChoices = new List<Opt> { new("Automatic", current == null, () => Dns(null)) };
        dnsChoices.AddRange(picks.Select(p => new Opt(p.Name, current == p, () => Dns(p))));
        Label(adv, "DNS (website address lookup)", Top());
        Choices(adv, "DNS", dnsChoices.ToArray());
    }

    static void Label(StackPanel panel, string text, double top = 0)
    {
        var l = new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 6) };
        l.SetResourceReference(TextBlock.ForegroundProperty, "LabelBrush");
        panel.Children.Add(l);
    }

    static void Hint(StackPanel panel, string text, string brush = "SubTextBrush")
    {
        var h = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        h.SetResourceReference(TextBlock.ForegroundProperty, brush);
        panel.Children.Add(h);
    }

    /// <summary>One choice: label, whether it is the current one, what it does, an optional second line and picture.</summary>
    sealed record Opt(string Label, bool On, Action Click, string? Sub = null, string? Picture = null);

    /// <summary>A row of equal-width choices; the current one uses the accent fill with a ✓ and is announced as selected.</summary>
    void Choices(StackPanel panel, string group, Opt[] choices)
    {
        var grid = new UniformGrid { Rows = 1, Margin = new Thickness(0, 0, -6, 0) };
        AutomationProperties.SetName(grid, group);
        foreach (var o in choices)
        {
            var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            if (o.Picture != null)
            {
                var art = ListUi.Glass(o.Picture, 26);
                art.HorizontalAlignment = HorizontalAlignment.Center; art.Margin = new Thickness(0, 0, 0, 4);
                content.Children.Add(art);
            }
            content.Children.Add(new TextBlock { Text = (o.On ? "✓ " : "") + o.Label, FontSize = 13, FontWeight = o.On ? FontWeights.Bold : FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
            if (o.Sub != null)
                content.Children.Add(new TextBlock { Text = o.Sub, FontSize = 11.5, Opacity = 0.8, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
            var b = new Button { Content = content, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(6, 8, 6, 8), MinHeight = 38, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Tag = group + "|" + o.Label };
            if (o.On) b.SetResourceReference(StyleProperty, "Primary");
            else { b.SetResourceReference(BackgroundProperty, "InputBrush"); b.SetResourceReference(BorderBrushProperty, "BorderBrush"); }
            AutomationProperties.SetName(b, $"{group}: {o.Label}" + (o.Sub != null ? $" ({o.Sub})" : ""));
            AutomationProperties.SetItemStatus(b, o.On ? "Selected" : "");
            var click = o.Click;
            b.Click += (_, _) => { focusTag = (string)b.Tag; click(); };
            grid.Children.Add(b);
        }
        panel.Children.Add(grid);
    }

    void Action(StackPanel panel, string label, string hint, Action click)
    {
        var b = new Button { Content = label, Padding = new Thickness(10, 9, 10, 9), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0), Tag = "action|" + label };
        b.SetResourceReference(StyleProperty, "Primary");
        b.Click += (_, _) => { focusTag = (string)b.Tag; click(); };
        panel.Children.Add(b);
        Hint(panel, hint);
    }

    void RestoreFocus()
    {
        if (focusOpen && openPanel != null)
        {
            focusOpen = false; focusTag = null;
            var panel = openPanel;
            Dispatcher.BeginInvoke(() =>
            {
                var buttons = Find<Button>(panel).Where(b => b.Tag is string t && !t.StartsWith("close|")).ToList();
                (buttons.FirstOrDefault(b => AutomationProperties.GetItemStatus(b) == "Selected") ?? buttons.FirstOrDefault())?.Focus();
            }, DispatcherPriority.Loaded);
            return;
        }
        focusOpen = false;
        if (focusTag == null) return;
        string group = focusTag.Split('|')[0];
        string tag = focusTag;
        Dispatcher.BeginInvoke(() =>
        {
            var all = Find<Button>(rows).ToList();
            (all.FirstOrDefault(b => b.Tag as string == tag) ?? all.FirstOrDefault(b => b.Tag is string t && t.StartsWith(group + "|")))?.Focus();
        }, DispatcherPriority.Loaded);
    }

    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T t) yield return t;
            foreach (var x in Find<T>(child)) yield return x;
        }
    }

    void OpenTool(string? tag)
    {
        if (Application.Current is not App app) return;
        app.ShowMainWindow(force: true);
        var main = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
        // navigate after the main window has finished loading, otherwise its own start page wins
        if (tag != null && main != null)
            main.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { try { main.Navigate(tag); } catch { } });
        Close();
    }

    void OpenAllTools()
    {
        if (Application.Current is not App app) return;
        app.ShowMainWindow(force: true);
        var main = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
        if (main != null)
            main.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { try { main.FocusSearch(); } catch { } });
        Close();
    }

    bool Ask(string text) => SkinDialog.Show(this, text, "FusionDeck", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    void Say(string text) { status.Text = text; Build(); }

    // ---------- Mode ----------

    string? CurrentMode(AsusAcpi? a)
    {
        int fan = S.AsusFanMode;
        bool asus = a != null;
        if (powerMode == Efficiency && (!asus || fan == AsusAcpi.ModeSilent)) return "Quiet";
        if (powerMode == Balanced && (!asus || fan == AsusAcpi.ModeBalanced)) return "Balanced";
        if (powerMode == Performance && (!asus || fan == AsusAcpi.ModeTurbo)) return "Max";
        return null;
    }

    void SetMode(string which)
    {
        var a = AsusAcpi.Instance;
        string power = which switch { "Quiet" => Efficiency, "Max" => Performance, _ => Balanced };
        int fan = which switch { "Quiet" => AsusAcpi.ModeSilent, "Max" => AsusAcpi.ModeTurbo, _ => AsusAcpi.ModeBalanced };
        string name = which == "Max" ? "Max performance" : which;
        if (a != null && fan == AsusAcpi.ModeTurbo && !AsusControl.OnCharger) { Say("Max performance needs the charger (the laptop only allows Turbo fans when plugged in)."); return; }
        string what = a != null ? $"Windows power mode → {(which == "Quiet" ? "Efficiency" : which == "Max" ? "Performance" : "Balanced")}\nFans → {AsusAcpi.ModeName(fan)}" : $"Windows power mode → {(which == "Quiet" ? "Efficiency" : which == "Max" ? "Performance" : "Balanced")}";
        if (!Ask($"Switch to {name}?\n\n{what}")) return;
        var (ok, msg) = PerformanceService.SetPowerMode(power);
        powerMode = PerformanceService.GetPowerMode();
        bool fanOk = true;
        if (a != null)
        {
            fanOk = a.SetMode(fan);
            if (fanOk) { S.AsusFanMode = fan; S.Save(); try { FanSettings.ApplyAsus(a); } catch { } }
        }
        ActivityLog.Add("Mode", $"{name} (simple panel){(ok && fanOk ? "" : " – partly applied")}");
        Say(ok && fanOk ? $"{name} on." : !ok ? msg : "Windows power mode changed, but the laptop didn't accept the fan mode.");
    }

    // ---------- actions ----------

    void FanMode(int mode)
    {
        if (AsusAcpi.Instance is not { } a || S.AsusFanMode == mode) return;
        if (mode == AsusAcpi.ModeTurbo && !AsusControl.OnCharger) { Say("Turbo needs the charger."); return; }
        if (!Ask($"Set the fans to {AsusAcpi.ModeName(mode)}?")) return;
        if (!a.SetMode(mode)) { Say("The laptop didn't accept the fan mode."); return; }
        S.AsusFanMode = mode; S.Save();
        try { FanSettings.ApplyAsus(a); } catch { }
        ActivityLog.Add("Fans", $"Fan mode {AsusAcpi.ModeName(mode)} (simple panel)");
        Say($"Fans: {AsusAcpi.ModeName(mode)}.");
    }

    async void Boost(bool on)
    {
        if (boost == on) return;
        if (on && CurveTrial.KeptOffset != 0 && S.CurveTestBoost == 0)
        {
            Say("Turn the CPU undervolt off first: it was tested with boost off, so it isn't proven safe at boost speeds.");
            return;
        }
        if (!Ask(on ? "Turn CPU boost on for plugged-in use? Full speed, warmer." : "Turn CPU boost off for plugged-in use? The CPU stays at base speed: cooler and quieter, slower in games and heavy work.")) return;
        var now = await CpuLimits.ReadAsync("PERFBOOSTMODE");
        bool ok = now is { } v && await CpuLimits.WriteAsync("PERFBOOSTMODE", on ? 2 : 0, v.dc);
        if (ok) await CpuLimits.ActivateAsync();
        ActivityLog.Add("CPU boost", ok ? $"Boost {(on ? "on" : "off")} for plugged-in use (simple panel)" : "Couldn't change boost");
        boost = await ReadBoost();
        Say(ok ? $"CPU boost {(on ? "on" : "off")}." : "Windows didn't accept the change.");
    }

    async void Undervolt(int offset)
    {
        int kept = CurveTrial.KeptOffset;
        if (offset == kept) return;
        if (offset == 0)
        {
            if (!Ask("Turn the undervolt off? The CPU goes back to stock (0) right away.")) return;
            try { await Task.Run(() => CurveTrial.RevertKept()); Say("Undervolt off."); }
            catch (Exception ex) { Say("Couldn't confirm: " + ex.Message + " Restart Windows to be sure."); }
            return;
        }
        if (S.CurveKeptOffset != offset)
        {   // never skip the safety check: it lives in the full app
            Say($"Offset {offset} hasn't passed its check on this PC yet. Use the full app › CPU undervolt.");
            return;
        }
        if (await CurveTrial.BoostChangedSinceTest() is string changed) { Say("Not applied. " + changed); return; }
        if (!Ask($"Apply undervolt {offset}? It passed its check on this PC before, so no new test is needed. It stays on while FusionDeck runs and goes back to 0 when you exit. Save your work first.")) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            if (!CurveTrial.Ready) { status.Text = "Preparing…"; await CurveTrial.Prepare(cts.Token); }
            await Task.Run(() => CurveTrial.ApplyKept(offset));
            ActivityLog.Add("CPU offset", $"Offset {offset} applied (simple panel, checked before).");
            Say($"Undervolt on at {offset}.");
        }
        catch (Exception ex) { Say("Not applied: " + ex.Message); }
    }

    void Guard(bool on)
    {
        if (S.ThermalGuardEnabled == on) return;
        if (!Ask(on ? $"Turn the temperature limit on? The CPU is slowed down when it reaches {S.ThermalThreshold} °C." :
                      "Turn the temperature limit off? Only the CPU's own limit (about 95 °C) will apply. Keeping it on is recommended.")) return;
        S.ThermalGuardEnabled = on; S.Save();
        ActivityLog.Add("Temperature guard", on ? $"On at {S.ThermalThreshold} °C (simple panel)" : "Off (simple panel)");
        Say(on ? $"Temperature limit on at {S.ThermalThreshold} °C." : "Temperature limit off.");
    }

    bool savingThreshold, closed;
    void SaveThreshold(int value)
    {
        if (savingThreshold || S.ThermalThreshold == value) return;
        savingThreshold = true;
        try
        {
            if (!Ask($"Change the temperature limit to {value} °C?")) { Build(); return; }
            S.ThermalThreshold = value; S.Save();
            Say($"Temperature limit: {value} °C.");
        }
        finally { savingThreshold = false; }
    }

    async void Charge(int pct)
    {
        int? lim = S.BatteryChargeLimit is >= 40 and <= 100 ? S.BatteryChargeLimit : null;   // unknown when FusionDeck didn't set it
        if (lim == pct) return;
        if (!Ask(pct >= 100 ? "Let the battery charge to 100 %?" : $"Stop charging at {pct} %?")) return;
        var (ok, msg) = await Task.Run(() => BatteryLimit.Set(pct));
        if (ok) { S.BatteryChargeLimit = pct >= 100 ? 0 : pct; S.Save(); ActivityLog.Add("Battery", $"Charge limit set to {pct}% (simple panel)"); }
        Say(ok ? (pct >= 100 ? "Charges to 100 %." : $"Charging stops at {pct} %.") : msg);
    }

    void Refresh(int hz)
    {
        int now = 0; try { now = DisplayRate.Current(); } catch { }
        if (now == hz) return;
        if (!Ask($"Change the screen to {hz} Hz? The screen may flicker for a moment.")) return;
        bool ok = false; try { ok = DisplayRate.Set(hz); } catch { }
        if (ok) ActivityLog.Add("Display", $"Refresh rate {hz} Hz (simple panel)");
        Say(ok ? $"Screen at {hz} Hz." : "The screen didn't accept that rate.");
    }

    void Power(string name)
    {
        if (powerMode == name) return;
        if (!Ask($"Set the Windows power mode to {(name == Efficiency ? "Efficiency" : name == Performance ? "Performance" : "Balanced")}?")) return;
        var (_, msg) = PerformanceService.SetPowerMode(name);
        powerMode = PerformanceService.GetPowerMode();
        Say(msg);
    }

    async void Dns(DnsProvider? p)
    {
        if (!Ask(p == null ? "Set DNS back to automatic (from your router)?" : $"Use {p.Name} DNS ({p.Primary}) on your active network adapters?")) return;
        status.Text = "Changing DNS…";
        try { if (p == null) await NetworkService.ResetDnsToAutomaticAsync(); else await NetworkService.SetDnsAsync(p); Say(p == null ? "DNS is automatic." : $"DNS: {p.Name}."); }
        catch (Exception ex) { Say("DNS not changed: " + ex.Message); }
    }

    async void FixInternet()
    {
        if (fixing) return;
        if (!Ask("Fix the internet connection?\n\n• Clears the website address (DNS) cache\n• Asks the router for a new address – the connection drops for a few seconds")) return;
        fixing = true; Say("Fixing the connection…");
        try { await NetworkService.FlushDnsAsync(); await NetworkService.RenewIpAsync(); ActivityLog.Add("Network", "Quick fix: DNS cache cleared, address renewed (simple panel)"); fixing = false; Say("Done. If pages still don't load, open the full app › Network › Quick fixes."); }
        catch (Exception ex) { fixing = false; Say("Couldn't finish: " + ex.Message); }
    }

    async void Clean()
    {
        if (cleaning) return;
        cleaning = true; Say("Looking for junk files…");
        try
        {
            var cats = await Task.Run(() =>
            {
                var list = JunkCleaner.BuildCategories().Where(c => c.IsSelected && !c.IsRecycleBin && JunkCleaner.RunningBlockers(c).Count == 0).ToList();
                foreach (var c in list) JunkCleaner.Scan(c, true); // with a file list: only these files can be deleted
                return list.Where(c => c.SizeBytes > 0).ToList();
            });
            long total = cats.Sum(c => c.SizeBytes);
            if (total == 0) { cleaning = false; Say("Nothing to clean."); return; }
            if (!Ask($"Delete {PCOptimizer.Helpers.Format.Bytes(total)} of junk files?\n\n" + string.Join("\n", cats.Select(c => $"• {c.Name} – {PCOptimizer.Helpers.Format.Bytes(c.SizeBytes)}")) +
                     "\n\nFiles in use are skipped. The Recycle Bin is not touched.")) { cleaning = false; Say("Nothing deleted."); return; }
            status.Text = "Cleaning…";
            // exactly the files counted above; files that appeared after the question are left alone
            var plan = cats.Select(c => (c, only: (IReadOnlyList<ScanEntry>)(c.Preview ?? new()).ToList())).ToList();
            var results = await Task.Run(() => plan.Select(x => JunkCleaner.Clean(x.c, x.only)).ToList());
            long freed = results.Sum(r => r.BytesFreed);
            ActivityLog.Add("Cleaner", $"Simple panel: freed {PCOptimizer.Helpers.Format.Bytes(freed)}");
            cleaning = false; lastClean = $"Freed {PCOptimizer.Helpers.Format.Bytes(freed)}"; Say($"Freed {PCOptimizer.Helpers.Format.Bytes(freed)}." + (results.Sum(r => r.FilesSkipped) is int sk && sk > 0 ? $" {sk} file(s) were in use and kept." : ""));
        }
        catch (Exception ex) { cleaning = false; Say("Cleaning stopped: " + ex.Message); }
    }

    void Keyboard(int level)
    {
        if (AsusControl.KeyboardLevelRead == level) return;
        if (!Ask($"Set the keyboard light to level {level}?")) { Build(); return; }
        try { AsusControl.SetKeyboard(level); Say("Keyboard light changed."); } catch (Exception ex) { Say(ex.Message); }
    }
}
