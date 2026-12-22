using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class TorVpnView : UserControl
{
    private static readonly (string code, string name)[] Countries =
    {
        ("", "Any (best)"), ("us", "United States"), ("ca", "Canada"), ("gb", "United Kingdom"), ("de", "Germany"), ("nl", "Netherlands"),
        ("fr", "France"), ("ch", "Switzerland"), ("se", "Sweden"), ("no", "Norway"), ("fi", "Finland"), ("at", "Austria"),
        ("ro", "Romania"), ("pl", "Poland"), ("es", "Spain"), ("it", "Italy"), ("jp", "Japan"), ("sg", "Singapore"),
        ("in", "India"), ("au", "Australia"),
    };

    private bool _loading = true;
    private AppSettings S => AppSettings.Current;

    public TorVpnView()
    {
        InitializeComponent();
        CountryBox.ItemsSource = Countries.Select(c => c.name).ToList();
        CountryBox.SelectedIndex = Math.Max(0, Array.FindIndex(Countries, c => c.code == S.TorExitCountry));
        BridgeBox.SelectedItem = BridgeBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == S.TorBridges) ?? BridgeBox.Items[0];
        CustomBridges.Text = S.TorCustomBridges;
        (S.TorMode == "pc" ? ModePc : ModeProxy).IsChecked = true;
        CustomPanel.Visibility = S.TorBridges == "custom" ? Visibility.Visible : Visibility.Collapsed;
        _loading = false;
        ShowBridgeHelp();
        MarkModes();
        UpdateTopPill();

        TorService.Changed += OnTorChanged;
        Unloaded += (_, _) => TorService.Changed -= OnTorChanged;
        Loaded += async (_, _) => { TorService.Changed -= OnTorChanged; TorService.Changed += OnTorChanged; UpdateTor(); await RefreshAll(); };
    }

    private void OnTorChanged() => Dispatcher.BeginInvoke(UpdateTor);

    private void Tab_Changed(object s, RoutedEventArgs e)
    {
        if (PTor == null) return;
        PTor.Visibility = TTor.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PWg.Visibility = TWg.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PWin.Visibility = TWin.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PPsi.Visibility = TPsi.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (PPsi.Visibility == Visibility.Visible) RefreshPsi();
    }

    private Brush B(string key) => (Brush)FindResource(key);

    // ---------- overall state ----------

    private async Task RefreshAll()
    {
        var tunnels = await Task.Run(VpnService.ActiveTunnels);
        var parts = new List<string>();
        if (TorService.State == TorState.On) parts.Add(TorService.Mode == "pc" ? "Tor (whole PC)" : "Tor (browsers & apps)");
        parts.AddRange(tunnels.Where(t => !t.StartsWith(TorService.TunName + " ", StringComparison.OrdinalIgnoreCase)));
        if (PsiphonService.IsRunning) parts.Add("Psiphon");
        NowState.Text = parts.Count > 0 ? "Protected by: " + string.Join(", ", parts) : "No VPN or Tor is on – your traffic goes out through your normal connection.";
        NowState.Foreground = B(parts.Count > 0 ? "GoodBrush" : "SubTextBrush");
        _protected = parts.Count > 0;
        if (!_protected) _exitCountryName = "";
        UpdateTopPill();
        // something is on → show which country it puts you in (when nothing is on, only when you press the button)
        var sig = string.Join("|", parts);
        if (parts.Count > 0 && sig != _exitFor) { _exitFor = sig; _ = ShowExit(retry: true); }
        else if (parts.Count == 0 && _exitFor != "") { _exitFor = ""; ExitCountry.Visibility = Visibility.Collapsed; }
        RefreshPsi();
        await RefreshWg();
        await RefreshWin();
    }

    private async void Refresh_Click(object s, RoutedEventArgs e) { _exitFor = "-"; await RefreshAll(); }

    // ---------- which country am I in ----------

    private string _exitFor = "";
    private int _exitRun;

    private async Task ShowExit(bool retry)
    {
        int run = ++_exitRun;
        ExitCountry.Visibility = Visibility.Visible;
        ExitCountry.Text = "🌍 Checking which country websites see…";
        ExitCountry.Foreground = B("SubTextBrush");
        bool vpnOn = _exitFor.Length > 0 && _exitFor != "-";
        bool psi = PsiphonService.IsRunning;
        var text = await VpnService.ExitReportAsync(vpnOn, psi);
        if (retry && text.Contains("couldn't check")) { await Task.Delay(2500); if (run != _exitRun) return; text = await VpnService.ExitReportAsync(vpnOn, psi); }
        if (run != _exitRun) return;
        ExitCountry.Text = text;
        ExitCountry.Foreground = B(text.Contains("⚠") ? "WarnBrush" : "TextBrush");
        var m = System.Text.RegularExpressions.Regex.Match(text, @"([A-Z][\p{L} .'’-]+?) \(([A-Z]{2})\)");
        _exitCountryName = m.Success ? m.Groups[1].Value.Trim() : "";
        if (text.Contains("⚠") && ExitCountry.Parent is FrameworkElement) PCOptimizer.Helpers.ListUi.Attention(ExitCountry);
        UpdateTopPill();
        ActivityLog.Add("VPN", "Exit check: " + text.Split('\n')[0]);
    }

    private async void ExitCheck_Click(object s, RoutedEventArgs e) => await ShowExit(retry: false);

    // ---------- Psiphon ----------

    private void RefreshPsi()
    {
        if (PsiState == null) return;
        bool have = PsiphonService.Exe != null, running = PsiphonService.IsRunning;
        PsiGetBtn.Visibility = have ? Visibility.Collapsed : Visibility.Visible;
        PsiStartBtn.Visibility = have && !running ? Visibility.Visible : Visibility.Collapsed;
        PsiStopBtn.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        L2tpUndoBtn.Visibility = PsiphonService.NatFixOn ? Visibility.Visible : Visibility.Collapsed;
        PsiState.Text = running ? "🔒 Psiphon is running – the country you appear in is shown at the top."
            : have ? "Psiphon is ready (not running)." : "Psiphon isn't downloaded yet.";
        PsiState.Foreground = B(running ? "GoodBrush" : "TextBrush");
    }

    private async void PsiGet_Click(object s, RoutedEventArgs e)
    {
        PsiGetBtn.IsEnabled = false;
        PsiNote.Text = await PsiphonService.DownloadAsync(new Progress<string>(m => PsiNote.Text = m));
        PsiGetBtn.IsEnabled = true;
        RefreshPsi();
    }

    private async void PsiStart_Click(object s, RoutedEventArgs e)
    {
        PsiStartBtn.IsEnabled = false;
        if ((await WireGuardService.TunnelsAsync()).Any(t => t.Running))
            PsiNote.Text = "Note: a WireGuard tunnel is connected too – Psiphon will run inside it. Disconnect WireGuard if you want Psiphon's country.";
        var msg = await PsiphonService.StartAsync();
        PsiNote.Text = msg + (PsiNote.Text.StartsWith("Note") ? "  " + PsiNote.Text : "");
        PsiStartBtn.IsEnabled = true;
        await Task.Delay(6000); // let it connect before checking the country
        await RefreshAll();
    }

    private async void L2tpCheck_Click(object s, RoutedEventArgs e)
    {
        L2tpNote.Text = "Checking…";
        var p = await PsiphonService.L2tpProblemsAsync();
        L2tpNote.Text = p.Count == 0 ? "✔ Windows is ready for L2TP/IPsec. If Psiphon still can't connect in that mode, your network blocks IPsec." : "Found: " + string.Join("; ", p) + ". Press Fix.";
        L2tpNote.Foreground = B(p.Count == 0 ? "GoodBrush" : "WarnBrush");
        L2tpUndoBtn.Visibility = PsiphonService.NatFixOn ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void L2tpFix_Click(object s, RoutedEventArgs e)
    {
        if (SkinDialog.Show(Window.GetWindow(this),
                "This will:\n• set the Windows VPN services Psiphon's L2TP/IPSec mode needs back to their default (Manual) if they were disabled, and start them;\n" +
                "• allow L2TP/IPsec VPNs from behind your home router (registry: PolicyAgent → AssumeUDPEncapsulationContextOnSendRule = 2, a setting Microsoft documents for this).\n\n" +
                "A restart is needed afterwards. \"Undo router setting\" removes it again.\n\nGo ahead?",
                "Fix L2TP/IPSec mode", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        L2tpFixBtn.IsEnabled = false;
        L2tpNote.Text = "Fixing…";
        L2tpNote.Text = await PsiphonService.FixL2tpAsync();
        L2tpNote.Foreground = B("TextBrush");
        L2tpFixBtn.IsEnabled = true;
        L2tpUndoBtn.Visibility = PsiphonService.NatFixOn ? Visibility.Visible : Visibility.Collapsed;
    }

    private void L2tpUndo_Click(object s, RoutedEventArgs e)
    {
        L2tpNote.Text = PsiphonService.UndoL2tpFix();
        L2tpUndoBtn.Visibility = Visibility.Collapsed;
    }

    private async void PsiStop_Click(object s, RoutedEventArgs e)
    {
        PsiNote.Text = "Closing Psiphon…";
        PsiNote.Text = await PsiphonService.StopAsync();
        await RefreshAll();
    }

    private async void PublicIp_Click(object s, RoutedEventArgs e)
    {
        IpNote.Text = "Asking api.ipify.org which address websites see…";
        IpNote.Text = $"Websites see you as {await VpnService.PublicIpAsync()}. With a VPN on, this should be the VPN's address, not your home one. (Checked only when you press the button; in \"Browsers & apps\" Tor mode this check itself doesn't go through Tor – use \"Check Tor is working\" instead.)";
    }

    private void Link_Click(object s, RoutedEventArgs e) { if (s is Button { Tag: string url }) VpnService.Shell(url); }

    // ---------- Tor ----------

    private void UpdateTor()
    {
        var st = TorService.State;
        bool hasTor = TorService.TorExe() != null;
        EngineState.Text = TorService.EngineText();
        TunState.Text = TorService.TunReady ? "Whole-PC parts ready (Wintun 0.14.1 + tun2socks 2.6.0)." : "Whole-PC mode needs two small extra parts (about 5 MB).";
        TunTip.Text = TorService.TunReady ? "" : "Wintun (virtual network adapter, by the WireGuard team) and tun2socks – about 5 MB in all, downloaded on first use and checked against fixed checksums.";
        GetTorBtn.Content = hasTor ? "Update Tor" : "Download Tor";
        GetTunBtn.Visibility = TorService.TunReady ? Visibility.Collapsed : Visibility.Visible;
        bool idle = st == TorState.Off;
        ConnectBtn.IsEnabled = idle;
        GetTorBtn.IsEnabled = GetTunBtn.IsEnabled = idle;
        ModeProxy.IsEnabled = ModePc.IsEnabled = BridgeBox.IsEnabled = CountryBox.IsEnabled = CustomBridges.IsEnabled = idle;
        StopBtn.IsEnabled = st is TorState.On or TorState.Starting;
        NewIdBtn.IsEnabled = CheckBtn.IsEnabled = st == TorState.On;
        Boot.Value = TorService.Percent;
        Boot.Visibility = st == TorState.Off && TorService.Percent == 0 ? Visibility.Collapsed : Visibility.Visible;
        TorStatus.Text = TorService.Status;
        TorStatus.Foreground = B(st == TorState.On ? "GoodBrush" : "TextBrush");
        ExitText.Text = TorService.ExitInfo;
        ExitText.Foreground = B(TorService.ExitInfo.StartsWith("✔") ? "GoodBrush" : "TextBrush");
        PortsBox.Visibility = st == TorState.On ? Visibility.Visible : Visibility.Collapsed;
        if (st == TorState.On)
            PortsText.Text = $"For apps with their own proxy setting (Telegram, qBittorrent, Discord…): SOCKS5 127.0.0.1:{TorService.SocksPort}  ·  HTTP CONNECT 127.0.0.1:{TorService.HttpPort}";
        if (ShowLog.IsChecked == true) LogBox.Text = TorService.RecentLog();
        TorPill.Content = st switch
        {
            TorState.On => PCOptimizer.Helpers.ListUi.Pill("\u25CF Connected" + (_exitCountryName.Length > 0 ? " · " + _exitCountryName : ""), PCOptimizer.Helpers.ListUi.Tone.Good, 12.5),
            TorState.Starting => PCOptimizer.Helpers.ListUi.Pill($"\u25CF Connecting… {TorService.Percent}%", PCOptimizer.Helpers.ListUi.Tone.Warn, 12.5),
            TorState.Stopping => PCOptimizer.Helpers.ListUi.Pill("\u25CF Stopping…", PCOptimizer.Helpers.ListUi.Tone.Warn, 12.5),
            _ => PCOptimizer.Helpers.ListUi.Pill("\u25CB Off", PCOptimizer.Helpers.ListUi.Tone.Neutral, 12.5),
        };
        UpdateTopPill();
    }

    // ---------- coloured state pills and the chosen mode ----------

    private bool _protected;
    private string _exitCountryName = "";

    /// <summary>Off (grey) / Connecting (amber) / Connected (green, with the exit country once known).</summary>
    private void UpdateTopPill()
    {
        if (StatePill == null) return;
        var st = TorService.State;
        StatePill.Content = _protected
            ? PCOptimizer.Helpers.ListUi.Pill("\u25CF Connected" + (_exitCountryName.Length > 0 ? " · " + _exitCountryName : ""), PCOptimizer.Helpers.ListUi.Tone.Good, 13)
            : st is TorState.Starting
                ? PCOptimizer.Helpers.ListUi.Pill("\u25CF Connecting…", PCOptimizer.Helpers.ListUi.Tone.Warn, 13)
                : PCOptimizer.Helpers.ListUi.Pill("\u25CB Off", PCOptimizer.Helpers.ListUi.Tone.Neutral, 13);
    }

    private void MarkModes()
    {
        PCOptimizer.Helpers.ListUi.MarkActive(ModeProxyCard, ModeProxy.IsChecked == true);
        PCOptimizer.Helpers.ListUi.MarkActive(ModePcCard, ModePc.IsChecked == true);
    }

    private void Option_Changed(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        S.TorMode = ModePc.IsChecked == true ? "pc" : "proxy";
        S.TorBridges = (BridgeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "none";
        S.TorCustomBridges = CustomBridges.Text;
        S.TorExitCountry = Countries[Math.Max(0, CountryBox.SelectedIndex)].code;
        S.Save();
        CustomPanel.Visibility = S.TorBridges == "custom" ? Visibility.Visible : Visibility.Collapsed;
        ShowBridgeHelp();
        MarkModes();
    }

    private static readonly Dictionary<string, (string title, string text)> BridgeInfo = new()
    {
        ["none"] = ("None – connect straight to Tor (fastest)",
            "Connects directly to public Tor relays. Best speed and the first thing to try. Your provider can see that you use Tor (not what you do). Doesn't work where Tor is blocked."),
        ["obfs4"] = ("obfs4 – disguised as random data",
            "Wraps Tor so it looks like meaningless random bytes, which simple blocking can't recognise. Nearly as fast as None. The built-in obfs4 bridges are public, so strict countries (China, Iran, Russia, Turkmenistan) may block them – then use Snowflake or your own bridges."),
        ["snowflake"] = ("Snowflake – through volunteers' browsers",
            "Your traffic goes first to a volunteer's browser over WebRTC (like a video call), then into Tor. The volunteers keep changing, so it's very hard to block and works in most censored places. Slower and can drop now and then; first connect can take 1–2 minutes."),
        ["meek"] = ("meek – disguised as visiting a big cloud website",
            "Looks like ordinary HTTPS to Microsoft's Azure cloud, which censors rarely dare to block. Works almost everywhere, but it's the slowest and the Tor Project pays for its bandwidth – use it only when the others fail."),
        ["custom"] = ("My own bridges – private, the hardest to block",
            "Private bridges aren't in any public list, so they're blocked least. Get them free from bridges.torproject.org, the Telegram bot @GetBridgesBot, or by email to bridges@torproject.org (from Gmail or Riseup). obfs4 and webtunnel lines both work; paste them one per line."),
    };

    private void ShowBridgeHelp()
    {
        var key = (BridgeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "none";
        var (title, text) = BridgeInfo.GetValueOrDefault(key, BridgeInfo["none"]);
        BridgeHelpTitle.Text = title;
        BridgeHelp.Text = text;
    }

    private void Log_Toggled(object s, RoutedEventArgs e)
    {
        LogBox.Visibility = ShowLog.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (ShowLog.IsChecked == true) { LogBox.Text = TorService.RecentLog(); LogBox.ScrollToEnd(); }
    }

    private Progress<string> StatusProgress() => new(m => TorStatus.Text = m);

    private async void GetTor_Click(object s, RoutedEventArgs e)
    {
        GetTorBtn.IsEnabled = ConnectBtn.IsEnabled = false;
        try { TorStatus.Text = await TorService.DownloadTorAsync(StatusProgress()); }
        catch (Exception ex) { TorStatus.Text = "Download failed: " + ex.Message; }
        finally { UpdateTorKeep(); }
    }

    private async void GetTun_Click(object s, RoutedEventArgs e)
    {
        GetTunBtn.IsEnabled = ConnectBtn.IsEnabled = false;
        try { TorStatus.Text = await TorService.DownloadTunAsync(StatusProgress()); }
        catch (Exception ex) { TorStatus.Text = "Download failed: " + ex.Message; }
        UpdateTorKeep();
    }

    private void UpdateTorKeep() { var t = TorStatus.Text; UpdateTor(); TorStatus.Text = t; }

    private async void Connect_Click(object s, RoutedEventArgs e)
    {
        Option_Changed(s, e);
        var w = Window.GetWindow(this);
        if (TorService.TorExe() == null)
        {
            if (SkinDialog.Show(w, "Tor isn't on this PC yet. Download the official Tor Expert Bundle (about 20 MB) from dist.torproject.org now? Its SHA-256 checksum is checked before it's used.",
                    "Tor", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            ConnectBtn.IsEnabled = false;
            try { TorStatus.Text = await TorService.DownloadTorAsync(StatusProgress()); }
            catch (Exception ex) { TorStatus.Text = "Download failed: " + ex.Message; UpdateTorKeep(); return; }
        }
        if (S.TorMode == "pc")
        {
            if (!TorService.TunReady)
            {
                if (SkinDialog.Show(w, "Whole-PC mode needs two small parts: Wintun (the virtual network adapter driver from the WireGuard team, wintun.net) and tun2socks (open source, GitHub). About 5 MB; both are checked against fixed SHA-256 checksums. Download them now?",
                        "Tor – whole PC", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                ConnectBtn.IsEnabled = false;
                try { TorStatus.Text = await TorService.DownloadTunAsync(StatusProgress()); }
                catch (Exception ex) { TorStatus.Text = "Download failed: " + ex.Message; UpdateTorKeep(); return; }
            }
            if (SkinDialog.Show(w,
                    "Whole-PC mode will, until you press Stop:\n\n" +
                    "• add a virtual network adapter \"" + TorService.TunName + "\" and route all internet traffic into it\n" +
                    "• point every network adapter's DNS at Tor (your current DNS settings are saved first)\n" +
                    "• block UDP (games, voice/video calls) – Tor can't carry it\n\n" +
                    "Everything is put back on Stop, when FusionDeck closes, or by its watchdog if it crashes. Continue?",
                    "Tor – whole PC", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
        }
        // if a stop is still finishing, starting waits for it – say so instead of looking stuck
        if (TorService.State != TorState.Off) TorStatus.Text = "Waiting for Tor to finish stopping…";
        try { await TorService.StartAsync(S.TorMode, StatusProgress()); }
        catch (OperationCanceledException) { UpdateTor(); return; }
        catch (Exception ex)
        {
            UpdateTor();
            TorStatus.Text = "Couldn't connect: " + ex.Message;
            TorStatus.Foreground = B("DangerFgBrush");
            return;
        }
        UpdateTor();
        await RefreshAll();
    }

    private async void Stop_Click(object s, RoutedEventArgs e)
    {
        StopBtn.IsEnabled = false;
        await TorService.StopAsync();
        UpdateTor();
        await RefreshAll();
    }

    private async void NewId_Click(object s, RoutedEventArgs e)
    {
        NewIdBtn.IsEnabled = false;
        TorStatus.Text = await TorService.NewIdentityAsync();
        await Task.Delay(1500);
        NewIdBtn.IsEnabled = TorService.State == TorState.On;
    }

    private async void Check_Click(object s, RoutedEventArgs e)
    {
        ExitText.Text = "Asking check.torproject.org through Tor…";
        ExitText.Text = await TorService.CheckExitAsync();
        ExitText.Foreground = B(ExitText.Text.StartsWith("✔") ? "GoodBrush" : "DangerFgBrush");
    }

    private void CopySocks_Click(object s, RoutedEventArgs e)
    {
        try { Clipboard.SetText($"127.0.0.1:{TorService.SocksPort}"); TorStatus.Text = $"Copied 127.0.0.1:{TorService.SocksPort} – in the app choose proxy type SOCKS5 and paste it."; } catch { }
    }

    // ---------- WireGuard ----------

    private async Task RefreshWg()
    {
        bool installed = WireGuardService.Exe != null;
        WgInstallBtn.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        WgOpenBtn.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        var list = await WireGuardService.TunnelsAsync();
        WgList.ItemsSource = list;
        WgList.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FillCountries(list);
        WgState.Text = !installed ? "WireGuard isn't installed – press Install WireGuard (official installer, signature checked)."
            : list.Count == 0 ? "No tunnels imported yet – import a .conf file from your VPN provider."
            : list.Any(t => t.Running) ? "🔒 Connected: " + string.Join(", ", list.Where(t => t.Running).Select(t => t.Name)) : "Not connected.";
        WgState.Foreground = B(list.Any(t => t.Running) ? "GoodBrush" : "TextBrush");
    }

    private WgTunnel? PickWg()
    {
        if (WgList.SelectedItem is WgTunnel t) return t;
        if (WgList.Items.Count == 1) return (WgTunnel)WgList.Items[0];
        WgNote.Text = "Pick a tunnel in the list first.";
        return null;
    }

    private async void WgInstall_Click(object s, RoutedEventArgs e)
    {
        WgInstallBtn.IsEnabled = false;
        try { WgNote.Text = await WireGuardService.InstallAsync(new Progress<string>(m => WgNote.Text = m)); }
        catch (Exception ex) { WgNote.Text = "Install failed: " + ex.Message; }
        WgInstallBtn.IsEnabled = true;
        await RefreshWgKeep();
    }

    private async void WgImport_Click(object s, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "WireGuard configs (*.conf, *.zip)|*.conf;*.zip|All files|*.*", Multiselect = true,
            Title = "Choose WireGuard .conf files (one per country) or a .zip of them",
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        WgNote.Text = "Importing…";
        WgNote.Text = await WireGuardService.ImportManyAsync(dlg.FileNames);
        await RefreshWgKeep();
    }

    // ---------- connect by country ----------

    private sealed record WgCountry(string Key, string Text, List<WgTunnel> Tunnels);

    private void FillCountries(List<WgTunnel> list)
    {
        var keep = (WgCountryBox.SelectedItem as WgCountry)?.Key;
        var groups = list
            .GroupBy(t => t.Country.Contains(" · ") && !t.Country.StartsWith("LAN") ? t.Country
                        : t.Country.StartsWith("nearest Cloudflare") ? "Cloudflare WARP (nearest location)" : "Unknown country")
            .OrderBy(g => g.Key.StartsWith("Unknown") || g.Key.StartsWith("Cloudflare") ? 1 : 0).ThenBy(g => g.Key.Contains(" · ") ? g.Key[(g.Key.IndexOf(" · ") + 3)..] : g.Key)
            .Select(g =>
            {
                string label = g.Key.Contains(" · ") ? $"{g.Key[(g.Key.IndexOf(" · ") + 3)..]} ({g.Key[..g.Key.IndexOf(" · ")]})" : g.Key;
                string count = g.Count() == 1 ? "1 server" : $"{g.Count()} servers";
                string on = g.Any(t => t.Running) ? "  🔒 connected" : "";
                return new WgCountry(g.Key, $"{label} – {count}{on}", g.ToList());
            }).ToList();
        WgCountryBox.ItemsSource = groups;
        WgCountryBox.SelectedItem = groups.FirstOrDefault(c => c.Key == keep) ?? groups.FirstOrDefault(c => c.Tunnels.Any(t => t.Running)) ?? groups.FirstOrDefault();
        WgCountryBox.IsEnabled = WgCountryBtn.IsEnabled = groups.Count > 0;
    }

    private async void WgCountry_Click(object s, RoutedEventArgs e)
    {
        if (WgCountryBox.SelectedItem is not WgCountry c) { WgNote.Text = "Import a config first – then its country appears here."; return; }
        if (WireGuardService.Exe == null) { WgNote.Text = "Install WireGuard first."; return; }
        WgCountryBtn.IsEnabled = false;
        try
        {
            var pick = c.Tunnels[0];
            if (c.Tunnels.Count > 1)
            {
                WgNote.Text = $"Finding the fastest of {c.Tunnels.Count} servers…";
                var pings = await Task.WhenAll(c.Tunnels.Select(async t => (t, ms: await WireGuardService.PingAsync(t.Endpoint))));
                pick = pings.Where(p => p.ms != null).OrderBy(p => p.ms).Select(p => p.t).FirstOrDefault() ?? pick;
            }
            WgNote.Text = $"Connecting {pick.Name}…";
            foreach (var other in (await WireGuardService.TunnelsAsync()).Where(x => x.Running && x.Name != pick.Name))
                await WireGuardService.DisconnectAsync(other.Name); // one tunnel at a time
            WgNote.Text = await WireGuardService.ConnectAsync(pick.Name);
        }
        finally { WgCountryBtn.IsEnabled = true; }
        await RefreshAllKeep();
    }

    private void WgCountryHelp_Click(object s, RoutedEventArgs e)
    {
        var r = SkinDialog.Show(Window.GetWindow(this),
            "A WireGuard config is made for one server, so you add countries by downloading a config for each one:\n\n" +
            "PROTON VPN – FREE PLAN (no card; free servers in a few countries; paid plans: all countries)\n" +
            "  1. Sign up free at account.protonvpn.com/signup, then sign in → Downloads → WireGuard configuration.\n" +
            "  2. Platform: Windows. Pick the country / server, press Create, then Download.\n" +
            "  3. Repeat for each country you want.\n\n" +
            "MULLVAD – PAID ONLY (€5/month, every country, no email needed)\n" +
            "  Account → WireGuard configuration → Generate key → choose \"All countries\" or one country → Download (a .zip).\n\n" +
            "IVPN – PAID ONLY\n" +
            "  Account → WireGuard → Generate key → choose the server → Download.\n\n" +
            "Then press \"Import .conf file…\" here and pick all the files (or the .zip) at once. Each country appears in \"Connect by country\".\n\n" +
            "Open Proton VPN's free sign-up page now?",
            "Add more countries", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (r == MessageBoxResult.Yes) VpnService.Shell("https://account.protonvpn.com/signup");
    }

    private async void WgConnect_Click(object s, RoutedEventArgs e)
    {
        if (PickWg() is not { } t) return;
        if (WireGuardService.Exe == null) { WgNote.Text = "Install WireGuard first."; return; }
        WgNote.Text = $"Connecting {t.Name}…";
        foreach (var other in (await WireGuardService.TunnelsAsync()).Where(x => x.Running && x.Name != t.Name))
            await WireGuardService.DisconnectAsync(other.Name); // one tunnel at a time
        WgNote.Text = await WireGuardService.ConnectAsync(t.Name);
        await RefreshAllKeep();
    }

    private async void WgDisconnect_Click(object s, RoutedEventArgs e)
    {
        if (PickWg() is not { } t) return;
        WgNote.Text = await WireGuardService.DisconnectAsync(t.Name);
        await RefreshAllKeep();
    }

    private async void WgRemove_Click(object s, RoutedEventArgs e)
    {
        if (PickWg() is not { } t) return;
        if (SkinDialog.Show(Window.GetWindow(this), $"Remove the tunnel \"{t.Name}\" from FusionDeck (and disconnect it)? You'd need the .conf file again to re-add it.",
                "WireGuard", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        WgNote.Text = await WireGuardService.RemoveAsync(t.Name);
        await RefreshAllKeep();
    }

    private void WgOpen_Click(object s, RoutedEventArgs e) { if (WireGuardService.Exe is { } p) VpnService.Shell(p); }

    private async Task RefreshWgKeep() { var n = WgNote.Text; await RefreshWg(); WgNote.Text = n; }
    private async Task RefreshAllKeep() { var a = WgNote.Text; var b = VpnNote.Text; await RefreshAll(); WgNote.Text = a; VpnNote.Text = b; }

    // ---------- Windows VPNs ----------

    private async Task RefreshWin()
    {
        var profiles = await VpnService.ProfilesAsync();
        VpnList.ItemsSource = profiles;
        VpnList.Visibility = profiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TorBrowserBtn.Content = VpnService.TorBrowserPath() != null ? "Open Tor Browser" : "Get Tor Browser";
        VpnNote.Text = profiles.Count == 0
            ? "No VPN connections are saved in Windows. VPN apps (Proton, NordVPN…) use their own app; their tunnel still shows at the top when it's on."
            : "Connect uses the sign-in saved in Windows.";
    }

    private void VpnSettings_Click(object s, RoutedEventArgs e) => VpnService.OpenSettings();

    private async void VpnConnect_Click(object s, RoutedEventArgs e)
    {
        if (VpnList.SelectedItem is not VpnProfile v) { VpnNote.Text = "Pick a VPN in the list first."; return; }
        VpnNote.Text = $"Connecting {v.Name}…";
        VpnNote.Text = await VpnService.ConnectAsync(v);
        await RefreshAllKeep();
    }

    private async void VpnDisconnect_Click(object s, RoutedEventArgs e)
    {
        if (VpnList.SelectedItem is not VpnProfile v) { VpnNote.Text = "Pick a VPN in the list first."; return; }
        VpnNote.Text = await VpnService.DisconnectAsync(v);
        await RefreshAllKeep();
    }

    private void TorBrowser_Click(object s, RoutedEventArgs e)
    {
        if (VpnService.TorBrowserPath() is { } p) VpnService.Shell(p);
        else VpnService.Shell("https://www.torproject.org/download/");
    }

    // ---------- speed test ----------

    private async void Speed_Click(object s, RoutedEventArgs e) => await RunSpeed(false);
    private async void SpeedTor_Click(object s, RoutedEventArgs e) => await RunSpeed(true);

    private async Task RunSpeed(bool tor)
    {
        if (tor && (TorService.State != TorState.On || TorService.Mode == "pc"))
        {
            SpeedNote.Text = TorService.State != TorState.On ? "Connect to Tor first (Browsers & apps mode)."
                : "In whole-PC mode everything already goes through Tor – use \"Test my connection\".";
            return;
        }
        SpeedBtn.IsEnabled = SpeedTorBtn.IsEnabled = false;
        SpPing.Text = SpDown.Text = SpUp.Text = SpJitter.Text = "…";
        try
        {
            var r = await SpeedTest.RunAsync(tor, new Progress<string>(m => SpeedNote.Text = m));
            SpPing.Text = $"{r.PingMs:0} ms";
            SpDown.Text = $"{r.DownMbps:0.0} Mbps";
            SpUp.Text = $"{r.UpMbps:0.0} Mbps";
            SpJitter.Text = $"{r.JitterMs:0} ms";
            SpeedNote.Text = $"Via {r.Via}. The test server saw you as {r.Ip} ({r.Location}). {SpeedTest.Verdict(r)}";
        }
        catch (Exception ex)
        {
            SpPing.Text = SpDown.Text = SpUp.Text = SpJitter.Text = "–";
            SpeedNote.Text = "Speed test failed: " + (ex is TaskCanceledException ? "the connection timed out." : ex.Message);
        }
        finally { SpeedBtn.IsEnabled = SpeedTorBtn.IsEnabled = true; }
    }

    // ---------- make a WireGuard config ----------

    private async void WgWarp_Click(object s, RoutedEventArgs e)
    {
        var w = Window.GetWindow(this);
        if (SkinDialog.Show(w,
                "Make a free WireGuard tunnel with Cloudflare WARP?\n\n" +
                "• FusionDeck makes a key pair on this PC and registers it with Cloudflare as an anonymous WARP device (no account, no email).\n" +
                "• You get a ready config: all traffic and DNS through the tunnel, MTU 1280, keep-alive 25 s.\n" +
                "• Good for: encryption on public Wi-Fi, hiding what you do from your provider, bypassing simple blocks.\n" +
                "• Not for: anonymity or changing country – sites see a Cloudflare address near you.\n\n" +
                "This uses the same registration as the open-source wgcf tool, not Cloudflare's own app.",
                "WireGuard – free config", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
        WgWarpBtn.IsEnabled = false;
        WgNote.Text = "Registering with Cloudflare…";
        try
        {
            var conf = await WgConfigMaker.WarpAsync();
            await SaveAndImportConf("Cloudflare-WARP", conf);
        }
        catch (Exception ex) { WgNote.Text = "Couldn't make the WARP config: " + ex.Message; }
        finally { WgWarpBtn.IsEnabled = true; }
    }

    private async void WgOwn_Click(object s, RoutedEventArgs e)
    {
        var w = Window.GetWindow(this);
        var endpoint = Windows.InputDialog.Ask(w, "Your WireGuard server",
            "Your server's internet address and port (e.g. myhome.duckdns.org:51820 or 203.0.113.5:51820):", Windows.InputDialog.Kind.Text);
        if (string.IsNullOrWhiteSpace(endpoint)) return;
        var own = WgConfigMaker.ForOwnServer(endpoint.Trim());
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = "wg0-server.conf", Filter = "WireGuard config (*.conf)|*.conf", Title = "Save the SERVER config (to copy onto your server)" };
        if (dlg.ShowDialog(w) != true) return;
        await System.IO.File.WriteAllTextAsync(dlg.FileName, own.ServerConf.Replace("\n", "\r\n"));
        await SaveAndImportConf("My-server", own.ClientConf);
        WgNote.Text += $"  Server config saved to {dlg.FileName} – copy it to the server (it contains the server's private key; delete it from this PC afterwards).";
    }

    private async Task SaveAndImportConf(string name, string conf)
    {
        if (WireGuardService.Exe == null)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { FileName = name + ".conf", Filter = "WireGuard config (*.conf)|*.conf", Title = "Save the WireGuard config" };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
            await System.IO.File.WriteAllTextAsync(dlg.FileName, conf.Replace("\n", "\r\n"));
            WgNote.Text = $"Config saved to {dlg.FileName}. Install WireGuard, then Import it.";
            return;
        }
        // written to FusionDeck's own folder (only you and admins can read it), imported, then the copy is deleted
        var tmp = System.IO.Path.Combine(WireGuardService.ConfDir, "new");
        System.IO.Directory.CreateDirectory(tmp);
        var path = System.IO.Path.Combine(tmp, name + ".conf");
        await System.IO.File.WriteAllTextAsync(path, conf.Replace("\n", "\r\n"));
        try { WgNote.Text = await WireGuardService.ImportAsync(path); }
        finally { try { System.IO.File.Delete(path); } catch { } }
        await RefreshWgKeep();
    }
}
