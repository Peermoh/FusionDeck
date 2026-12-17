using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>
/// "Block by default" mode, like simplewall: Windows Firewall's outgoing default is set to Block, every app you allow
/// gets an allow rule, and each blocked attempt is read from Windows' Security log (event 5157, "The Windows Filtering
/// Platform has blocked a connection") – so even an app that only tries for a split second is caught and asked about.
/// Everything is done with Windows' own firewall, so it keeps working while PC Optimizer is closed (new apps then stay
/// blocked until you open it). Turning it off puts Windows' normal "allow outgoing" back and removes our allow rules.
/// </summary>
public static class StrictFirewall
{
    // "Filtering Platform Connection" audit subcategory (GUID works on every Windows language)
    private const string AuditGuid = "{0CCE9226-69AE-11D9-BED3-505054503030}";
    private static EventLogWatcher? _watcher;
    private static readonly Dictionary<string, DateTime> RecentLog = new(StringComparer.OrdinalIgnoreCase);

    public static bool On => AppSettings.Current.FirewallStrict;

    /// <summary>Programs that must always be allowed or Windows' own networking stops (DHCP, DNS, updates, time…).</summary>
    private static IEnumerable<string> Essentials()
    {
        var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        yield return "System";
        foreach (var exe in new[] { "svchost.exe", "lsass.exe", "services.exe", "spoolsv.exe", "SearchHost.exe", "backgroundTaskHost.exe", "RuntimeBroker.exe", "taskhostw.exe", "wermgr.exe", "MoUsoCoreWorker.exe", "UsoClient.exe", "SIHClient.exe", "smartscreen.exe", "WWAHost.exe" })
        {
            var p = Path.Combine(sys, exe);
            if (File.Exists(p)) yield return p;
        }
        if (Environment.ProcessPath is { } me) yield return me;
        if (Directory.Exists(TorService.Root))
            foreach (var exe in Directory.EnumerateFiles(TorService.Root, "*.exe", SearchOption.AllDirectories)) yield return exe;
        var defender = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows Defender\Platform");
        if (Directory.Exists(defender))
            foreach (var exe in Directory.EnumerateFiles(defender, "MsMpEng.exe", SearchOption.AllDirectories)) yield return exe;
    }

    /// <summary>Turns strict mode on. Apps already allowed keep working; everything else is blocked and asks you.</summary>
    public static async Task<string> EnableAsync(IProgress<string>? progress = null)
    {
        var s = AppSettings.Current;
        string note = "";
        if (!s.StrictClassic)
        {
            // simplewall's way: our own filters in the Windows Filtering Platform + live "blocked" events
            var list = Essentials().Concat(s.NetApps.Where(a => a.Allowed && !a.TemporaryBlock).Select(a => a.Path))
                                   .Where(p => p == "System" || File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            progress?.Report($"Adding filters to the Windows Filtering Platform ({list.Count} allowed programs)…");
            var err = await Task.Run(() => WfpFirewall.EnableStrict(list));
            if (err == null)
            {
                foreach (var a in s.NetApps.Where(a => !a.Allowed || a.TemporaryBlock)) a.Allowed = false;
                s.StrictEngine = "wfp";
                s.FirewallStrict = true;
                s.Save();
                Start();
                ActivityLog.Add("App Firewall", $"Strict mode on – WFP filters ({list.Count} programs allowed)");
                NetworkGuard.RaiseChanged();
                return $"Strict mode is on (Windows Filtering Platform, like simplewall). {list.Count} programs are allowed; any other app that tries to go online is blocked at once and you get an Allow / Block popup straight away.";
            }
            ActivityLog.Add("App Firewall", "WFP strict mode failed: " + err + " – using Windows Firewall rules instead");
            await Task.Run(() => WfpFirewall.RemoveAll());
            note = $" (The Windows Filtering Platform method didn't work here – {err} – so Windows Firewall rules are used instead.)";
        }
        if (!await FirewallService.IsFirewallOnAsync()) return "Windows Firewall is turned off, so it can't block anything. Turn it on in Windows Security → Firewall first." + note;

        // 1. allow rules first, so nothing you use is cut off when the default flips
        var allow = Essentials().Concat(s.NetApps.Where(a => a.Allowed && !a.TemporaryBlock).Select(a => a.Path))
                                .Where(p => p == "System" || File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        int i = 0;
        foreach (var p in allow)
        {
            progress?.Report($"Adding allow rules… {++i}/{allow.Count}");
            await FirewallService.AllowAsync(p);
        }

        // 2. Windows must log blocked connections (event 5157) so we can ask you about them
        progress?.Report("Turning on Windows' blocked-connection log…");
        var get = await ProcessRunner.RunAsync("auditpol", $"/get /subcategory:{AuditGuid} /r");
        bool already = get.Output.Contains("Failure", StringComparison.OrdinalIgnoreCase);
        if (!already)
        {
            var set = await ProcessRunner.RunAsync("auditpol", $"/set /subcategory:{AuditGuid} /failure:enable");
            if (set.ExitCode != 0) return "Couldn't turn on Windows' blocked-connection log (auditpol): " + set.Output.Trim();
            s.StrictAuditByUs = true;
        }

        // 3. flip the default
        progress?.Report("Blocking everything else…");
        if (!await FirewallService.SetOutboundDefaultAsync(block: true)) return "Windows Firewall refused to change its outgoing default.";
        foreach (var a in s.NetApps.Where(a => !a.Allowed || a.TemporaryBlock)) { a.Allowed = false; }
        s.StrictEngine = "";
        s.FirewallStrict = true;
        s.Save();
        Start();
        ActivityLog.Add("App Firewall", $"Strict mode on ({allow.Count} programs allowed)");
        NetworkGuard.RaiseChanged();
        return $"Strict mode is on. {allow.Count} programs are allowed; any other app that tries to go online is blocked and you get an Allow / Block popup." + note;
    }

    public static async Task<string> DisableAsync(IProgress<string>? progress = null)
    {
        var s = AppSettings.Current;
        Stop();
        if (s.StrictEngine == "wfp")
        {
            progress?.Report("Removing PC Optimizer's filters from the Windows Filtering Platform…");
            var err = await Task.Run(() => WfpFirewall.RemoveAll());
            s.StrictEngine = "";
            s.FirewallStrict = false;
            foreach (var a in s.NetApps.Where(a => !a.Decided && !a.Allowed && !a.TemporaryBlock)) a.Allowed = true;
            s.Save();
            ActivityLog.Add("App Firewall", "Strict mode off" + (err != null ? " – " + err : ""));
            NetworkGuard.RaiseChanged();
            return err == null ? "Strict mode is off: apps can go online again unless you blocked them."
                               : "Strict mode is off, but " + err + ". Restarting the PC and turning strict mode on and off again usually clears it.";
        }
        progress?.Report("Putting Windows' normal setting back (allow outgoing)…");
        bool ok = await FirewallService.SetOutboundDefaultAsync(block: false);
        if (s.StrictAuditByUs)
        {
            await ProcessRunner.RunAsync("auditpol", $"/set /subcategory:{AuditGuid} /failure:disable");
            s.StrictAuditByUs = false;
        }
        progress?.Report("Removing PC Optimizer's allow rules…");
        await FirewallService.RemoveAllAllowRulesAsync();
        s.FirewallStrict = false;
        // undecided apps were only blocked by the default – they're online again (and asked about the normal way)
        foreach (var a in s.NetApps.Where(a => !a.Decided && !a.Allowed && !a.TemporaryBlock)) a.Allowed = true;
        s.Save();
        ActivityLog.Add("App Firewall", "Strict mode off");
        NetworkGuard.RaiseChanged();
        return ok ? "Strict mode is off: apps can go online again unless you blocked them." : "Couldn't change Windows Firewall's default – check it in Windows Security → Firewall → Advanced settings.";
    }

    /// <summary>Starts reading blocked connections from the Security log (call at start-up when strict mode is on).</summary>
    public static void Start()
    {
        if (!On) return;
        if (AppSettings.Current.StrictEngine == "wfp")
        {
            var allow = Essentials().Concat(AppSettings.Current.NetApps.Where(a => a.Allowed && !a.TemporaryBlock).Select(a => a.Path))
                                    .Where(p => p == "System" || File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _ = Task.Run(() =>
            {
                // re-check the filters (a program may have moved or been updated), then listen for blocked connections
                var err = WfpFirewall.EnableStrict(allow) ?? WfpFirewall.StartWatching(Blocked);
                if (err != null) ActivityLog.Add("App Firewall", "Strict mode (WFP): " + err);
            });
            return;
        }
        if (_watcher != null) return;
        try
        {
            var q = new EventLogQuery("Security", PathType.LogName, "*[System[(EventID=5157)]]");
            _watcher = new EventLogWatcher(q);
            _watcher.EventRecordWritten += (_, e) => { try { if (e.EventRecord != null) Handle(e.EventRecord); } catch { } finally { e.EventRecord?.Dispose(); } };
            _watcher.Enabled = true;
        }
        catch (Exception ex)
        {
            _watcher = null;
            ActivityLog.Add("App Firewall", "Couldn't read Windows' Security log: " + ex.Message);
        }
    }

    public static void Stop()
    {
        WfpFirewall.StopWatching();
        try { if (_watcher != null) { _watcher.Enabled = false; _watcher.Dispose(); } } catch { }
        _watcher = null;
    }

    private static void Handle(EventRecord r)
    {
        var p = r.Properties;
        if (p.Count < 8) return;
        string dir = p[2].Value?.ToString() ?? "";
        if (!dir.Contains("14593")) return; // outbound only (%%14593); inbound blocks are Windows' normal behaviour
        int proto = int.TryParse(p[7].Value?.ToString(), out var pr) ? pr : 0;
        Blocked(p[1].Value?.ToString() ?? "", $"{p[3].Value}:{p[4].Value}", p[5].Value?.ToString() ?? "", p[6].Value?.ToString() ?? "", proto);
    }

    /// <summary>A blocked outgoing connection (from WFP's live events or Windows' Security log): log it and ask you.</summary>
    private static void Blocked(string devicePath, string src, string dstIp, string dstPort, int proto)
    {
        var path = DosPath(devicePath);
        if (path.Length == 0) return;
        string country = IPAddress.TryParse(dstIp, out var ip) ? GeoIp.Describe(ip) : "";
        string svc = int.TryParse(dstPort, out var port) ? LiveConn.Known(port) : "";
        string dst = (dstIp.Contains(':') ? $"[{dstIp}]:{dstPort}" : $"{dstIp}:{dstPort}") + (proto == 17 ? " UDP" : proto == 6 ? "" : $" proto {proto}") + (svc.Length > 0 ? $" ({svc})" : "");

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(async () =>
        {
            var s = AppSettings.Current;
            var app = s.NetApps.FirstOrDefault(a => a.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            bool isWin = NetworkGuard.IsWindowsProgram(path);
            if (app == null)
            {
                app = new NetApp { Path = path, Name = Path.GetFileName(path), IsWindows = isWin, Allowed = false, Decided = false };
                s.NetApps.Add(app);
                s.Save();
            }
            app.LastDestination = dst + (country.Length > 0 ? $" · {country}" : "");

            // one log line per app + destination per minute (apps retry a lot)
            var key = path + "|" + dstIp + "|" + dstPort;
            bool log;
            lock (RecentLog)
            {
                log = !RecentLog.TryGetValue(key, out var t) || t < DateTime.Now.AddMinutes(-1);
                if (log) RecentLog[key] = DateTime.Now;
                if (RecentLog.Count > 5000) RecentLog.Clear();
            }

            if (app.Allowed && !app.TemporaryBlock)
            {
                // you allowed it but its rule is missing (deleted elsewhere) – put it back
                if (log) { await FirewallService.AllowAsync(path); ConnectionLog.AddConnection(app.Name, path, src, dst, country, "Was blocked by the default – allow rule put back"); }
                return;
            }
            if (isWin && s.StrictAllowWindows && !app.Decided)
            {
                // Windows' own program: allowed automatically (it'll succeed on its next try)
                if (await FirewallService.AllowAsync(path))
                {
                    app.Allowed = true; app.Decided = true; s.Save();
                    ConnectionLog.AddConnection(app.Name, path, src, dst, country, "Windows program – allowed automatically");
                    NetworkGuard.RaiseChanged();
                }
                return;
            }
            if (log) ConnectionLog.AddConnection(app.Name, path, src, dst, country, app.Decided ? "Blocked (your choice)" : "Blocked – waiting for your answer");
            if (!app.Decided && s.NetworkGuardEnabled) NetworkGuard.Ask(app);
        });
    }

    // ---------- \Device\HarddiskVolume3\… → C:\… ----------

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string device, StringBuilder target, int max);
    private static Dictionary<string, string>? _devices;

    private static string DosPath(string devicePath)
    {
        if (devicePath.Length == 0) return "";
        if (devicePath.Equals("System", StringComparison.OrdinalIgnoreCase)) return "System";
        if (devicePath.Length > 2 && devicePath[1] == ':') return devicePath;
        _devices ??= Drives();
        foreach (var (dev, letter) in _devices)
            if (devicePath.StartsWith(dev + "\\", StringComparison.OrdinalIgnoreCase))
            {
                var p = letter + devicePath[dev.Length..];
                return Proper(p);
            }
        _devices = null; // a drive may have been added – rebuild next time
        return "";
    }

    private static Dictionary<string, string> Drives()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var drive in Environment.GetLogicalDrives())
        {
            var letter = drive.TrimEnd('\\');
            var sb = new StringBuilder(512);
            if (QueryDosDevice(letter, sb, sb.Capacity) != 0) d[sb.ToString()] = letter;
        }
        return d;
    }

    /// <summary>The log gives lower-case paths; get the real spelling so the list looks right.</summary>
    private static string Proper(string path)
    {
        try
        {
            if (!File.Exists(path)) return path;
            var dir = new DirectoryInfo(Path.GetDirectoryName(path)!);
            var parts = new Stack<string>();
            var file = dir.GetFiles(Path.GetFileName(path)).FirstOrDefault()?.Name ?? Path.GetFileName(path);
            for (var cur = dir; cur.Parent != null; cur = cur.Parent)
                parts.Push(cur.Parent.GetDirectories(cur.Name).FirstOrDefault()?.Name ?? cur.Name);
            return Path.Combine(new[] { dir.Root.FullName.ToUpperInvariant() }.Concat(parts).Append(file).ToArray());
        }
        catch { return path; }
    }
}
