namespace PCOptimizer.Services;

/// <summary>One page's "Reset to defaults": what it changes (shown before asking) and how.</summary>
public record ResetSection(string Key, string Title, Func<string[]> Describe, Func<Task<List<string>>> Run);

/// <summary>
/// Puts back the Windows / FusionDeck defaults for everything the app can change.
/// Never touches the vault, its recovery settings or the registered email.
/// </summary>
public static class ResetService
{
    private static AppSettings S => AppSettings.Current;
    private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");

    public static readonly ResetSection Performance = new("performance", "Performance",
        () => new[]
        {
            "Power plan → Balanced (the Windows default)",
            "Windows power mode → Balanced",
            $"Delete the \"{PerformanceService.OurPlanName}\" plan if FusionDeck created it",
            "Not changed: restore points (kept) and apps you ended (they just start again normally)",
        },
        async () =>
        {
            var r = new List<string>();
            var plans = await PerformanceService.GetPowerPlansAsync();
            var bal = plans.FirstOrDefault(p => p.Id == Balanced);
            if (bal != null) r.Add(await PerformanceService.SetActiveAsync(bal) ? "Power plan: Balanced" : "Power plan: Windows refused – see Activity Log");
            else r.Add("Power plan: Balanced plan not found");
            if (PerformanceService.GetPowerMode() != null) r.Add("Power mode: " + PerformanceService.SetPowerMode("Balanced").message);
            foreach (var ours in (await PerformanceService.GetPowerPlansAsync()).Where(p => p.Name == PerformanceService.OurPlanName))
                r.Add("FusionDeck plan: " + (await PerformanceService.RemoveOurPlanAsync(ours)).message);
            return r;
        });

    public static readonly ResetSection Fans = new("thermal", "Fans & Thermals",
        () => DeviceInfo.IsDell
            ? new[] { "Dell thermal mode → Optimized (the BIOS default)", "Overheat guard → off, threshold → 85 °C", "CPU speed limit and turbo → the power plan's own values", "GPU clock limit → none" }
            : new[] { "Stop any FusionDeck curve trial and request zero offset", "Kept CPU undervolt → off and forgotten (not re-applied at start)", "Restore any AMD CPU temperature target set this session", "CPU speed limit and turbo → the power plan's own values", "ASUS page: CPU power limits → the fan mode's own, Optimized GPU and auto refresh rate → off (GPU mode itself is not changed)", "GPU temperature target, dynamic boost and clock limit → laptop defaults", "ASUS fan mode → Balanced", "Direct fan control → stopped, fans back on automatic (BIOS)", "Fan control method → this model's default; custom curves cleared (the BIOS curves are used again)", "Overheat guard → off, threshold → 85 °C", "Not changed: \"Keep this ASUS driver\" (turn it off on the page if you want)" },
        async () =>
        {
            var r = new List<string>();
            if(CurveTrial.Pending)await CurveTrial.Restore();
            if(S.CurveKeptOffset!=0)
            {
                try{await Task.Run(()=>CurveTrial.RevertKept(forget:true));r.Add("Undervolt turned off and forgotten");}
                catch(Exception ex){r.Add("Undervolt reset unconfirmed: "+ex.Message);}
            }
            await CurveTrial.TargetAsync(CurveTrial.TargetAction.Restore);
            S.ThermalGuardEnabled = false; S.ThermalThreshold = 85;
            S.AsusSpl = S.AsusSppt = S.AsusFppt = 0; S.AsusGpuAuto = false; S.AsusRefreshAuto = false; // the mode reset below reloads the firmware's power limits
            if (S.CpuMaxMhz > 0 || S.CpuBoostOff || S.CpuLimitOriginal != "") r.Add(await CpuLimits.UndoAsync());
            if (S.GpuTempTarget > 0 || S.GpuDynamicBoost > 0 || S.GpuMaxClock > 0) r.Add(await GpuLimits.UndoAsync());
            if (AsusAcpi.Instance is { } a)
            {
                await Task.Run(() => DirectFan.Stop("reset to defaults"));
                S.AsusFanMethod = "";
                S.AsusCustomCurves = false; S.AsusCpuCurve = Array.Empty<int>(); S.AsusGpuCurve = Array.Empty<int>();
                await Task.Run(() => a.SetMode(AsusAcpi.ModeBalanced)); // setting a mode also restores that mode's BIOS curve
                S.AsusFanMode = -1;                                   // and stop re-applying anything at startup
                r.Add("ASUS: Balanced mode, BIOS fan curves");
            }
            if (DeviceInfo.IsDell && DellThermal.CctkPath != null)
            {
                var (ok, msg) = await DellThermal.SetModeAsync("Optimized", null);
                if (ok) S.DellThermalMode = "Optimized";
                r.Add("Dell: " + (ok ? "Optimized" : msg + " (if a BIOS password is set, choose Optimized on Fans & Thermals and enter it there)"));
            }
            S.Save();
            r.Add("Overheat guard off, threshold 85 °C");
            return r;
        });

    public static readonly ResetSection Network = new("network", "Network",
        () => new[] { "DNS servers → automatic (from your router / provider) on every active adapter" },
        async () => new List<string> { "DNS: " + (await NetworkService.ResetDnsToAutomaticAsync()).Trim() });

    public static readonly ResetSection Firewall = new("firewall", "App firewall",
        () => new[]
        {
            $"Remove every block rule FusionDeck added ({S.NetApps.Count(a => !a.Allowed)} app(s) blocked now, {S.RecommendedBlocked.Count} 'recommended to block' item(s)) – they can use the internet again",
            "Forget all Allow / Block answers – apps online right now are learned as allowed, new ones ask again",
            "Strict mode off (Windows' normal \"allow outgoing\" put back, FusionDeck's allow rules removed)",
            "Settings → App Firewall on, ask about new apps: on, hold until I answer: on, no answer in 2 min: keep blocked, ask when a program changes: on (same publisher OK), ask about new countries: off",
            "Not changed: the connection log, the country database",
        },
        async () =>
        {
            if (S.FirewallStrict) await StrictFirewall.DisableAsync();
            int rec = await RecommendedBlocks.UnblockAllAsync();
            int removed = 0;
            foreach (var app in S.NetApps.Where(a => !a.Allowed).ToList())
                if (await FirewallService.UnblockAsync(app.Path)) removed++;
            S.NetApps.Clear();
            S.NetworkBaselineDone = false;
            S.NetworkGuardEnabled = true; S.HoldNewApps = true; S.AskTimeoutSeconds = 120; S.NoAnswerAction = "block";
            S.AskIfProgramChanges = true; S.TrustSamePublisher = true; S.AskNewCountry = false; S.StrictBeforeOff = false;
            bool wasOff = !S.AppFirewallOn;
            S.AppFirewallOn = true;
            S.Save();
            if (wasOff) AppFirewall.StartAll();
            ActivityLog.Add("App Firewall", $"Reset: removed {removed} block rule(s), forgot all answers");
            return new List<string> { $"Removed {removed} block rule(s)", $"Removed {rec} 'recommended to block' rule(s)", "All app answers forgotten", "Firewall settings back to default" };
        });

    public static readonly ResetSection Startup = new("startup", "Startup apps",
        () => new[]
        {
            $"Turn back on the {S.StartupDisabledByUs.Count} startup app(s) / scheduled task(s) FusionDeck turned off",
            $"Put back the original start type of the {S.ServicesChangedByUs.Count} service(s) FusionDeck changed",
            "Apps that were already off before you used FusionDeck (or turned off in Task Manager) are left as they are",
        },
        async () =>
        {
            int svc = await AutoServices.RestoreAllAsync();
            var r = await Task.Run(() =>
        {
            var ids = S.StartupDisabledByUs.ToHashSet();
            int n = 0;
            foreach (var item in StartupManager.GetItems().Where(i => ids.Contains(StartupManager.Id(i)) && !i.IsEnabled))
            {
                try { StartupManager.SetEnabled(item, true); n++; } catch { }
            }
            S.StartupDisabledByUs.Clear(); S.Save();
            return new List<string> { $"Turned {n} startup app(s) back on" };
        });
            r.Add($"Put back {svc} service start type(s)");
            return r;
        });

    public static readonly ResetSection AppOptions = new("settings", "FusionDeck settings",
        () => new[]
        {
            "Gadget → shown, back in its default corner, click-through off, 90 % background, CPU/RAM/Temp/Net",
            "Hotkeys → Ctrl+Alt+G (gadget), Ctrl+Alt+O (open), Ctrl+Alt+Shift+V (vault menu), Ctrl+Alt+T (click-through)",
            "Keep running in the tray when closed → on;  Start with Windows → off;  Smart Scan when the app opens → on;  startup watch → on",
            "Not changed: the vault, its menu visibility, recovery settings and your registered email",
        },
        async () =>
        {
            var d = new AppSettings();
            S.HotkeyGadget = d.HotkeyGadget; S.HotkeyOpen = d.HotkeyOpen; S.HotkeyVault = d.HotkeyVault; S.HotkeyClickThrough = d.HotkeyClickThrough;
            S.RunInBackground = true;
            S.ScanOnOpen = true;
            S.WatchStartup = true;
            S.GadgetFixedTint = false; S.GadgetOpacity = 90; S.GadgetItems = new() { "cpu", "ram", "temp", "net" }; S.GadgetWidth = 250; S.GadgetCompact = false;
            var r = new List<string>();
            if (S.AutoStart || await AutoStart.IsEnabledAsync()) { await AutoStart.DisableAsync(); r.Add("Start with Windows: off"); }
            S.AutoStart = false;
            S.Save();
            var hk = App.Instance.RegisterHotkeys();
            r.Add(hk.Length == 0 ? "Hotkeys: defaults registered" : "Hotkeys: " + hk.Replace("\n", "; "));
            App.Instance.ResetGadget();
            r.Add("Gadget: default position, clickable");
            return r;
        });

    public static readonly ResetSection Privacy = new("privacy", "Privacy",
        () => new[]
        {
            "Privacy switches → back to what Windows had before FusionDeck changed them",
            "Not changed (can't be undone): history, cookies or files you already erased or shredded",
        },
        () => Task.FromResult(PrivacyService.ResetTweaks()));

    public static readonly ResetSection Tools = new("tools", "Disk & Tools",
        () => new[]
        {
            "Cancel a shutdown / restart scheduled by the timer",
            "Not changed: programs you uninstalled, files you moved to the Recycle Bin (restore them from there), drive optimization",
        },
        async () => new List<string> { "Shutdown timer: " + await ToolsService.CancelScheduleAsync() });

    /// <summary>Everything, in a safe order. Vault and email untouched.</summary>
    public static readonly ResetSection TorVpn = new("torvpn", "Tor & VPN",
        () => new[]
        {
            "Stop Tor if it's running, and put back the proxy setting / DNS / routes it changed",
            "Disconnect WireGuard tunnels started from FusionDeck (the imported tunnels stay in the list)",
            "Tor options → Browsers & apps, no bridges, any exit country",
            "Not changed: downloaded Tor / tunnel parts, VPNs saved in Windows",
        },
        async () =>
        {
            var r = new List<string>();
            if (TorService.State != TorState.Off) { await TorService.StopAsync(); r.Add("Tor stopped, connection put back"); }
            else if (S.NetBackup != null) { await TorService.RecoverAsync(); r.Add("Leftover proxy/DNS changes put back"); }
            else r.Add("Tor was off");
            var wg = await WireGuardService.DisconnectAllAsync();
            r.Add(wg.Count == 0 ? "No WireGuard tunnel was connected" : string.Join("; ", wg));
            S.TorMode = "proxy"; S.TorBridges = "none"; S.TorCustomBridges = ""; S.TorExitCountry = ""; S.Save();
            r.Add("Tor options back to defaults");
            return r;
        });

    // End focus first so its saved power mode cannot override the subsequent Performance reset.
    static readonly ResetSection Profiles = new("profiles","Automatic app profiles",
        () => ["Disable automatic launch profiles, keep all saved profiles and end the running App focus session. Stop device history and access alerts while keeping past records. Disable Bag mode, quiet hours, mood ring and impact sampling. Restore scheduled settings and keep comparison history."],
        async () => {
            LaunchProfiles.Disable();
            S.AccessAlerts=S.HistoryEnabled=false;Observations.Configure();
            S.BagEnabled=S.QuietEnabled=S.MoodRing=S.TrackImpact=false;
            Impact.Disable();S.Save();await Comfort.Sync();
            await FocusSession.Stop();
            return ["Automatic profiles disabled. "+FocusSession.Status];
        });
    static readonly ResetSection Uploads = new("uploads","Upload limits",
        () => ["Remove FusionDeck upload caps from the Windows ActiveStore."],
        async () => [await Controls.TrafficPanel.RemoveUploadCaps()
            ? "Upload limits removed." : "Upload cleanup incomplete. Check App bandwidth."]);
    static readonly ResetSection Downloads = new("downloads","Download limits",
        () => ["Stop all FusionDeck download limits."],
        async () => {
            return [await Controls.TrafficPanel.StopLimits() ? "Download limits stopped." : "Download limits still stopping."];
        });
    static readonly ResetSection Tweaks = new("tweaks","Windows tweaks",
        () => ["Restore Windows tweaks, app GPU preferences and PC-wide restrictions. Previous Storage Sense cleanup rules may resume."],
        () => {
            Controls.WindowsTweaks.RestoreAll();
            return Task.FromResult(new List<string>{"Windows tweaks restored from backup."});
        });
    public static readonly ResetSection[] All = { Profiles, Uploads, Downloads, Tweaks, Performance, Fans, Network, TorVpn, Firewall, Startup, Privacy, Tools, AppOptions };

    public static ResetSection? Get(string key) => All.FirstOrDefault(x => x.Key == key);
}
