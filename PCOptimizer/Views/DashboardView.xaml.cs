using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class DashboardView : UserControl
{
    private readonly SystemMonitor _monitor = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private List<JunkCategory> _junk = new();
    private bool _switchToHighPerf;
    private long _reportedBytes=-1;
    private int _tick;

    public DashboardView()
    {
        InitializeComponent();
        OsText.Text = SystemMonitor.OsName();
        CpuName.Text = SystemMonitor.CpuName();
        _monitor.GetCpuUsage(); // prime the delta
        DisplayTimer.Bind(this, _timer);
        _timer.Tick += (_, _) => PCOptimizer.Helpers.SafeTick.Run("Dashboard", () => {if(IsVisible&&Window.GetWindow(this)?.WindowState!=WindowState.Minimized)Refresh();});
        ScanOnOpenBox.IsChecked = AppSettings.Current.ScanOnOpen;
        ShowPins();
        FeatureIndex.PinsChanged += ShowPins;
        HeroTop.Color = ThemeService.GetColor("NavSelectedBrush");
        HeroBottom.Color = ThemeService.GetColor("CardBrush");
        SetupCockpit();BuildSurface();
        // tiles wrap to fewer columns on a narrow window instead of squeezing
        SizeChanged += (_, e) => {
            if(!e.WidthChanged)return;
            int columns=e.NewSize.Width<760?2:e.NewSize.Width<1050?3:5;
            if(Tiles.Columns!=columns)Tiles.Columns=columns;
            Actions.Columns=e.NewSize.Width<560?2:e.NewSize.Width<1000?3:6;
            HistoryCards.Columns=e.NewSize.Width<530?1:2;
        };
        Loaded += (_, _) =>
        {
            CpuTrace.Clear(); RamTrace.Clear();
            Refresh(); 
            if (_autoScanned && !_scanning && JunkReport.Current is {} report && (report!=_junk || report.Sum(c=>c.SizeBytes)!=_reportedBytes))
            {
                ReportLine.Text=$"File scan updated  ·  {Format.Bytes(report.Sum(c=>c.SizeBytes))}  ·  Review files";
                FixBtn.IsEnabled=false;
                ReportPane.Visibility=Visibility.Collapsed; ReportButton.IsEnabled=false;
                ScanStatus.Text="Run Smart Scan to update the health score.";
            }
            // once per app start, the first time the dashboard is shown (not when started hidden in the tray)
            if (!_autoScanned)
            {
                _autoScanned = true;
                if (AppSettings.Current.ScanOnOpen) _ = RunScan(auto: true);
                else ReportLine.Text=ScanStatus.Text = "Automatic scan is off. Use Smart Scan to check this PC.";
            }
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    // ---------- Cockpit skin home ----------

    private bool _cockpit;
    private readonly Dictionary<string, TextBlock> _chips = new();

    private void SetupCockpit()
    {
        bool cockpitSkin = SkinService.Current.Name == "Cockpit";
        _cockpit = cockpitSkin || AppSettings.Current.HomeGauges; // the gauges home is on for every skin unless turned off in Settings
        if (!_cockpit) return;
        CockpitPanel.Visibility = Visibility.Visible;
        Hero.Visibility = Tiles.Visibility = Visibility.Collapsed;
        if (cockpitSkin) Header.Visibility = Visibility.Collapsed;
        else CkCpuArc.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "GoodBrush");
        // the Smart Scan buttons and status move under the gauges
        ((Panel)ScanBlock.Parent).Children.Remove(ScanBlock);
        ScanBlock.HorizontalAlignment = HorizontalAlignment.Center;
        foreach (var w in ScanBlock.Children.OfType<FrameworkElement>()) w.HorizontalAlignment = HorizontalAlignment.Center;
        ScanStatus.TextAlignment = TextAlignment.Center;
        ScanStatus.MaxWidth = 620;
        CkScanSlot.Content = ScanBlock;
        ScanBtn.Content = "Smart Scan";

        Chip("ram", "\uE964", "Memory");
        Chip("disk", "\uEDA2", "Drive C");
        if (DeviceInfo.IsAsus) { Chip("gpu", "\uF211", "GPU"); Chip("fans", "\uE9F5", "Fans"); }
        Chip("net", "\uE774", "Down");
        Chip("battery", "\uE83F", "Battery");
        Chip("uptime", "\uE916", "Up");

        if (DeviceInfo.IsAsus && AsusAcpi.Instance != null)
        {
            CkModes.Visibility = Visibility.Visible;
            CkSilent.Tag = AsusAcpi.ModeSilent.ToString(); CkBalanced.Tag = AsusAcpi.ModeBalanced.ToString(); CkTurbo.Tag = AsusAcpi.ModeTurbo.ToString();
            int m = AppSettings.Current.AsusFanMode;
            CkSilent.IsChecked = m == AsusAcpi.ModeSilent; CkBalanced.IsChecked = m == AsusAcpi.ModeBalanced; CkTurbo.IsChecked = m == AsusAcpi.ModeTurbo;
        }
    }

    private readonly Dictionary<string, FrameworkElement> _chipIcons = new();
    private Controls.PacketFlow? _netFlow;

    private void Chip(string key, string glyph, string label)
    {
        var icon = new TextBlock { Text = glyph, FontSize = 15, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentLightBrush");
        var name = new TextBlock { Text = label, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        name.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        var value = new TextBlock { Text = "–", FontWeight = FontWeights.Bold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (key == "fans") { var fi = new Controls.FanIcon(22) { Margin = new Thickness(0, 0, 8, 0) }; row.Children.Add(fi); _chipIcons[key] = fi; }
        else { row.Children.Add(icon); _chipIcons[key] = icon; }
        row.Children.Add(name); row.Children.Add(value);
        if (key == "net") { _netFlow = new Controls.PacketFlow { Margin = new Thickness(10, 0, 0, 0) }; row.Children.Add(_netFlow); }
        var b = new Border { Child = row, Padding = new Thickness(14, 9, 14, 9), Margin = new Thickness(5), BorderThickness = new Thickness(1) };
        b.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        b.SetResourceReference(Border.CornerRadiusProperty, "ButtonRadius");
        CkChips.Children.Add(b);
        _chips[key] = value;
    }

    private void SetChip(string key, string text) { if (_chips.TryGetValue(key, out var t)) t.Text = text; }


    private long _lastRx, _lastTx; private DateTime _lastNet;

    private void RefreshCockpit(double cpu, uint ram, double diskPct)
    {
        CkCpuText.Text = $"{cpu:0}%";
        Helpers.Motion.Gauge(CkCpuArc, cpu);
        SetChip("ram", $"{ram}%");
        SetChip("disk", $"{diskPct:0}%");
        SetChip("uptime", Format.Duration(SystemMonitor.Uptime));
        long rx = 0, tx = 0;
        foreach (var n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up || n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
            try { var st = n.GetIPStatistics(); rx += st.BytesReceived; tx += st.BytesSent; } catch { }
        }
        var now = DateTime.UtcNow;
        if (_lastNet != default)
        {
            double secs = Math.Max(0.1, (now - _lastNet).TotalSeconds);
            double down = Math.Max(0, rx - _lastRx) / secs, up = Math.Max(0, tx - _lastTx) / secs;
            SetChip("net", $"{Format.Bytes((long)down)}/s");
            _netFlow?.SetRate(down + up); // packets move faster when more data flows
        }
        _lastRx = rx; _lastTx = tx; _lastNet = now;

        var ps = System.Windows.Forms.SystemInformation.PowerStatus;
        SetChip("battery", ps.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) ? "none"
            : $"{Math.Round(ps.BatteryLifePercent * 100):0}%" + (ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online ? " ⚡" : ""));
    }

    private async Task RefreshCockpitSlow(double? temp)
    {
        CkTempText.Text = temp is { } c ? $"{c:0}°" : "n/a";
        Helpers.Motion.Gauge(CkTempArc, temp ?? 0); // 0–100 °C
        CkTempArc.Stroke = (Brush)FindResource(temp > 85 ? "BadBrush" : "AccentBrush");
        if (!_chips.ContainsKey("gpu")) return;
        var (gpu, f1, f2) = await Task.Run(() =>
        {
            var a = AsusAcpi.Instance;
            return a == null ? ((int?)null, (int?)null, (int?)null) : (a.GpuTempC(), a.FanRpm(AsusAcpi.CpuFan), a.FanRpm(AsusAcpi.GpuFan));
        });
        SetChip("gpu", gpu is { } g ? $"{g}°" : "asleep");
        SetChip("fans", $"{f1?.ToString() ?? "–"} / {f2?.ToString() ?? "–"} rpm");
        if (_chipIcons.TryGetValue("fans", out var fan) && fan is Controls.FanIcon fi) fi.SetRpm(Math.Max(f1 ?? 0, f2 ?? 0)); // turns with the fan speed
    }

    private async void CkMode_Click(object sender, RoutedEventArgs e)
    {
        if (AsusAcpi.Instance is not { } a || sender is not RadioButton { Tag: string tag }) return;
        int requested = int.Parse(tag);
        if (SkinDialog.Show(Window.GetWindow(this), $"Switch the fan mode to {AsusAcpi.ModeName(requested)}?", "Fan mode", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            int m = AppSettings.Current.AsusFanMode;
            CkSilent.IsChecked = m == AsusAcpi.ModeSilent; CkBalanced.IsChecked = m == AsusAcpi.ModeBalanced; CkTurbo.IsChecked = m == AsusAcpi.ModeTurbo;
            return;
        }
        if (!a.SetMode(requested))
        {
            if(ModernScroll.IsVisible)Shell?.Drawer("Power profile",Text("Firmware could not confirm the change. Check your charger and Device Control."));
            ScanStatus.Text = "Firmware could not confirm this mode. Check Device Control and charger status.";
            int m0 = AppSettings.Current.AsusFanMode;
            CkSilent.IsChecked = m0 == AsusAcpi.ModeSilent; CkBalanced.IsChecked = m0 == AsusAcpi.ModeBalanced; CkTurbo.IsChecked = m0 == AsusAcpi.ModeTurbo;
            return;
        }
        AppSettings.Current.AsusFanMode = requested; AppSettings.Current.Save();
        await Task.Run(() => FanSettings.ApplyAsus(a)); // same as the ASUS page: mode, then curves / power limits again
        ActivityLog.Add("Dashboard", $"Performance mode → {AsusAcpi.ModeName(AppSettings.Current.AsusFanMode)}");
    }

    private void ShowPins()
    {
        var pins = AppSettings.Current.PinnedFeatures.Select(FeatureIndex.ByTitle).Where(f => f != null).ToList();
        FillShortcuts();PinList.ItemsSource = pins;
        PinHint.Visibility = pins.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Go_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string tag)
            Application.Current.Windows.OfType<MainWindow>().FirstOrDefault()?.Navigate(tag);
    }

    private void Pin_Open(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.Tag is Feature f) Jump.To(f); }

    private void Pin_Remove(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.Tag is Feature f) FeatureIndex.TogglePin(f); }

    private void Refresh()
    {
        var cpu = _monitor.GetCpuUsage();
        CpuText.Text = $"{cpu:0}%";
        CpuBar.Value = cpu;

        var (total, avail, load) = _monitor.GetMemory();
        UpdateSurface(cpu,load);
        RamText.Text = $"{load}%";
        RamBar.Value = load;
        CpuTrace.Push(cpu);
        RamTrace.Push(total>0?load:null);
        CpuSummary.Text=CpuText.Text;
        RamSummary.Text=total>0?RamText.Text:"Unavailable";
        RamDetail.Text = $"{Format.Bytes((long)(total - avail))} of {Format.Bytes((long)total)} used";

        if (SystemMonitor.SystemDrive() is { IsReady: true } d)
        {
            double usedPct = 100.0 * (d.TotalSize - d.TotalFreeSpace) / d.TotalSize;
            DiskText.Text = $"{usedPct:0}%";
            DiskBar.Value = usedPct;
            graphs["Storage used"].Push(usedPct);PushNow("Storage used",usedPct);
            DiskDetail.Text = $"{Format.Bytes(d.TotalFreeSpace)} free of {Format.Bytes(d.TotalSize)}";
        }
        UptimeText.Text = Format.Duration(SystemMonitor.Uptime);
        if (_cockpit) RefreshCockpit(cpu, load, DiskBar.Value);
        if (_tick++ % 2 == 0) _ = RefreshTemperature();
    }

    private async Task RefreshTemperature()
    {
        var t = await Task.Run(TemperatureService.ReadCelsius);
        graphs["Temperature"].Push(t);PushNow("CPU temperature",t);Indicate("Temperature",t);
        if (_cockpit) _ = RefreshCockpitSlow(t);
        if (t is { } c)
        {
            TempText.Text = $"{c:0} °C";
            TempText.Foreground = (Brush)FindResource(c > 85 ? "BadBrush" : c > 70 ? "WarnBrush" : "TextBrush");
            TempDetail.Text = c > 85 ? "Very hot – check fans / airflow" : c > 70 ? "Warm" : "Normal";
        }
        else
        {
            TempText.Text = "n/a";
            TempDetail.Text = "This PC doesn't report temperature to Windows";
        }
    }

    private void ReviewFiles(object sender,RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.Navigate("cleaner");
    private void ToggleReport(object sender,RoutedEventArgs e)
    {
        bool open=ReportPane.Visibility!=Visibility.Visible;
        ReportPane.Visibility=open ? Visibility.Visible : Visibility.Collapsed;
        ReportButton.Content=open ? "Hide report" : "View report";
        if(open){ ReportPane.ScrollToTop(); Motion.Enter(ReportPane); }
    }
    private bool _autoScanned; // per page instance: a fresh dashboard (e.g. after Reset all) scans again
    private bool _scanning;

    private void ScanOnOpen_Changed(object sender, RoutedEventArgs e)
    {
        if (AppSettings.Current.ScanOnOpen == (ScanOnOpenBox.IsChecked == true)) return;
        AppSettings.Current.ScanOnOpen = ScanOnOpenBox.IsChecked == true;
        AppSettings.Current.Save();
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await RunScan(auto: false);

    /// <summary>Smart Scan: only measures (junk sizes, startup count, memory, disk, power plan) – changes nothing.</summary>
    private async Task RunScan(bool auto)
    {
        if (_scanning) return;
        _scanning = true;
        ReportLine.Text="Smart Scan running in the background…";
        ReportButton.IsEnabled=false;
        ReportPane.Visibility=Visibility.Collapsed;ReportButton.Content="View report";
        Helpers.Motion.Pulse(ring,true);Helpers.Motion.Pulse(CkHealthArc, true); Helpers.Motion.Pulse(ScoreRing, true); // breathing ring while scanning
        try { await ScanCore(auto); }
        catch (Exception ex) { ReportLine.Text = ScanStatus.Text = "Scan failed: " + ex.Message; ScoreText.Text = "!"; }
        finally { Motion.Pulse(ring,false);ChangeLevel(); _scanning = false; ScanBtn.IsEnabled = true; Helpers.Motion.Pulse(CkHealthArc, false); Helpers.Motion.Pulse(ScoreRing, false); }
    }

    /// <summary>One Smart Scan result. Level: ok, ignore (safe to ignore), look (worth a look), important.</summary>
    public record Finding(string Title, string Detail, string Level)
    {
        public string Verdict => Level switch { "ok" => "OK", "ignore" => "Safe to ignore", "look" => "Worth a look", _ => "Important" };
    }

    private async Task ScanCore(bool auto)
    {
        ScanBtn.IsEnabled = FixBtn.IsEnabled = false;
        ScoreText.Text = "…";
        HeroTitle.Text = "Checking this PC…";
        CkHealthText.Text = "…"; CkHealthNote.Text = "Smart Scan running…";
        ScanStatus.Text = auto ? "Checking this PC automatically (only looking – nothing is changed)…" : "Scanning…";
        var f = new List<Finding>();
        int score = 100;

        // 1. Junk – only disk space, so usually safe to ignore
        _junk = await JunkReport.Get(!auto);
        if(JunkReport.Error.Length>0) throw new InvalidOperationException(JunkReport.Error);
        long junkBytes = _reportedBytes = _junk.Sum(c => c.SizeBytes);
        var top = string.Join(", ", _junk.Where(c => c.SizeBytes > 0).OrderByDescending(c => c.SizeBytes).Take(4).Select(c => $"{c.Name} {Format.Bytes(c.SizeBytes)}"));
        double sysFree = SystemMonitor.SystemDrive() is { IsReady: true } sd ? 100.0 * sd.TotalFreeSpace / sd.TotalSize : 100;
        if (junkBytes > 1L << 30 && sysFree < 15) { score -= 15; f.Add(new($"🧹 {Format.Bytes(junkBytes)} of junk files", "Your system drive is getting full – cleaning these frees space Windows needs. " + top, "look")); }
        else if (junkBytes > 100L << 20) { score -= (int)Math.Min(8, junkBytes / (1L << 30) * 2); f.Add(new($"🧹 {Format.Bytes(junkBytes)} of junk files", "Caches and temporary files only take disk space – they don't slow the PC. Clean them when you like. " + top, "ignore")); }
        else f.Add(new($"✅ Junk files: only {Format.Bytes(junkBytes)}", "Nothing worth cleaning.", "ok"));

        // 2. Startup
        var startup = await Task.Run(StartupManager.GetItems);
        int enabled = startup.Count(s => s.IsEnabled);
        if (enabled > 8) { score -= Math.Min(15, (enabled - 8) * 3); f.Add(new($"🚀 {enabled} apps start with Windows", "Too many slow down start-up and use memory in the background. Review them in Startup Apps.", "look")); }
        else f.Add(new($"✅ Startup is light ({enabled} apps)", "", "ok"));

        // 3. Memory
        var (_, _, load) = _monitor.GetMemory();
        if (load > 85) { score -= 10; f.Add(new($"🧠 Memory is {load}% full", "Close apps you don't need (browsers with many tabs use a lot). If it's always this high, more RAM would help.", "look")); }
        else f.Add(new($"✅ Memory use is fine ({load}%)", "", "ok"));

        // 4. Every drive: space
        foreach (var d in System.IO.DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == System.IO.DriveType.Fixed))
        {
            double freePct = 100.0 * d.TotalFreeSpace / Math.Max(1, d.TotalSize);
            string n = $"{d.Name.TrimEnd('\\')} {d.VolumeLabel}".Trim();
            bool sys = d.Name.StartsWith(System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C", StringComparison.OrdinalIgnoreCase);
            if (freePct < 10) { score -= sys ? 20 : 5; f.Add(new($"💾 {n}: only {freePct:0}% free ({Format.Bytes(d.TotalFreeSpace)})", sys ? "Windows needs free space for updates and its page file – clean junk or move files to another drive." : "Fine to use, but full drives slow down and can't take new files.", sys ? "important" : "look")); }
            else if (freePct < 15 && sys) { score -= 10; f.Add(new($"💾 {n}: {freePct:0}% free", "Getting low – Windows slows down below about 15%.", "look")); }
            else f.Add(new($"✅ {n}: {freePct:0}% free ({Format.Bytes(d.TotalFreeSpace)})", "", "ok"));
        }

        // 5. Drive health + devices + antivirus + battery (one background pass)
        var (unhealthy, badDevices, avOff, bat) = await Task.Run(async () =>
        {
            // only lines marked DISK| count, so nothing else PowerShell prints (progress, warnings) can look like a failing drive
            var script = "$ProgressPreference='SilentlyContinue'; Get-PhysicalDisk | ? { $_.HealthStatus -ne 'Healthy' } | % { \"DISK|$($_.FriendlyName) ($($_.HealthStatus))\" }";
            var r = await ProcessRunner.RunAsync("powershell", "-NoProfile -EncodedCommand " + Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)), 30_000);
            var disks = r.ExitCode == 0 ? r.Output.Split('\n').Select(x => x.Trim()).Where(x => x.StartsWith("DISK|")).Select(x => x[5..]).ToList() : new List<string>();
            var bad = new List<string>();
            try
            {
                using var q = new System.Management.ManagementObjectSearcher("SELECT Name FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0 AND ConfigManagerErrorCode <> 22");
                foreach (System.Management.ManagementObject o in q.Get()) bad.Add(o["Name"]?.ToString() ?? "Unknown device");
            }
            catch { }
            bool? off = null;
            try
            {
                using var q = new System.Management.ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT productState FROM AntiVirusProduct");
                var states = q.Get().Cast<System.Management.ManagementObject>().Select(o => (Convert.ToInt64(o["productState"]) >> 12) & 0xF).ToList();
                if (states.Count > 0) off = !states.Any(s => s == 1);
            }
            catch { }
            return (disks, bad, off, BatteryHealth.Read());
        });
        if (unhealthy.Count > 0) { score -= 30; f.Add(new("⚠ Drive health warning: " + string.Join(", ", unhealthy), "The drive itself reports a problem. Back up your files now, then check it in Settings → Storage → Disks & volumes.", "important")); }
        else f.Add(new("✅ Drives report healthy", "", "ok"));
        if (badDevices.Count > 0) f.Add(new($"🔌 {badDevices.Count} device(s) have a problem", string.Join(", ", badDevices.Take(4)) + " – often a missing driver. Try System Info → Driver updates, or Device Manager.", "look"));
        if (avOff == true) { score -= 20; f.Add(new("🛡 Antivirus is off", "Turn on Microsoft Defender (Windows Security → Virus & threat protection) or your antivirus.", "important")); }
        if (bat.Present && bat.HealthPercent is { } h)
        {
            if (h < 60) f.Add(new($"🔋 Battery health {h:0}%", bat.Verdict + (bat.Cycles is > 0 ? $" ({bat.Cycles} cycles)" : ""), "look"));
            else if (h < 80) f.Add(new($"🔋 Battery health {h:0}%", "Some normal wear – nothing to do. Keeping it between 20% and 80% (ASUS battery care) slows it down.", "ignore"));
            else f.Add(new($"✅ Battery health {h:0}%", "", "ok"));
        }

        // 6. Temperature
        if (await Task.Run(TemperatureService.ReadCelsius) is { } t && t > 88)
        { score -= 10; f.Add(new($"🌡 CPU is hot ({t:0} °C)", "Check the vents aren't blocked, use a hard surface, or a cooler fan mode (Fans & Thermals).", "look")); }

        // 7. ASUS driver that breaks fan control
        if (DeviceInfo.IsAsus && DirectFan.SciTooNew(DirectFan.SciDriverVersion()))
            f.Add(new("🌀 ASUS driver blocks direct fan control", $"System Control Interface {DirectFan.SciDriverVersion()} hides the fans. Only matters if you use custom fan curves – Fans & Thermals has a guided fix.", "ignore"));

        // 8. Tor leftovers
        if (AppSettings.Current.NetBackup != null && TorService.State == TorState.Off)
            f.Add(new("🌐 Network settings from an earlier Tor session", "Open Tor & VPN → Reset to put the proxy/DNS back.", "important"));

        // 9. Power plan
        var plans = await PerformanceService.GetPowerPlansAsync();
        var active = plans.FirstOrDefault(p => p.IsActive);
        _switchToHighPerf = active != null && active.Name.Contains("saver", StringComparison.OrdinalIgnoreCase);
        if (_switchToHighPerf) { score -= 10; f.Add(new($"🔋 Power plan is \"{active!.Name}\"", "This slows the CPU down. Fix all switches to Balanced.", "look")); }
        else if (active != null) f.Add(new($"✅ Power plan: {active.Name}", "", "ok"));

        // 10. Vault backups
        if (VaultService.Exists)
        {
            if (VaultService.KeyMissing) f.Add(new("🔐 Vault key file is missing", "Open the Vault and unlock it – the key is put back from this PC's copy, or restore it from a backup.", "important"));
            var (bok, btext) = VaultBackup.Health();
            if (!bok) { score -= 5; f.Add(new("🔐 Vault backup", btext, "look")); }
            else f.Add(new("✅ Vault backup", btext, "ok"));
        }


        score = Math.Clamp(score, 0, 100);
        ShowScore(score);
        // the things to act on first
        Findings.ItemsSource = f.OrderBy(x => x.Level switch { "important" => 0, "look" => 1, "ignore" => 2, _ => 3 }).ToList();
        int act = f.Count(x => x.Level is "important" or "look");
        CkHealthNote.Text = act == 0 ? "Smart Scan · all good" : $"Smart Scan · {act} thing{(act == 1 ? "" : "s")} to look at";
        ScanStatus.Text = $"Scan finished {DateTime.Now:t} – " + (act == 0 ? "nothing needs your attention." : $"{act} thing(s) worth a look, listed first.") + (FixHint(junkBytes) is { } hint ? " " + hint : "");
        ActivityLog.Add("Smart Scan", $"Health score {score}, junk {Format.Bytes(junkBytes)}, {enabled} startup apps, {act} to check");
        ReportLine.Text=$"{DateTime.Now:t}  ·  {act} to review  ·  {Format.Bytes(junkBytes)} found";
        ReportButton.IsEnabled=true;ChangeLevel();
        FixBtn.IsEnabled = _junk.Any(c=>!c.IsRecycleBin && c.SizeBytes>0) || _switchToHighPerf;
    }

    private string? FixHint(long junkBytes) => junkBytes > 0 || _switchToHighPerf ? "Press Fix all to clean up – you'll be asked to confirm first." : null;

    private void ShowScore(int score)
    {
        Motion.Gauge(ring,score);
        ScoreText.Text = score.ToString();
        ScoreRing.Stroke = (Brush)FindResource(score >= 80 ? "GoodBrush" : score >= 50 ? "WarnBrush" : "BadBrush");
        // arc length is measured in stroke-thickness units: circumference of the stroke's centre line / thickness
        double units = Math.PI * (150 - 12) / 12;
        ScoreRing.StrokeDashArray = new DoubleCollection { units * score / 100.0, 1000 };
        CkHealthText.Text = score.ToString();
        Helpers.Motion.Gauge(CkHealthArc, score);
        HeroTitle.Text = score >= 90 ? "Your PC is in great shape" : score >= 75 ? "Your PC is in good shape"
            : score >= 50 ? "A few things could be better" : "Your PC needs some attention";
    }

    private async void Fix_Click(object sender, RoutedEventArgs e)
    {
        if (JunkReport.Busy || JunkReport.Current!=_junk) { ScanStatus.Text="File report changed. Run Smart Scan again.";return; }
        var chosen=_junk.Where(c=>!c.IsRecycleBin && c.SizeBytes>0 && c.IsSelected).ToList();
        // same rule as JunkReport.Clean: a partly ticked category removes only its chosen files, a fully ticked one the whole category
        long total=chosen.Sum(c=>c.IsPartial ? c.ChosenBytes : c.SizeBytes);
        int partly=chosen.Count(c=>c.IsPartial);
        if (chosen.Count==0 && !_switchToHighPerf) {ScanStatus.Text="No cleanup categories selected. Choose Review files.";return;}
        var msg=$"Remove up to {Format.Bytes(total)} from {chosen.Count} selected categor{(chosen.Count==1?"y":"ies")}"+(partly>0?$" ({partly} with only some files chosen)":"")+" and flush the DNS cache?"+
            (_switchToHighPerf ? "\n\nWindows will also switch to the Balanced power plan." : "")+
            "\n\nThe Recycle Bin stays untouched. Choose No and then Review files to change your selection.";
        if(SkinDialog.Show(Window.GetWindow(this),msg,"Fix all",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        ScanBtn.IsEnabled=FixBtn.IsEnabled=false;
        var result=await JunkReport.Clean(chosen);
        if(result==null){ScanBtn.IsEnabled=true; ScanStatus.Text="Unable to finish. Refresh the report.";return;}
        long freed=result.BytesFreed;
        await NetworkService.FlushDnsAsync();
        if (_switchToHighPerf)
        {
            var balanced = (await PerformanceService.GetPowerPlansAsync()).FirstOrDefault(p => p.Id == new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"));
            if (balanced != null) await PerformanceService.SetActiveAsync(balanced);
        }
        ActivityLog.Add("Smart Scan", $"Fix all freed {Format.Bytes(freed)}");
        await RunScan(auto:true);
        ScanStatus.Text=$"Freed {Format.Bytes(freed)} · {result.FilesSkipped:N0} skipped. "+ScanStatus.Text;
    }
}
