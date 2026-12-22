using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class FirewallView : UserControl
{
    public FirewallView()
    {
        InitializeComponent();
        GuardOn.IsChecked = AppSettings.Current.NetworkGuardEnabled;
        HoldOn.IsChecked = AppSettings.Current.HoldNewApps;
        TimeoutBox.ItemsSource = Timeouts.Select(t => t.label).ToList();
        TimeoutBox.SelectedIndex = Math.Max(0, Array.FindIndex(Timeouts, t => t.seconds == AppSettings.Current.AskTimeoutSeconds));
        NoAnswerBox.ItemsSource = new[] { "keep it blocked (until restart)", "allow it this time" };
        NoAnswerBox.SelectedIndex = AppSettings.Current.NoAnswerAction == "allow" ? 1 : 0;
        LogDest.IsChecked = AppSettings.Current.LogDestinations;
        StrictWin.IsChecked = AppSettings.Current.StrictAllowWindows;
        StrictClassicBox.IsChecked = AppSettings.Current.StrictClassic;
        AskChanged.IsChecked = AppSettings.Current.AskIfProgramChanges;
        TrustPub.IsChecked = AppSettings.Current.TrustSamePublisher;
        AskCountry.IsChecked = AppSettings.Current.AskNewCountry;
        ShowStrict();
        ShowMaster();
        DisplayTimer.Bind(this, _liveTimer);
        _liveTimer.Tick += (_, _) => { if (ShowLive.IsChecked == true && LivePause.IsChecked != true && IsVisible) RefreshLive(); };
        Unloaded += (_, _) => _liveTimer.Stop();
        _settingsReady = true;
        NetworkGuard.AppsChanged += Reload;
        Unloaded += (_, _) => NetworkGuard.AppsChanged -= Reload;
        Loaded += async (_, _) =>
        {
            NetworkGuard.AppsChanged -= Reload; NetworkGuard.AppsChanged += Reload;
            Reload();
            
            GeoIp.EnsureLoaded();
            ShowGeo();
            FwState.Text = await FirewallService.IsFirewallOnAsync()
                ? "Windows Firewall: on ✔"
                : "⚠ Windows Firewall is off (or replaced by another firewall) – blocks won't work until it is on.";
        };
    }

    private void Reload()
    {
        if (ShowWindows == null || ShowLog == null || List == null || LiveList == null || LogList == null) return;
        bool log = ShowLog.IsChecked == true, live = ShowLive.IsChecked == true;
        LogCard.Visibility = log ? Visibility.Visible : Visibility.Collapsed;
        LiveCard.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        AppsCard.Visibility = log || live ? Visibility.Collapsed : Visibility.Visible;
        GeoBar.Visibility = log || live ? Visibility.Visible : Visibility.Collapsed;
        ShowCountries();
        if (log) { ShowLogList(); return; }
        if (live) { RefreshLive(); return; }
        bool win = ShowWindows.IsChecked == true;
        var apps = AppSettings.Current.NetApps.Where(a => a.IsWindows == win).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        // countries each app connected to, from the saved list and the connection log
        var seen = ConnectionLog.Entries.Where(e => e.Country.Length > 0)
            .GroupBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Country.Split(' ')[0]).Distinct().ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var a in apps) a.SeenCountries = seen.TryGetValue(a.Path, out var cs) ? cs : new();
        var keep = (List.SelectedItem as FwAppRow)?.App.Path;
        var rows = AppRows(apps);
        List.ItemsSource = null;
        List.ItemsSource = rows;
        if (keep != null) List.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.App.Path, keep, StringComparison.OrdinalIgnoreCase));
        Count.Text = $"{apps.Count} apps · {apps.Count(a => !a.Allowed)} blocked · {apps.Count(a => a.TemporaryBlock)} until restart";
        int newToday = apps.Count(a => a.FirstSeen.Date == DateTime.Today);
        Summary(($"{apps.Count} {(win ? "Windows apps" : "apps")}", ListUi.Tone.Accent),
                ($"{apps.Count(a => a.Allowed)} allowed", ListUi.Tone.Good),
                ($"{apps.Count(a => !a.Allowed && !a.TemporaryBlock)} blocked", ListUi.Tone.Bad),
                ($"{apps.Count(a => a.TemporaryBlock)} blocked until restart", ListUi.Tone.Warn),
                ($"{newToday} new today", ListUi.Tone.Neutral),
                (AppFirewall.On ? "App firewall on" : "App firewall off", AppFirewall.On ? ListUi.Tone.Good : ListUi.Tone.Warn),
                (StrictFirewall.On ? "Strict mode on" : "Strict mode off", StrictFirewall.On ? ListUi.Tone.Good : ListUi.Tone.Neutral));
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (List != null) List.SelectedItem = null;
        HideDetails();
        Reload();
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        if (SkinDialog.Show("Clear the connection log?", "App Firewall", MessageBoxButton.YesNo) == MessageBoxResult.Yes) { ConnectionLog.Clear(); Reload(); }
    }

    private static readonly (string label, int seconds)[] Timeouts = { ("30 s", 30), ("1 min", 60), ("2 min", 120), ("5 min", 300), ("15 min", 900) };
    private bool _settingsReady;

    private void Hold_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.HoldNewApps = HoldOn.IsChecked == true;
        AppSettings.Current.Save();
        ActivityLog.Add("App Firewall", "Hold new apps until answered: " + (HoldOn.IsChecked == true ? "on" : "off"));
    }

    private void NoAnswer_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!_settingsReady) return;
        var s = AppSettings.Current;
        if (TimeoutBox.SelectedIndex >= 0) s.AskTimeoutSeconds = Timeouts[TimeoutBox.SelectedIndex].seconds;
        s.NoAnswerAction = NoAnswerBox.SelectedIndex == 1 ? "allow" : "block";
        s.Save();
    }

    private void GuardOn_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.NetworkGuardEnabled = GuardOn.IsChecked == true;
        AppSettings.Current.Save();
        ActivityLog.Add("App Firewall", "Ask mode " + (GuardOn.IsChecked == true ? "on" : "off"));
    }

    private async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: NetApp app } box) return;
        bool allow = box.IsChecked == true;
        if (!allow && app.IsWindows && !NetworkGuard.CriticalNames.Contains(app.Name) &&
            SkinDialog.Show($"{app.Name} is part of Windows. Blocking it can break features such as updates, the Store or sign-in.\n\nBlock it anyway?",
                "App Firewall", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        { box.IsChecked = true; return; }
        if (!(!allow && app.IsWindows) &&
            SkinDialog.Show(allow ? $"Allow {app.Name} to use the internet again?" : $"Block {app.Name} from the internet?\n\nIt can't connect until you tick it again here.",
                "App Firewall", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        { box.IsChecked = !allow; return; }
        box.IsEnabled = false;
        if (!await NetworkGuard.SetAllowedAsync(app, allow)) box.IsChecked = app.Allowed;
        box.IsEnabled = true;
        Reload();
    }

    // ---------- strict mode ----------

    private void ShowStrict()
    {
        StrictOn.IsChecked = StrictFirewall.On;
        StrictState.Text = StrictFirewall.On
            ? (AppSettings.Current.StrictEngine == "wfp" ? "ON (Windows Filtering Platform filters, like simplewall – popups appear the instant an app is blocked) – only" : "ON (Windows Firewall rules) – only") + " apps ticked under Other apps / Windows apps can go online. Anything else is blocked and you get a popup showing where it tried to go. New apps stay blocked while FusionDeck is closed."
            : "Off – apps go online unless you block them (Windows' normal behaviour).";
    }

    private async void Strict_Click(object sender, RoutedEventArgs e)
    {
        bool want = StrictOn.IsChecked == true;
        StrictOn.IsChecked = StrictFirewall.On;
        if (want && SkinDialog.Show(Window.GetWindow(this),
                "Turn on strict mode?\n\n• Outgoing traffic is blocked for every app you haven't allowed (FusionDeck's own Windows Filtering Platform filters, like simplewall).\n" +
                "• Apps already allowed in the list keep working; Windows' own programs are allowed automatically (if that box is ticked).\n" +
                "• Any other app that tries to go online is blocked and you get an Allow / Block popup.\n" +
                "• It stays on even when FusionDeck is closed – new apps then stay blocked until you open it. Turn it off here at any time.",
                "Strict mode", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        StrictOn.IsEnabled = false;
        var p = new Progress<string>(m => StrictState.Text = m);
        try { StrictState.Text = want ? await StrictFirewall.EnableAsync(p) : await StrictFirewall.DisableAsync(p); }
        catch (Exception ex) { StrictState.Text = "❌ " + ex.Message; }
        StrictOn.IsEnabled = true;
        StrictOn.IsChecked = StrictFirewall.On;
        Reload();
    }

    private void ShowMaster()
    {
        bool on = AppFirewall.On;
        MasterOn.IsChecked = on;
        FirewallSummary.Text=(on?"App firewall on":"App firewall off")+(StrictFirewall.On?"   /   Strict mode on":"   /   Strict mode off");
        MasterState.Text = on
            ? "ON – FusionDeck watches which apps go online, asks you about new or changed ones, and adds Windows Firewall rules for your choices."
            : "OFF – only Windows Firewall's own rules apply. No popups; FusionDeck's block rules are kept but switched off. Tick the box to turn them back on.";
        StrictCard.IsEnabled = on;
        TrustPub.IsEnabled = AskChanged.IsChecked == true;
    }

    private async void Master_Click(object sender, RoutedEventArgs e)
    {
        bool want = MasterOn.IsChecked == true;
        MasterOn.IsChecked = AppFirewall.On;
        string q = want
            ? "Turn the App Firewall back on?\n\n• Your block rules are switched back on.\n• New and changed apps are asked about again." + (AppSettings.Current.StrictBeforeOff ? "\n• Strict mode was on before, so it's turned back on too." : "")
            : "Turn the App Firewall off and use only Windows Firewall?\n\n• No more Allow / Block popups and no monitoring.\n• FusionDeck's block rules are switched off (kept, not deleted) – apps you blocked can go online again.\n" +
              (StrictFirewall.On ? "• Strict mode is turned off (Windows' normal 'allow outgoing' comes back); it's turned on again when you switch the App Firewall back on.\n" : "") +
              "• Your list of apps and choices is kept.";
        if (SkinDialog.Show(Window.GetWindow(this), q, "App Firewall", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        MasterOn.IsEnabled = false;
        var p = new Progress<string>(m => MasterState.Text = m);
        string msg;
        try { msg = await AppFirewall.SetAsync(want, p); }
        catch (Exception ex) { msg = "❌ " + ex.Message; }
        MasterOn.IsEnabled = true;
        ShowStrict();
        ShowMaster();
        if (msg.Length > 0) MasterState.Text = msg;
        Reload();
    }

    private void OpenWf_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mmc.exe", "wf.msc") { UseShellExecute = true }); }
        catch (Exception ex) { SkinDialog.Show(ex.Message, "Windows Firewall"); }
    }

    private void OpenWs_Click(object sender, RoutedEventArgs e) => VpnService.Shell("windowsdefender://network");

    private void Change_Click(object sender, RoutedEventArgs e)
    {
        var s = AppSettings.Current;
        s.AskIfProgramChanges = AskChanged.IsChecked == true;
        s.TrustSamePublisher = TrustPub.IsChecked == true;
        s.AskNewCountry = AskCountry.IsChecked == true;
        s.Save();
        TrustPub.IsEnabled = s.AskIfProgramChanges;
        if (s.AskNewCountry && !GeoIp.Downloaded)
            SkinDialog.Show(Window.GetWindow(this), "Countries come from the free country list, which isn't downloaded yet. Use \"Download country database\" on this page – until then this check can't tell countries apart.",
                "App Firewall", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ---------- recommended to block ----------

    private List<RecBlock> _rec = new();

    private async void RecExp_Expanded(object sender, RoutedEventArgs e)
    {
        if (_rec.Count > 0) return;
        RecState.Text = "Checking…";
        _rec = await RecommendedBlocks.ListAsync();
        RecList.ItemsSource = _rec;
        ShowRecState();
    }

    private void ShowRecState() =>
        RecState.Text = $"{_rec.Count(r => r.Blocked)} of {_rec.Count} blocked." + (AppFirewall.On ? "" : " The App Firewall is off, so these rules are switched off too.");

    private async void Rec_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RecBlock r } b) return;
        bool block = !r.Blocked;
        if (SkinDialog.Show(Window.GetWindow(this),
                (block ? $"Block \"{r.Title}\" from the internet?\n\n{r.Why}\n\nIf blocked: {r.Breaks}" : $"Allow \"{r.Title}\" to use the internet again?") +
                $"\n\n({r.What})\nYou can change it back here at any time.",
                "App Firewall", MessageBoxButton.YesNo, block && !r.Safe ? MessageBoxImage.Warning : MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        b.IsEnabled = false;
        var err = await RecommendedBlocks.SetAsync(r, block);
        b.IsEnabled = true;
        if (err != null) RecState.Text = "❌ " + err; else ShowRecState();
    }

    private async void RecAll_Click(object sender, RoutedEventArgs e)
    {
        var todo = _rec.Where(r => r.Safe && !r.Blocked).ToList();
        if (todo.Count == 0) { RecState.Text = "All recommended ones are already blocked."; return; }
        if (SkinDialog.Show(Window.GetWindow(this), "Block these from the internet?\n\n" + string.Join("\n", todo.Select(t => "• " + t.Title)) +
                "\n\nNothing is disabled; each can be allowed again here. The 'Optional' ones are left as they are.",
                "App Firewall", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        RecAllBtn.IsEnabled = false;
        var errs = new List<string>();
        foreach (var r in todo) if (await RecommendedBlocks.SetAsync(r, true) is { } err) errs.Add($"{r.Title}: {err}");
        RecAllBtn.IsEnabled = true;
        ShowRecState();
        if (errs.Count > 0) RecState.Text += " ❌ " + string.Join("; ", errs);
    }

    private void StrictClassic_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.StrictClassic = StrictClassicBox.IsChecked == true;
        AppSettings.Current.Save();
        if (StrictFirewall.On && (AppSettings.Current.StrictEngine == "wfp") == AppSettings.Current.StrictClassic)
            StrictState.Text = "Turn strict mode off and on again to switch method.";
    }

    private void StrictWin_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.StrictAllowWindows = StrictWin.IsChecked == true;
        AppSettings.Current.Save();
    }

    private void LogDest_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.LogDestinations = LogDest.IsChecked == true;
        AppSettings.Current.Save();
    }

    // ---------- countries ----------

    private void ShowGeo()
    {
        GeoBtn.Content = GeoIp.Downloaded ? "Update country database" : "Download country database";
        GeoState.Text = GeoIp.Downloaded
            ? $"Countries shown from the offline database ({GeoIp.FileDate:MMM yyyy}). {GeoIp.Attribution}."
            : "Countries need a one-time download.";
        GeoBtn.ToolTip = "Downloads the country database once (about 4.5 MB) so each destination shows its country. Lookups then happen on this PC only – addresses are never sent anywhere.";
    }

    private async void GeoDownload_Click(object sender, RoutedEventArgs e)
    {
        GeoBtn.IsEnabled = false;
        GeoState.Text = "Downloading…";
        GeoState.Text = await GeoIp.DownloadAsync();
        GeoBtn.IsEnabled = true;
        GeoBtn.Content = "Update country database";
        Reload();
    }

    // ---------- log ----------

    private void ShowLogList()
    {
        var q = LogFilter.Text.Trim();
        var items = q.Length == 0 ? (System.Collections.IEnumerable)ConnectionLog.Entries
            : ConnectionLog.Entries.Where(x => (x.App + " " + x.Event + " " + x.Route + " " + x.Path).Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        LogList.ItemsSource = items;
        Count.Text = q.Length == 0 ? $"{ConnectionLog.Entries.Count} events" : $"{((System.Collections.IList)items).Count} of {ConnectionLog.Entries.Count} events";
        int today = ConnectionLog.Entries.Count(x => x.Time.Date == DateTime.Today);
        Summary(($"{ConnectionLog.Entries.Count} events kept", ListUi.Tone.Accent), ($"{today} today", ListUi.Tone.Neutral),
                (AppSettings.Current.LogDestinations ? "Logging every new destination" : "Logging app decisions only", ListUi.Tone.Neutral));
    }

    private void LogFilter_Changed(object sender, TextChangedEventArgs e) => ShowLogList();

    private void ExportLog_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = $"connections-{DateTime.Now:yyyyMMdd-HHmm}.csv", Filter = "CSV|*.csv" };
        if (dlg.ShowDialog() != true) return;
        try { ConnectionLog.ExportCsv(dlg.FileName); Count.Text = "Saved " + dlg.FileName; }
        catch (Exception ex) { SkinDialog.Show(ex.Message, "Export"); }
    }

    // ---------- live connections ----------

    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _liveBusy;

    private void LiveRefresh_Click(object sender, RoutedEventArgs e) => RefreshLive();

    private async void RefreshLive()
    {
        if (_liveBusy) return;
        _liveBusy = true;
        try
        {
            bool udp = LiveUdp.IsChecked == true;
            var q = LiveFilter.Text.Trim();
            var all = await Task.Run(() => LiveConnections.Snapshot(udp));
            var rows = all.Where(c => c.Proto == "UDP" || (!System.Net.IPAddress.IsLoopback(c.Remote) && !c.Remote.Equals(System.Net.IPAddress.Any) && !c.Remote.Equals(System.Net.IPAddress.IPv6Any)))
                          .Where(c => q.Length == 0 || (c.App + " " + c.Path + " " + c.Line + " " + c.Country).Contains(q, StringComparison.OrdinalIgnoreCase))
                          .OrderBy(c => c.App, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Destination).ToList();
            var keep = LiveList.SelectedItem as LiveConn;
            LiveList.ItemsSource = rows;
            if (keep != null) LiveList.SelectedItem = rows.FirstOrDefault(r => r.Pid == keep.Pid && r.Destination == keep.Destination && r.LocalPort == keep.LocalPort);
            Count.Text = $"{rows.Count} connection(s) · {rows.Select(r => r.Path).Distinct().Count()} app(s)" + (PacketCapture.Running ? $" · ● capturing since {PacketCapture.Started:T}" : "");
            if (ShowLive.IsChecked == true)
                Summary(($"{rows.Count} connections", ListUi.Tone.Accent), ($"{rows.Select(r => r.Path).Distinct().Count()} apps", ListUi.Tone.Neutral),
                        ($"{rows.Count(r => r.State == "connected")} connected", ListUi.Tone.Good),
                        (PacketCapture.Running ? $"Capturing since {PacketCapture.Started:T}" : "Not capturing", PacketCapture.Running ? ListUi.Tone.Warn : ListUi.Tone.Neutral));
        }
        catch (Exception ex) { Count.Text = ex.Message; }
        finally { _liveBusy = false; }
    }

    private CancellationTokenSource? _trace;

    private async void Trace_Click(object sender, RoutedEventArgs e)
    {
        if (LiveList.SelectedItem is not LiveConn c || c.Proto == "UDP") { Count.Text = "Pick a TCP connection first."; return; }
        _trace?.Cancel();
        _trace = new CancellationTokenSource();
        TraceOut.Visibility = Visibility.Visible;
        TraceOut.Text = $"Route from this PC to {c.Remote} ({c.App}, {c.Country})…\n";
        var p = new Progress<string>(l => { TraceOut.AppendText(l + "\n"); TraceOut.ScrollToEnd(); });
        try { await PacketCapture.TraceRouteAsync(c.Remote.ToString(), p, _trace.Token); }
        catch (Exception ex) { TraceOut.AppendText("❌ " + ex.Message + "\n"); }
        TraceOut.AppendText("Done. \"*\" = that router doesn't answer traceroute (normal).\n");
    }

    private async void CaptureApp_Click(object sender, RoutedEventArgs e)
    {
        if (LiveList.SelectedItem is not LiveConn c) { Count.Text = "Pick one of the app's connections first."; return; }
        var ips = (LiveList.ItemsSource as IEnumerable<LiveConn> ?? Enumerable.Empty<LiveConn>())
            .Concat(LiveConnections.Snapshot(false)).Where(x => x.Path == c.Path && x.Proto == "TCP" && !GeoIp.IsPrivate(x.Remote))
            .Select(x => x.Remote.ToString()).Distinct().ToList();
        if (ips.Count == 0) { Count.Text = "That app has no internet connections open right now."; return; }
        await StartCapture(ips);
    }

    private async void CaptureAll_Click(object sender, RoutedEventArgs e) => await StartCapture(new());

    private async Task StartCapture(List<string> ips)
    {
        CapAppBtn.IsEnabled = CapAllBtn.IsEnabled = false;
        var msg = await PacketCapture.StartAsync(ips);
        Count.Text = msg;
        CapStopBtn.IsEnabled = PacketCapture.Running;
        CapAppBtn.IsEnabled = CapAllBtn.IsEnabled = !PacketCapture.Running;
    }

    private async void CaptureStop_Click(object sender, RoutedEventArgs e)
    {
        CapStopBtn.IsEnabled = false;
        Count.Text = "Stopping and converting…";
        var (msg, pcap) = await PacketCapture.StopAsync();
        CapAppBtn.IsEnabled = CapAllBtn.IsEnabled = true;
        if (SkinDialog.Show(msg + "\n\nOpen the folder?", "Packet capture", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", pcap != null ? $"/select,\"{pcap}\"" : $"\"{PacketCapture.Folder}\"") { UseShellExecute = true }); } catch { }
        }
        Count.Text = msg;
    }

    private async void LiveBlock_Click(object sender, RoutedEventArgs e)
    {
        if (LiveList.SelectedItem is not LiveConn c || c.Path.Length == 0) { Count.Text = "Pick a connection of a normal app first."; return; }
        var s = AppSettings.Current;
        var app = s.NetApps.FirstOrDefault(a => a.Path.Equals(c.Path, StringComparison.OrdinalIgnoreCase));
        if (app == null) { app = new NetApp { Path = c.Path, Name = c.App, IsWindows = NetworkGuard.IsWindowsProgram(c.Path) }; s.NetApps.Add(app); }
        if (SkinDialog.Show($"Block {app.Name} from the internet?\n{app.Path}", "App Firewall", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        if (await NetworkGuard.SetAllowedAsync(app, false)) Count.Text = $"{app.Name} is blocked.";
        RefreshLive();
    }

    private void LiveCopy_Click(object sender, RoutedEventArgs e)
    {
        if (LiveList.SelectedItem is not LiveConn c) return;
        try { Clipboard.SetText($"{c.App}\t{c.Path}\t{c.Line}\t{c.Country}"); Count.Text = "Copied."; } catch { }
    }
}
