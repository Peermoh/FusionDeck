using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class PerformanceView : UserControl
{
    public PerformanceView()
    {
        InitializeComponent();
        FpsGlass.Source = Helpers.ListUi.Glass("game", 30).Source;
        PlanGlass.Source = Helpers.ListUi.Glass("bolt", 30).Source;
        RestoreGlass.Source = Helpers.ListUi.Glass("shield", 30).Source;
        MemGlass.Source = Helpers.ListUi.Glass("chip", 30).Source;
        // re-read each time the page is shown: the fan mode may have changed on Fans & Thermals
        IsVisibleChanged += async (_, e) =>
        {
            if (!(bool)e.NewValue) { StopFps(); return; } // the counter only runs while this page is open (the gadget has its own)
            await LoadAll();
        };
    }

    private void PageWheel(object sender,System.Windows.Input.MouseWheelEventArgs e)
    {
        if (e.Handled || System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None) return;
        // Let lists scroll normally until they reach their boundary.
        var node=e.OriginalSource as DependencyObject;
        while(node is System.Windows.Media.Visual && node!=PageScroll)
        {
            if(node is ScrollViewer inner && (e.Delta>0 ? inner.VerticalOffset>0 : inner.VerticalOffset<inner.ScrollableHeight)) return;
            node=System.Windows.Media.VisualTreeHelper.GetParent(node);
        }
        if (sender == Procs && e.OriginalSource == Procs) return;
        var lines=SystemParameters.WheelScrollLines;
        double step=lines<0 ? PageScroll.ViewportHeight : 16*Math.Max(0,lines);
        PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset-step*e.Delta/120.0);
        e.Handled=true;
    }

    // ---------- game FPS ----------

    private bool _fpsOn;

    private void Fps_Click(object s, RoutedEventArgs e)
    {
        if (_fpsOn) { StopFps(); return; }
        _fpsOn = true;
        FpsMonitor.Updated += OnFps;
        FpsMonitor.Acquire();
        FpsBtn.Content = "Stop FPS counter";
        FpsGame.Text = FpsMonitor.Problem ?? "Waiting for a game… (start or switch to a game; this page keeps counting in the background)";
    }

    private void StopFps()
    {
        if (!_fpsOn) return;
        _fpsOn = false;
        FpsMonitor.Updated -= OnFps;
        FpsMonitor.Release();
        FpsBtn.Content = "Start FPS counter";
        FpsGame.Text = "";
        FpsNow.Text = FpsMs.Text = FpsLow.Text = FpsAvg.Text = FpsMinMax.Text = FpsGpu.Text = FpsCpuT.Text = "–";
    }

    private void FpsReset_Click(object s, RoutedEventArgs e) => FpsMonitor.ResetStats();

    private void OnFps(FpsSample? f) => Dispatcher.BeginInvoke(() =>
    {
        if (!_fpsOn) return;
        if (f == null)
        {
            FpsGame.Text = FpsMonitor.Problem ?? "No game or 3D program is drawing right now.";
            FpsNow.Text = FpsMs.Text = FpsLow.Text = FpsGpu.Text = FpsCpuT.Text = "–";
            return;
        }
        FpsGame.Text = $"{f.Game}  ·  {f.Api}";
        FpsNow.Text = $"{f.Fps:0}";
        FpsNow.Foreground = (System.Windows.Media.Brush)FindResource(f.Fps < 30 ? "BadBrush" : f.Fps < 50 ? "WarnBrush" : "GoodBrush");
        FpsMs.Text = f.FrameMs > 0 ? $"{f.FrameMs:0.0} ms" : "–";
        FpsLow.Text = f.Low1 > 0 ? $"{f.Low1:0}" : "…";
        FpsAvg.Text = $"{f.Avg:0}";
        FpsMinMax.Text = $"{f.Min:0} / {f.Max:0}";
        // GPU near 100% = the graphics card limits FPS; low GPU with low FPS = the CPU (or a frame cap) limits it
        FpsGpu.Text = f.GpuPct is { } g ? $"{g:0}%" : "–";
        FpsCpuT.Text = f.CpuTemp is { } t ? $"{t:0} °C" : "–";
        FpsCpuT.Foreground = (System.Windows.Media.Brush)FindResource(f.CpuTemp > 90 ? "BadBrush" : f.CpuTemp > 80 ? "WarnBrush" : "TextBrush");
        FpsGame.Text = $"{f.Game}  ·  {f.Api}" + (f.GpuPct is { } gp && f.Fps > 0
            ? gp >= 90 ? "  ·  limited by the graphics card" : gp < 60 ? "  ·  limited by the CPU or a frame cap / V-Sync" : ""
            : "");
    });

    private async Task LoadAll()
    {
        await LoadPlans();
        LoadPowerMode();
        await LoadPoints();
        LoadProcs();
        StartProcTimer();
    }

    // ---------- power plans ----------

    private int request;
    internal async Task LoadPlans(){
        int ticket=++request;
        var list=await PerformanceService.GetPowerPlansAsync();
        if(ticket!=request)return;
        Plans.ItemsSource=list;
        var active=list.FirstOrDefault(p=>p.IsActive);
        Plans.SelectedItem=active;
        if(active!=null)Plans.ScrollIntoView(active);
        CurrentPlan.Text=active==null?"Active plan unavailable. Refresh to retry.":active.Name;
        ShowActivePlan(active!=null);
    }
    /// <summary>The active plan as a green "✓ Active" card; amber when Windows did not say which plan is on.</summary>
    void ShowActivePlan(bool ok){
        var tone=ok?Helpers.ListUi.Tone.Good:Helpers.ListUi.Tone.Warn;
        var c=Controls.RowParts.ToneColor(tone);
        ActivePlanCard.Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x1C,c.R,c.G,c.B));
        ActivePlanCard.BorderBrush=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x55,c.R,c.G,c.B));
        var tile=Controls.RowParts.GlyphTile(ok?"\uE73E":"\uE7BA",tone,38);
        ActivePlanTile.Background=tile.Background;ActivePlanTile.BorderBrush=tile.BorderBrush;ActivePlanTile.BorderThickness=tile.BorderThickness;
        var glyph=(TextBlock)tile.Child;tile.Child=null;ActivePlanTile.Child=glyph;
        ActivePlanLabel.Text=ok?"ACTIVE PLAN  ·  ✓ ON NOW":"ACTIVE PLAN";
        ActivePlanLabel.Foreground=new System.Windows.Media.SolidColorBrush(c);
    }
    async void RefreshPlan(object sender,RoutedEventArgs e){await LoadPlans();LoadPowerMode();}

    private void LoadPowerMode()
    {
        var mode = PerformanceService.GetPowerMode();
        PowerModeButtons.IsEnabled = mode != null;
        PowerModeText.Text = mode == null
            ? "Power modes aren't supported on this Windows version."
            : $"Current: {mode}.";
        // Show which mode is on, like a tab: the current one is highlighted.
        foreach (var b in PowerModeButtons.Children.OfType<Button>())
        {
            bool on = mode != null && string.Equals(b.Tag as string, mode, StringComparison.OrdinalIgnoreCase);
            if (on) b.SetResourceReference(StyleProperty, "Primary"); else b.ClearValue(StyleProperty);
            b.Content = (on ? "✓ " : "") + (string)b.Tag;
        }
    }

    bool PlanConsent(string message)=>SkinDialog.Show(Window.GetWindow(this),message,"Power plans",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    void Preset(object sender,RoutedEventArgs e){
        bool game=((Button)sender).Tag==null;
        PlanLabel.Text=game?"Gaming":"Custom";MinAc.Text=game?"20":"5";MaxAc.Text="100";MaxDc.Text="85";
        DisplayDelay.Text=game?"30":"10";SleepDelay.Text=game?"60":"30";
    }
    async void BuildPlan(object sender,RoutedEventArgs e){
        CreatePlanButton.IsEnabled=false;
        try{
            var label=PlanLabel.Text.Trim();
            int Read(TextBox t)=>int.TryParse(t.Text,out int n)?n:throw new ArgumentException("Enter whole numbers for all limits.");
            int min=Read(MinAc),max=Read(MaxAc),battery=Read(MaxDc),screen=Read(DisplayDelay),sleep=Read(SleepDelay);
            PerformanceService.PlanSteps(Guid.Empty,Guid.Empty,label,min,max,battery,screen,sleep);
            if(!PlanConsent($"Create {label} from Balanced? CPU on AC {min}–{max}%, battery 1–{battery}%. AC display off after {screen} minutes and sleep after {sleep}. This leaves the current plan active and removes an incomplete copy if setup fails."))return;
            UnlockReport.Text=await PerformanceService.CreatePlan(label,min,max,battery,screen,sleep);
            await LoadPlans();
        }catch(Exception ex){UnlockReport.Text=ex.Message;}
        finally{CreatePlanButton.IsEnabled=true;UnlockReport.Visibility=Visibility.Visible;}
    }
    private async void Activate_Click(object sender, RoutedEventArgs e)
    {
        if (Plans.SelectedItem is not PowerPlan plan) { Status.Text = "Select a power plan first."; return; }
        if(!PlanConsent($"Activate {plan.Name}?"))return;
        bool ok = await PerformanceService.SetActiveAsync(plan);
        Status.Text = ok ? $"Power plan set to {plan.Name}." : "Could not change the power plan – see Activity Log for Windows' message.";
        await LoadPlans();
        LoadPowerMode();
    }

    private async void Unlock_Click(object sender, RoutedEventArgs e)
    {
        if(!PlanConsent("Add high and ultimate performance plans where supported? This may add a high performance copy of Balanced."))return;
        UnlockBtn.IsEnabled = false;
        Status.Text = "Asking Windows for High / Ultimate Performance…";
        var (added, report) = await PerformanceService.UnlockHighPerformancePlansAsync();
        await LoadPlans();
        UnlockReport.Text = report;
        UnlockReport.Visibility = Visibility.Visible;
        Status.Text = added ? "New plan added – select it and press Activate." : "No new plan was added – see the details under the buttons.";
        UnlockBtn.IsEnabled = true;
    }

    private void PlanHelp_Click(object sender, RoutedEventArgs e)
    {
        bool ms = PerformanceService.IsModernStandby();
        SkinDialog.Show(Window.GetWindow(this),
            "POWER PLANS\n\n" +
            "•  Balanced (Windows default): the CPU speeds up only when there's work, then slows down to save power and heat. Best for everyday use.\n\n" +
            "•  High Performance: keeps the CPU at high speed all the time.\n\n" +
            "•  Ultimate Performance: like High Performance, and also turns off the tiny power-saving pauses inside the CPU and devices. Meant for workstations.\n\n" +
            "What you get: apps can feel slightly snappier and frame rates a little steadier – usually a small difference (a few %).\n" +
            "What it costs: the laptop runs warmer, fans spin more and louder, and battery life drops a lot. Use it plugged in, for gaming or heavy work, then switch back to Balanced.\n\n" +
            "\"Unlock High / Ultimate plans\" only ADDS these plans to the list (Windows hides them on many laptops). It doesn't switch to them – select one and press Activate. " +
            "If Windows refuses, FusionDeck creates \"High performance (FusionDeck)\" instead: Balanced with the CPU at full speed when plugged in (battery settings unchanged). " +
            "\"Remove FusionDeck plan\" or Reset to defaults takes it away again.\n\n" +
            (ms
                ? "ON THIS LAPTOP: it uses Modern Standby, where Windows mostly uses Balanced. The bigger, safer gain is Windows power mode \"Best performance\" (below) together with the Turbo fan mode – no extra plan needed."
                : "TIP: Windows power mode \"Best performance\" (below) together with a performance fan mode gives most of the gain without a separate plan."),
            "What do the power plans do?", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void RemovePlan_Click(object sender, RoutedEventArgs e)
    {
        var plan = Plans.SelectedItem as PowerPlan;
        if (plan == null) { Status.Text = "There is no FusionDeck plan to remove."; return; }
        if(!PerformanceService.Owned(plan) && plan.Name!=PerformanceService.OurPlanName){Status.Text="Select a FusionDeck plan first.";return;}
        if(!PlanConsent($"Delete the selected plan {plan.Name}?"))return;
        var (_, msg) = await PerformanceService.RemoveOurPlanAsync(plan);
        Status.Text = msg;
        await LoadPlans();
    }

    private void PowerMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string name }) return;
        if(SkinDialog.Show(Window.GetWindow(this),$"Change Windows power mode to {name}?","Power mode",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        var (_, msg) = PerformanceService.SetPowerMode(name);
        Status.Text = msg;
        LoadPowerMode();
    }

    // ---------- restore ----------

    private async Task LoadPoints()
    {
        try
        {
            var list = await Task.Run(PerformanceService.GetRestorePoints);
            Points.ItemsSource = list.OrderByDescending(p => p.Created).ToList();
            var newest = list.Count == 0 ? (DateTime?)null : list.Max(p => p.Created);
            int days = newest is { } n ? (int)Math.Max(0, (DateTime.Now - n).TotalDays) : 0;
            string age = days == 0 ? "today" : days == 1 ? "yesterday" : $"{days} days ago";
            if (newest == null)
                PointsBannerShow(Helpers.ListUi.Tone.Warn, "\uE7BA", "No restore point yet – create one before making bigger changes. If \"Create\" fails, System Protection may be off for drive C: (Windows' System Restore window can turn it on).");
            else if (days > 30)
                PointsBannerShow(Helpers.ListUi.Tone.Warn, "\uE7BA", $"The newest restore point is {days} days old ({newest:d MMM yyyy}). Worth creating a fresh one. {list.Count} point(s) in total.");
            else
                PointsBannerShow(Helpers.ListUi.Tone.Good, "\uE73E", $"Newest restore point: {newest:d MMM yyyy, HH:mm} ({age}). {list.Count} point(s); Windows deletes old ones automatically when their space fills up.");
        }
        catch (Exception ex)
        {
            Points.ItemsSource = null;
            PointsBannerShow(Helpers.ListUi.Tone.Bad, "\uE783", "Couldn't read restore points: " + ex.Message);
        }
    }

    void PointsBannerShow(Helpers.ListUi.Tone tone, string glyph, string text)
    {
        var c = Controls.RowParts.ToneColor(tone);
        PointsBanner.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x1C, c.R, c.G, c.B));
        PointsBanner.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x50, c.R, c.G, c.B));
        PointsInfo.Inlines.Clear();
        var g = new System.Windows.Documents.Run(glyph + "  ") { Foreground = new System.Windows.Media.SolidColorBrush(c) };
        g.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "IconFont");
        PointsInfo.Inlines.Add(g);
        PointsInfo.Inlines.Add(new System.Windows.Documents.Run(text));
        PointsInfo.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        RestoreBtn.IsEnabled = false;
        Status.Text = "Creating restore point… this can take a minute.";
        var (ok, msg) = await PerformanceService.CreateRestorePointAsync();
        Status.Text = ok ? "Restore point created." : $"Restore point failed: {msg}";
        RestoreBtn.IsEnabled = true;
        await LoadPoints();
    }

    private async void RestoreTo_Click(object sender, RoutedEventArgs e)
    {
        if (Points.SelectedItem is not RestorePoint p) { Status.Text = "Select a restore point in the list first."; return; }
        if (SkinDialog.Show(
                $"Roll Windows back to:\n\n   {p.Description}\n   {p.Created:f}  ({p.Type})\n\n" +
                "• The PC will RESTART about 15 seconds after you press Yes. Save and close your work first.\n" +
                "• Apps and drivers installed after that date are removed; settings go back to that date.\n" +
                "• Your personal files (documents, photos, downloads) are NOT changed.\n" +
                "• You can undo it afterwards from Windows' System Restore.\n\nRestore and restart now?",
                "Restore to this point", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Status.Text = "Starting System Restore…";
        var (ok, msg) = await PerformanceService.RestoreToAsync(p);
        Status.Text = msg;
        if (!ok && SkinDialog.Show($"{msg}\n\nOpen Windows' own System Restore instead?", "System Restore",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            PerformanceService.OpenWindowsSystemRestore();
    }

    private void OpenRstrui_Click(object sender, RoutedEventArgs e) => PerformanceService.OpenWindowsSystemRestore();
    private async void RefreshPoints_Click(object sender, RoutedEventArgs e) => await LoadPoints();

    // ---------- processes ----------

    /// <summary>One row of "Top memory users". Only the plain text properties are exported; pictures and bars are not.</summary>
    public sealed record MemRow
    {
        public string Name { get; init; } = "";
        public string Memory { get; init; } = "";
        public string Status { get; init; } = "";
        public int Pid { get; init; }
        public string Path { get; init; } = "";
        public string About { get; init; } = "";
        // object-typed so the exporter leaves them out (they repeat the columns above)
        public object Detail { get; init; } = "";
        public object Tip { get; init; } = "";
        public object Letter { get; init; } = "";
        public System.Windows.Media.ImageSource? Icon { get; init; }
        public System.Windows.Media.Brush? LetterBrush { get; init; }
        public System.Windows.Media.Brush? BarBrush { get; init; }
        public GridLength BarFill { get; init; }
        public GridLength BarRest { get; init; }
        internal ProcessRow Row { get; init; } = new(0, "", 0);
    }

    private readonly System.Collections.ObjectModel.ObservableCollection<MemRow> _procs = new();
    private System.Windows.Threading.DispatcherTimer? _procTimer;
    private bool _procBusy;
    private bool _sortByName, _sortDescending = true;
    private List<ProcessRow> _lastProcs = new();
    private (ulong total, ulong available, uint load) _lastMem;
    private readonly SystemMonitor _memMonitor = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Windows.Media.ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, System.Windows.Media.Brush> _letters = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The program's own icon, read once per file (worker thread) and kept; null when there is no readable file.</summary>
    private static System.Windows.Media.ImageSource? IconOf(string path) => _icons.GetOrAdd(path, p =>
    {
        try
        {
            if (!System.IO.Path.IsPathFullyQualified(p) || !System.IO.File.Exists(p)) return null;
            using var ico = System.Drawing.Icon.ExtractAssociatedIcon(p);
            if (ico == null) return null;
            var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(32, 32));
            src.Freeze();
            return src;
        }
        catch { return null; }
    });

    private static System.Windows.Media.Brush LetterBrushOf(string name)
    {
        if (_letters.TryGetValue(name, out var b)) return b;
        int h = 0; foreach (var ch in name) h = h * 31 + ch;
        string[] names = ["gauge", "fan", "rocket", "shield", "game", "wifi", "chart", "battery", "bulb", "monitor"];
        var (c1, c2) = Helpers.GlassArt.ColorsOf(names[Math.Abs(h % names.Length)]);
        b = new System.Windows.Media.LinearGradientBrush(c1, c2, 45); b.Freeze();
        return _letters[name] = b;
    }

    private static string ShortPath(string path)
    {
        if (!System.IO.Path.IsPathFullyQualified(path) || path.Length <= 48) return path;
        var parts = path.Split('\\');
        return parts.Length <= 3 ? path : parts[0] + "\\…\\" + parts[^2] + "\\" + parts[^1];
    }

    /// <summary>Builds the visible rows from the last reading, in the chosen order.</summary>
    private List<MemRow> BuildRows()
    {
        long top = Math.Max(1, _lastProcs.Count == 0 ? 1 : _lastProcs.Max(r => r.WorkingSet));
        var accent = (System.Windows.Media.Brush)FindResource("AccentLightBrush");
        var warn = (System.Windows.Media.Brush)FindResource("WarnBrush");
        var bad = (System.Windows.Media.Brush)FindResource("BadBrush");
        const long Gb = 1L << 30;
        IEnumerable<ProcessRow> ordered = _sortByName
            ? (_sortDescending ? _lastProcs.OrderByDescending(r => r.Name, StringComparer.OrdinalIgnoreCase) : _lastProcs.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
            : (_sortDescending ? _lastProcs.OrderByDescending(r => r.WorkingSet) : _lastProcs.OrderBy(r => r.WorkingSet));
        return ordered.Select(r =>
        {
            double f = Math.Clamp((double)r.WorkingSet / top, 0.02, 1);
            return new MemRow
            {
                Name = r.Name, Memory = r.MemoryText, Pid = r.Pid, Path = r.Path, About = r.About,
                Status = r.WorkingSet >= 2 * Gb ? "Over 2 GB – worth a look" : r.WorkingSet >= Gb ? "Heavy · over 1 GB" : "",
                Detail = $"PID {r.Pid}  ·  {ShortPath(r.Path)}", Tip = r.Tip,
                Letter = string.IsNullOrWhiteSpace(r.Name) ? "?" : r.Name.Trim()[0].ToString().ToUpperInvariant(),
                Icon = _icons.TryGetValue(r.Path, out var ic) ? ic : null, LetterBrush = LetterBrushOf(r.Name),
                BarBrush = r.WorkingSet >= 2 * Gb ? bad : r.WorkingSet >= Gb ? warn : accent,
                BarFill = new GridLength(f, GridUnitType.Star), BarRest = new GridLength(1 - f + 0.0001, GridUnitType.Star),
                Row = r,
            };
        }).ToList();
    }

    private void ShowRows()
    {
        if (Procs.ItemsSource != _procs) Procs.ItemsSource = _procs;
        int? keep = (Procs.SelectedItem as MemRow)?.Pid;
        var fresh = BuildRows();
        for (int i = 0; i < fresh.Count; i++)
        {
            if (i < _procs.Count) { if (_procs[i] != fresh[i]) _procs[i] = fresh[i]; }
            else _procs.Add(fresh[i]);
        }
        while (_procs.Count > fresh.Count) _procs.RemoveAt(_procs.Count - 1);
        if (keep is { } pid && (Procs.SelectedItem as MemRow)?.Pid != pid)
            Procs.SelectedItem = _procs.FirstOrDefault(r => r.Pid == pid);
        SortName.Content = "APP" + (_sortByName ? (_sortDescending ? " ▼" : " ▲") : "");
        SortMemory.Content = "MEMORY" + (!_sortByName ? (_sortDescending ? " ▼" : " ▲") : "");
        // used / total RAM strip
        var (total, avail, load) = _lastMem;
        if (total > 0)
        {
            ulong used = total - Math.Min(avail, total);
            RamText.Text = $"{Helpers.Format.Bytes((long)used)} of {Helpers.Format.Bytes((long)total)}";
            RamPercent.Text = $"{load} %";
            var tone = load >= 95 ? Helpers.ListUi.Tone.Bad : load >= 85 ? Helpers.ListUi.Tone.Warn : Helpers.ListUi.Tone.Good;
            RamPercent.Foreground = new System.Windows.Media.SolidColorBrush(Controls.RowParts.ToneColor(tone));
            RamBar.Content = Controls.RowParts.Bar(load / 100.0, tone == Helpers.ListUi.Tone.Good ? Helpers.ListUi.Tone.Accent : tone);
            RamStrip.ToolTip = tone == Helpers.ListUi.Tone.Good ? null : "Memory is nearly full – closing a large app frees it.";
        }
        else { RamText.Text = "unavailable"; RamPercent.Text = ""; RamBar.Content = null; }
    }

    /// <summary>Updates the list in place (no flicker, scroll and selection kept), like Task Manager.</summary>
    private async void LoadProcs()
    {
        if (_procBusy) return;
        _procBusy = true;
        try
        {
            var (rows, mem) = await Task.Run(() =>
            {
                var list = PerformanceService.TopProcesses();
                foreach (var r in list) IconOf(r.Path);   // cached after the first read
                return (list, _memMonitor.GetMemory());
            });
            _lastProcs = rows; _lastMem = mem;
            ShowRows();
        }
        catch { }
        finally { _procBusy = false; }
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        bool byName = sender == SortName;
        if (byName == _sortByName) _sortDescending = !_sortDescending;
        else { _sortByName = byName; _sortDescending = !byName; }
        ShowRows();
    }

    private void Procs_SelectionChanged(object sender, SelectionChangedEventArgs e) => EndTaskBtn.IsEnabled = Procs.SelectedItem is MemRow;

    private void StartProcTimer()
    {
        if (_procTimer != null) return;
        _procTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _procTimer.Tick += (_, _) => { if (LiveProcs.IsChecked == true && IsVisible) LoadProcs(); };
        DisplayTimer.Bind(this, _procTimer);
    }
    private void RefreshProcs_Click(object sender, RoutedEventArgs e) => LoadProcs();

    private void ExportProcs_Click(object sender, RoutedEventArgs e) =>
        Helpers.ReportExport.Export(Window.GetWindow(this), "Top memory users", Procs);

    private void EndTask_Click(object sender, RoutedEventArgs e)
    {
        if (Procs.SelectedItem is not MemRow sel) { Status.Text = "Select a process first."; return; }
        var row = sel.Row;
        if (SkinDialog.Show($"End \"{row.Name}\" (PID {row.Pid}, {row.MemoryText})? Unsaved work in it will be lost.", "End task",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var (_, msg) = PerformanceService.EndTask(row);
        Status.Text = msg;
        LoadProcs();
    }
}
