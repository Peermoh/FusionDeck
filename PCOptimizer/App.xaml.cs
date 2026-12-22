using System.Windows;
using System.Windows.Threading;
using PCOptimizer.Services;
using PCOptimizer.Windows;
using Forms = System.Windows.Forms;

namespace PCOptimizer;

public partial class App : Application
{
    public static App Instance => (App)Current;

    private Mutex? _singleInstance;
    private static string VersionMarker=>@"Local\PCOptimizer.Build."+BuildInfo.Version;
    private EventWaitHandle? _buildHandle;
    private EventWaitHandle? _showSignal;
    private Forms.NotifyIcon? _tray;
    private string? _balloonPage; // page to open when the current tray message is clicked
    private Forms.ToolStripMenuItem? _clickThroughItem;
    private MainWindow? _main;
    private GadgetWindow? _gadget;
    private HotkeyService? _hotkeys;
    private readonly Queue<NetApp> _askQueue = new();
    private bool _asking;
    private bool _exiting;

    /// <summary>Raised when the vault hotkey toggles the vault menu.</summary>
    public event Action? VaultMenuToggled;

    private static bool AnotherReleaseRunning()
    {
        try
        {
            if (!Mutex.TryOpenExisting(@"Local\PCOptimizer.SingleInstance", out var running)) return false;
            using (running)
            {
                if (!EventWaitHandle.TryOpenExisting(VersionMarker, out var current)) return true;
                current.Dispose();
                return false;
            }
        }
        catch (UnauthorizedAccessException) { return false; } // Let ShellMenu hand off to the elevated copy.
        catch (Exception) { return false; } // The version probe is advisory.
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        Helpers.AccessibleNames.Register();
        Helpers.ListUi.UseTooltipsAsHints();
        Helpers.Motion.Install(); // button press, smooth section opening (follows the Animation choice)
        // WPF animates at 60 frames a second by default; 30 looks the same for gauges and fans at half the work.
        try { System.Windows.Media.Animation.Timeline.DesiredFrameRateProperty.OverrideMetadata(typeof(System.Windows.Media.Animation.Timeline), new FrameworkPropertyMetadata { DefaultValue = 30 }); } catch { }
        // Fan watchdog: a tiny second process that gives the fans back to the BIOS if FusionDeck is killed.
        if (e.Args.Length == 2 && e.Args[0] == "--fan-watchdog" && int.TryParse(e.Args[1], out int parent))
        {
            DirectFan.RunWatchdog(parent);
            Shutdown();
            return;
        }

        // Network watchdog: puts proxy/DNS back if FusionDeck is killed while Tor is routing traffic.
        if (e.Args.Length == 2 && e.Args[0] == "--net-watchdog" && int.TryParse(e.Args[1], out int owner))
        {
            TorService.RunWatchdog(owner);
            Shutdown();
            return;
        }

        // Right-click menu: "--ctx action [path]"
        string? ctxAction = null, ctxPath = "";
        int ci = Array.FindIndex(e.Args, a => a.Equals("--ctx", StringComparison.OrdinalIgnoreCase));
        if (ci >= 0 && ci + 1 < e.Args.Length && ShellMenu.Actions.Contains(e.Args[ci + 1].ToLowerInvariant()))
        {
            ctxAction = e.Args[ci + 1].ToLowerInvariant();
            ctxPath = ci + 2 < e.Args.Length ? e.Args[ci + 2] : "";
        }
        bool restarting = e.Args.Contains("--restart", StringComparer.OrdinalIgnoreCase);
        bool tray = e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
        if(!tray && !restarting && ctxAction==null && AnotherReleaseRunning()){
            SkinDialog.Show($"Another release is still running. Exit FusionDeck from the system tray and reopen {Services.BuildInfo.Version}.","FusionDeck");
            Shutdown();return;
        }

        // Started without administrator rights (from the right-click menu, or a double-click): if FusionDeck is
        // already running, just hand the request to it – no Windows permission prompt. Otherwise start it with
        // administrator rights once (the usual prompt) and pass the same request along.
        if (!ShellMenu.IsElevated)
        {
            if (!restarting && ShellMenu.Send(ctxAction ?? (tray ? "ping" : "show"), ctxPath)) { Shutdown(); return; }
            try
            {
                var args = string.Join(" ", e.Args.Select(a => a.Length == 0 || a.Contains(' ') || a.Contains('"') ? "\"" + a.Replace("\"", "") + "\"" : a));
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = true, Verb = "runas" });
            }
            catch { } // "No" on the permission prompt
            Shutdown();
            return;
        }

        // One copy only: a second launch just brings the first one to the front.
        // "--restart" (after a theme change): wait for the old copy to close instead of handing over to it.
        _singleInstance = new Mutex(false, @"Local\PCOptimizer.SingleInstance");
        bool first;
        try { first = _singleInstance.WaitOne(restarting ? 20_000 : 0); }
        catch (AbandonedMutexException) { first = true; } // the old copy exited without releasing it: we own it now
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PCOptimizer.Show");
        if (!first)
        {
            if (ctxAction == null || !ShellMenu.Send(ctxAction, ctxPath)) { if (!tray) _showSignal.Set(); }
            Shutdown();
            return;
        }

        _buildHandle=new EventWaitHandle(false,EventResetMode.ManualReset,VersionMarker);
        // colours first – before any window or style is created
        try { SkinService.Apply(AppSettings.Current.Skin, AppSettings.Current.Theme, AppSettings.Current.Accent); } catch (Exception ex) { ActivityLog.Add("App", "Theme: " + ex.Message); }
        new Thread(() => { while (_showSignal.WaitOne()) Dispatcher.Invoke(ShowMainWindow); }) { IsBackground = true }.Start();

        DispatcherUnhandledException += OnUnhandled;
        Helpers.RowClick.Install(); // click anywhere on a row with a tick box to tick it
        Helpers.CompactText.Install();
        Helpers.TabDividers.Install(); // thin dividers between tabs
        base.OnStartup(e);
        // Calm when in the background: no moving background or spinning drawings while another app is in front.
        Activated += (_, _) => PCOptimizer.Helpers.Motion.AppActive = true;
        Deactivated += (_, _) => PCOptimizer.Helpers.Motion.AppActive = false;
        ActivityLog.Add("App", "FusionDeck started");
        // A curve trial that never reset (FusionDeck or Windows stopped mid-test): warn once and remember the offset.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
            if(CurveTrial.CheckUnfinished() is string unfinished)
                SkinDialog.Show(unfinished,"FusionDeck",MessageBoxButton.OK,MessageBoxImage.Warning);
            // Re-apply a kept CPU offset (or explain why not) after the window is up.
            _=Task.Run(CurveTrial.StartKept).ContinueWith(t=>{
                if(t.Result is string note)Dispatcher.Invoke(()=>SkinDialog.Show(note,"FusionDeck",MessageBoxButton.OK,MessageBoxImage.Information));
            });
        }));

        // Dashboard starts the scan on first open, including after a tray launch.
        _ = Controls.TrafficPanel.RemoveUploadCaps(); // Only the primary instance reaches this point.
        Reports.Start();
        Observations.Start(name=>_tray?.ShowBalloonTip(6000,"FusionDeck access watch",name,Forms.ToolTipIcon.Info));
        Impact.Start();
        Comfort.Start(msg=>_tray?.ShowBalloonTip(8000,"FusionDeck - Bag mode",msg,Forms.ToolTipIcon.Warning));
        if(AppSettings.Current.AutoFileReview||AppSettings.Current.FileReviewOnAC) DiskScans.Startup();
        try { Services.IdleFileReview.Start(); } catch { }
        try { Views.ToolkitView.RestoreExpired(); } catch { }
        DeviceTools.ConfigureIdle();
        LaunchProfiles.Start();
        CreateTray();
        _hotkeys = new HotkeyService();
        RegisterHotkeys();

        NetworkGuard.NewAppDetected += app => { _askQueue.Enqueue(app); _ = AskNext(); };
        AppFirewall.StartAll(); // monitoring, strict-mode log reader, program-change check (only when the App Firewall is on)

        // Fans: re-apply the saved ASUS mode/curves (the BIOS forgets custom curves on reboot), then watch temperature.
        DirectFan.Init();
        DirectFan.Stopped += msg => Dispatcher.Invoke(() => _tray?.ShowBalloonTip(6000, "FusionDeck – fans", msg, Forms.ToolTipIcon.Warning));
        _ = Task.Run(() => { try { if (AsusAcpi.Instance is { } a) FanSettings.ApplyAsus(a); } catch (Exception ex) { ActivityLog.Add("Fans", ex.Message); } });
        _ = Task.Run(async () =>
        {
            try { await CpuLimits.ReapplyAsync(); await GpuLimits.ReapplyAsync(); AsusControl.Start(); }
            catch (Exception ex) { ActivityLog.Add("Thermals", ex.Message); }
        });
        ThermalGuard.Notify += msg => _tray?.ShowBalloonTip(4000, "FusionDeck", msg, Forms.ToolTipIcon.Warning);
        ThermalGuard.Start();
        GadgetWindow.HotWarning += t => _tray?.ShowBalloonTip(5000, "FusionDeck – running hot",
            $"CPU is at {t:0} °C. Close heavy apps, check the vents aren't blocked, or switch to a cooler fan mode.", Forms.ToolTipIcon.Warning);

        StartupWatch.NewEntries += names =>
        {
            _balloonPage = "startup";
            _tray?.ShowBalloonTip(8000, "New app at startup",
                $"{string.Join(", ", names)} added itself to start with Windows. Click here to review it in Startup Apps.", Forms.ToolTipIcon.Info);
        };
        StartupWatch.Start();
        InsightEngine.Start();
        InsightWatch.Start();
        FanWake.Start();

        // Tor: put back anything a crash / power cut left behind, and warn loudly if Tor drops while in use
        _ = TorService.RecoverAsync();
        TorService.Lost += msg => Dispatcher.Invoke(() => _tray?.ShowBalloonTip(10000, "FusionDeck – Tor stopped", msg, Forms.ToolTipIcon.Warning));
        SessionEnding += (_, _) =>
        {
            TorService.StopForExit();
            // Windows is shutting down: don't leave the CPU slowed by the temperature guard.
            try { Task.Run(() => ThermalGuard.StopForExit()).Wait(TimeSpan.FromSeconds(5)); } catch { }
        };

        // Vault: delete lock / hidden attribute on its files, and automatic backups (they never need the password)
        VaultLock.Install();
        VaultBackup.Finished += t =>
        {
            if (t.LastOk) return;
            Dispatcher.BeginInvoke(() => _tray?.ShowBalloonTip(8000, "FusionDeck – vault backup failed", $"{t.Name}: {t.LastResult}", Forms.ToolTipIcon.Warning));
        };
        VaultBackup.StartAuto();

        // ASUS battery charge limit: set again at start-up and after sleep (some models forget it)
        BatteryLimit.Install();
        try { BrowserBridge.Start(); } catch (Exception ex) { ActivityLog.Add("Browser", ex.Message); }

        if (AppSettings.Current.GadgetVisible) SetGadgetVisible(true);
        if (AppSettings.Current.AutoStart) _ = AutoStart.EnableAsync(); // re-point the task if the exe was moved

        ComponentUpdates.UpdatesFound += due => Dispatcher.BeginInvoke(() =>
        {
            _balloonPage = "settings";
            _tray?.ShowBalloonTip(10000, "Updates available",
                string.Join(", ", due.Select(c => c.Name)) + " – click here to update (Settings → Updates).", Forms.ToolTipIcon.Info);
        });
        ComponentUpdates.StartAuto();
        ShellMenu.Listen(HandleCtx);
        try { ShellMenu.Refresh(); } catch { } // point the right-click menu at this exe (it may have moved)

        bool startHidden = tray || ctxAction != null;
        if (!startHidden) ShowMainWindow();
        if (AppSettings.LoadWarning is { } settingsWarning)
        {
            ActivityLog.Add("Settings", settingsWarning.Replace("\n", " "));
            SkinDialog.Show(settingsWarning, "FusionDeck – settings", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        if (ctxAction != null) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => HandleCtx(ctxAction, ctxPath));
    }

    // ---------- windows ----------

    Windows.SimpleWindow? _simple;
    /// <summary>The small settings panel (simple mode): no pages, no dashboard.</summary>
    public void ShowSimpleWindow()
    {
        if ((_simple == null || !_simple.IsVisible) && !AppLock.Unlock()) return;
        _main?.Hide();
        if (_simple == null)
        {
            _simple = new Windows.SimpleWindow();
            _simple.Closed += (_, _) =>
            {
                _simple = null;
                // Same rule as the full window: without "keep running in the tray", closing the last window exits.
                if (!_exiting && !AppSettings.Current.RunInBackground && _main is not { IsVisible: true }) ExitApp();
            };
        }
        _simple.Show();
        if (_simple.WindowState == WindowState.Minimized) _simple.WindowState = WindowState.Normal;
        _simple.Activate();
    }

    public void ShowMainWindow() => ShowMainWindow(false);
    public void ShowMainWindow(bool force)
    {
        if (!force && AppSettings.Current.SimpleStart) { ShowSimpleWindow(); return; }
        if ((_main == null || !_main.IsVisible) && !AppLock.Unlock()) return;
        if (_main == null)
        {
            _main = new MainWindow();
            _main.IsVisibleChanged += (_, _) => SyncGadgetRate();
            _main.StateChanged += (_, _) => SyncGadgetRate();
            _main.Closing += (_, ev) =>
            {
                if (_exiting || !AppSettings.Current.RunInBackground) return;
                ev.Cancel = true; // close button = keep running in the tray
                _main.Hide();
                if (AppLock.Enabled && AppSettings.Current.AppLockOnHide) AppLock.Locked = true;
                if (!AppSettings.Current.TrayHintShown)
                {
                    _tray?.ShowBalloonTip(4000, "FusionDeck is still running",
                        "It keeps watching network access in the tray. Right-click the tray icon → Exit to quit.", Forms.ToolTipIcon.Info);
                    AppSettings.Current.TrayHintShown = true;
                    AppSettings.Current.Save();
                }
            };
            _main.Closed += (_, _) => { _main = null; if (!AppSettings.Current.RunInBackground && !_exiting) ExitApp(); };
        }
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    private void SyncGadgetRate() => _gadget?.SetBackgroundMode(
        _main is not { IsVisible: true, WindowState: not WindowState.Minimized });

    public void SetGadgetVisible(bool visible)
    {
        if (visible)
        {
            _gadget ??= new GadgetWindow();
            SyncGadgetRate();
            _gadget.Show();
            _gadget.SetClickThrough(AppSettings.Current.GadgetClickThrough);
        }
        else _gadget?.Hide();
        AppSettings.Current.GadgetVisible = visible;
        AppSettings.Current.Save();
    }

    public bool GadgetVisible => _gadget?.IsVisible == true;

    /// <summary>Rebuilds the gadget (same place) after its skin changes – a window's skin is read when it's created.</summary>
    public void ReloadGadget()
    {
        if (_gadget == null) return;
        bool vis = _gadget.IsVisible;
        _gadget.Close();
        _gadget = null;
        if (vis) SetGadgetVisible(true);
    }

    /// <summary>Recreates the gadget at its default position.</summary>
    public void ResetGadget()
    {
        _gadget?.Close();
        _gadget = null;
        AppSettings.Current.GadgetLeft = AppSettings.Current.GadgetTop = -1;
        AppSettings.Current.GadgetClickThrough = false;
        SetGadgetVisible(true);
        if (_clickThroughItem != null) _clickThroughItem.Checked = false;
        ClickThroughChanged?.Invoke();
    }

    public void SetGadgetClickThrough(bool on)
    {
        AppSettings.Current.GadgetClickThrough = on;
        AppSettings.Current.Save();
        if (on && !GadgetVisible) SetGadgetVisible(true);
        _gadget?.SetClickThrough(on);
        if (_clickThroughItem != null) _clickThroughItem.Checked = on;
        ClickThroughChanged?.Invoke();
        if (on && !AppSettings.Current.ClickThroughHintShown)
        {
            _tray?.ShowBalloonTip(5000, "Gadget click-through is on",
                $"Clicks now pass through the gadget. Press {AppSettings.Current.HotkeyClickThrough} or right-click the tray icon to make it clickable again.", Forms.ToolTipIcon.Info);
            AppSettings.Current.ClickThroughHintShown = true;
            AppSettings.Current.Save();
        }
    }

    public event Action? ClickThroughChanged;

    // ---------- hotkeys ----------

    /// <summary>(Re)registers all hotkeys from settings. Returns problems, one per line (empty if fine).</summary>
    public string HotkeyProblems { get; private set; } = "";

    public string RegisterHotkeys()
    {
        if (_hotkeys == null) return "";
        _hotkeys.UnregisterAll();
        var s = AppSettings.Current;
        var errors = new[]
        {
            _hotkeys.Register(s.HotkeyGadget, () => SetGadgetVisible(!GadgetVisible)),
            _hotkeys.Register(s.HotkeyOpen, ShowMainWindow),
            _hotkeys.Register(s.HotkeyVault, ToggleVaultMenu),
            _hotkeys.Register(s.HotkeyClickThrough, () => SetGadgetClickThrough(!AppSettings.Current.GadgetClickThrough)),
        }.Where(x => x != null);
        var msg = string.Join("\n", errors);
        HotkeyProblems = msg;
        if (msg.Length > 0) ActivityLog.Add("Hotkeys", msg.Replace("\n", " "));
        return msg;
    }

    private void ToggleVaultMenu()
    {
        var s = AppSettings.Current;
        s.VaultMenuVisible = !s.VaultMenuVisible;
        s.Save();
        if (!s.VaultMenuVisible) VaultService.Lock(); // hiding always locks
        VaultMenuToggled?.Invoke();
        if (s.VaultMenuVisible) { ShowMainWindow(force: true); _main?.Navigate("vault"); }
    }

    // ---------- network popups (one at a time) ----------

    private async Task AskNext()
    {
        if (_asking) return;
        _asking = true;
        try
        {
            while (_askQueue.Count > 0)
            {
                var app = _askQueue.Dequeue();
                if (app.Decided || !AppSettings.Current.NetworkGuardEnabled || !AppSettings.Current.AppFirewallOn) continue;
                var w = new AskNetworkWindow(app);
                var closed = new TaskCompletionSource();
                w.Closed += (_, _) => closed.TrySetResult();
                w.Show();
                w.Activate();
                await closed.Task;
            }
        }
        finally { _asking = false; }
    }

    // ---------- tray ----------

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open FusionDeck", null, (_, _) => ShowMainWindow(force: true));
        menu.Items.Add("Simple panel", null, (_, _) => ShowSimpleWindow());
        menu.Items.Add("Bring gadget back from edge", null, (_, _) => { SetGadgetVisible(true); SetGadgetClickThrough(false); _gadget?.Expand(); });
        menu.Items.Add("Show / hide gadget", null, (_, _) => SetGadgetVisible(!GadgetVisible));
        _clickThroughItem = new Forms.ToolStripMenuItem("Gadget click-through") { Checked = AppSettings.Current.GadgetClickThrough };
        _clickThroughItem.Click += (_, _) => SetGadgetClickThrough(!AppSettings.Current.GadgetClickThrough);
        menu.Items.Add(_clickThroughItem);
        menu.Items.Add("Clear website address cache (DNS)", null, async (_, _) => { await NetworkService.FlushDnsAsync(); _tray?.ShowBalloonTip(2000, "FusionDeck", "DNS cache flushed.", Forms.ToolTipIcon.None); });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApp());

        System.Drawing.Icon icon;
        try {
            using var src=GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))!.Stream;
            using var full=new System.Drawing.Icon(src,32,32);
            icon=(System.Drawing.Icon)full.Clone();
        }
        catch { icon = System.Drawing.SystemIcons.Application; }

        _tray = new Forms.NotifyIcon { Icon = icon, Text = "FusionDeck", ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, ev) => { if (ev.Button == Forms.MouseButtons.Left) ShowMainWindow(); };
        _tray.BalloonTipClicked += (_, _) =>
        {
            ShowMainWindow(force: true);
            if (_balloonPage != null) _main?.Navigate(_balloonPage);
            _balloonPage = null;
        };
        _tray.BalloonTipClosed += (_, _) => _balloonPage = null;
    }

    /// <summary>Re-reads the gadget's look and rows from the settings.</summary>
    public void ApplyGadgetSettings() => _gadget?.ApplySettings();

    /// <summary>Starts a fresh copy (it waits for this one to close), then exits – used to apply a new theme.</summary>
    public void Restart()
    {
        if (_exiting) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--restart") { UseShellExecute = false });
        }
        catch (Exception ex) { SkinDialog.Show("Couldn't restart FusionDeck: " + ex.Message + "\nClose and open it yourself to see the new theme.", "FusionDeck"); return; }
        AppSettings.Current.Save();
        ExitApp();
    }

    public async void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        try{await CurveTrial.Restore(true).WaitAsync(TimeSpan.FromSeconds(4));}
        catch(Exception ex)
        {
            ActivityLog.Add("Curve reset",ex.Message);
            SkinDialog.Show("Curve reset unconfirmed. Restart Windows before any further CPU tuning.","FusionDeck",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        try { await CurveTrial.TargetAsync(CurveTrial.TargetAction.Restore,exit:true).WaitAsync(TimeSpan.FromSeconds(6)); }
        catch(Exception ex)
        {
            ActivityLog.Add("AMD temperature",ex.Message);
            if(CurveTrial.HasTarget) SkinDialog.Show("AMD target restoration unconfirmed. Restart Windows and recheck the target.","FusionDeck",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        DiskScans.StopAll();
        try { Services.IdleFileReview.Stop(); } catch { }
        Observations.Stop();
        InsightWatch.Stop();
        LaunchProfiles.Stop();
        try{await Comfort.Stop().WaitAsync(TimeSpan.FromSeconds(12));}
        catch(Exception ex){ActivityLog.Add("Quiet hours","Exit restore incomplete. "+ex.Message);}
        DeviceTools.RestoreLight();
        try
        {
            // Keep the WPF dispatcher responsive while the current QoS operation completes.
            await Task.WhenAll(Controls.TrafficPanel.StopLimits(), Controls.TrafficPanel.RemoveUploadCaps());
            await FocusSession.ExitAsync();
            if (FocusSession.Running) ActivityLog.Add("App focus", "Exit cleanup incomplete. " + FocusSession.Status);
        }
        catch (Exception ex) { ActivityLog.Add("App focus", "Exit cleanup failed. " + ex.Message); }
        try{await Task.Run(()=>CurveTrial.RevertKept(forget:false)).WaitAsync(TimeSpan.FromSeconds(4));}
        catch(Exception ex){ActivityLog.Add("CPU offset","Reset to 0 on exit unconfirmed. "+ex.Message);}
        try{await ThermalGuard.StopForExit().WaitAsync(TimeSpan.FromSeconds(6));}
        catch(Exception ex){ActivityLog.Add("Temperature guard","CPU limits not restored on exit. "+ex.Message);}
        DirectFan.Stop("FusionDeck closed");
        HardwareSensors.Stop();
        TorService.StopForExit();
        Reports.Stop();
        FpsMonitor.StopForExit();
        NetworkGuard.Stop();
        AppSettings.Current.Save();
        VaultService.Lock();
        _hotkeys?.Dispose();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        _main?.Close();
        _gadget?.Close();
        Shutdown();
    }

    static string? _lastError;
    static DateTime _lastErrorAt;
    static bool _errorShowing;
    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true; // keep the app alive
        var msg = e.Exception.Message;
        ActivityLog.Add("Error", $"{e.Exception.GetType().Name}: {msg} @ {e.Exception.TargetSite?.DeclaringType?.Name}.{e.Exception.TargetSite?.Name}");
        // A failure inside a repeating timer would otherwise stack a new pop-up every few seconds:
        // show each message once per 10 minutes, and never while one is already open.
        if (_errorShowing || (msg == _lastError && DateTime.Now - _lastErrorAt < TimeSpan.FromMinutes(10))) return;
        _lastError = msg; _lastErrorAt = DateTime.Now; _errorShowing = true;
        try { SkinDialog.Show(msg + "\n\nFusionDeck kept running. Details are in Reports → Activity log.", "FusionDeck – unexpected error", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { _errorShowing = false; }
    }
}
