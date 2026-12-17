using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace PCOptimizer.Services;

/// <summary>
/// Watches which programs use the network (Windows' TCP/UDP owner tables) and raises
/// <see cref="NewAppDetected"/> the first time a non-Windows program connects.
/// </summary>
public static class NetworkGuard
{
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("iphlpapi.dll")] private static extern uint SetTcpEntry(ref MIB_TCPROW row);

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW { public uint State, LocalAddr, LocalPort, RemoteAddr, RemotePort; }

    private const int AF_INET = 2, AF_INET6 = 23, TCP_TABLE_OWNER_PID_ALL = 5, UDP_TABLE_OWNER_PID = 1;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    /// <summary>Never blockable: blocking these breaks Windows networking itself.</summary>
    public static readonly HashSet<string> CriticalNames = new(StringComparer.OrdinalIgnoreCase)
        { "svchost.exe", "System", "lsass.exe", "services.exe", "wininit.exe", "spoolsv.exe", "dns.exe" };

    public static event Action<NetApp>? NewAppDetected;
    public static event Action? AppsChanged;

    private static DispatcherTimer? _timer;
    private static readonly HashSet<string> SeenThisSession = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<int, string?> PathCache = new();
    private static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

    public static void Start()
    {
        if (_timer != null) return;
        _ = LiftTemporaryBlocksAsync();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; // fast, so new apps are caught (and held) quickly
        _timer.Tick += async (_, _) => await TickAsync();
        _timer.Start();
        _ = TickAsync();
    }

    public static void Stop() { _timer?.Stop(); _timer = null; }

    private static bool _busy;
    private static async Task TickAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var s = AppSettings.Current;
            await Task.Run(LiveConnections.LogNew);
            if (s.FirewallStrict) return; // strict mode: blocked attempts come from Windows' log instead (StrictFirewall)
            var paths = await Task.Run(CurrentNetworkPrograms);
            bool changed = false;
            bool baseline = !s.NetworkBaselineDone;
            foreach (var path in paths)
            {
                if (string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) continue;
                if (path.StartsWith(TorService.Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue; // our own Tor / tunnel parts
                var known = s.NetApps.FirstOrDefault(a => a.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (known != null)
                {
                    // first network activity of this app since PC Optimizer started
                    if (SeenThisSession.Add(path))
                    {
                        ConnectionLog.Add(known, known.Allowed ? "Went online" : "Tried to use the network while blocked");
                        if (!known.Decided && !known.IsWindows && s.NetworkGuardEnabled)
                        {
                            if (known.Allowed && s.HoldNewApps) await HoldAsync(known);
                            NewAppDetected?.Invoke(known); // ask again
                        }
                    }
                    continue;
                }
                SeenThisSession.Add(path);
                bool isWin = IsWindowsProgram(path);
                // First run: everything already online is learned as allowed, so we don't flood you with popups.
                var app = new NetApp { Path = path, Name = Path.GetFileName(path), IsWindows = isWin, Allowed = true, Decided = isWin || baseline };
                s.NetApps.Add(app);
                ConnectionLog.Add(app, baseline ? "Already online when monitoring started – allowed" : isWin ? "Windows app went online – allowed" : "New app went online – asking you");
                changed = true;
                if (!app.Decided && s.NetworkGuardEnabled)
                {
                    if (s.HoldNewApps) await HoldAsync(app);
                    NewAppDetected?.Invoke(app);
                }
            }
            if (baseline) { s.NetworkBaselineDone = true; changed = true; ActivityLog.Add("App Firewall", $"Learned {s.NetApps.Count} apps already using the network"); }
            if (changed) { s.Save(); AppsChanged?.Invoke(); }
        }
        catch (Exception ex) { ActivityLog.Add("App Firewall", "Monitor error: " + ex.Message); }
        finally { _busy = false; }
    }

    public static bool IsWindowsProgram(string path) =>
        path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase) || path.Equals("System", StringComparison.OrdinalIgnoreCase);

    // ---------- connection tables ----------

    private static HashSet<string> CurrentNetworkPrograms()
    {
        var pids = new HashSet<int>();
        ReadTcp(AF_INET, 24, 20, rowOffsetState: 0, pids, remoteAddrOffset: 12, addrLen: 4);
        ReadTcp(AF_INET6, 56, 52, rowOffsetState: 48, pids, remoteAddrOffset: 24, addrLen: 16);
        ReadUdp(AF_INET, 12, 8, pids);
        ReadUdp(AF_INET6, 28, 24, pids);

        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pid in pids)
        {
            if (pid is 0 or 4) continue; // Idle / System kernel
            if (!PathCache.TryGetValue(pid, out var p)) { p = PathOf(pid); PathCache[pid] = p; }
            if (p != null) result.Add(p);
        }
        if (PathCache.Count > 4000) PathCache.Clear();
        return result;
    }

    private static IntPtr GetTable(Func<IntPtr, int, (uint rc, int size)> call)
    {
        var (_, size) = call(IntPtr.Zero, 0);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var buf = Marshal.AllocHGlobal(size);
            var (rc, newSize) = call(buf, size);
            if (rc == 0) return buf;
            Marshal.FreeHGlobal(buf);
            size = newSize + 4096;
        }
        return IntPtr.Zero;
    }

    /// <summary>TCP rows that are connecting or connected to a non-loopback remote address.</summary>
    private static void ReadTcp(int af, int rowSize, int pidOffset, int rowOffsetState, HashSet<int> pids, int remoteAddrOffset, int addrLen)
    {
        var buf = GetTable((b, s) => { int sz = s; var rc = GetExtendedTcpTable(b, ref sz, false, af, TCP_TABLE_OWNER_PID_ALL, 0); return (rc, sz); });
        if (buf == IntPtr.Zero) return;
        try
        {
            int n = Marshal.ReadInt32(buf);
            for (int i = 0; i < n; i++)
            {
                var row = buf + 4 + i * rowSize;
                int state = Marshal.ReadInt32(row + rowOffsetState);
                if (state is not (3 or 5)) continue; // SYN_SENT or ESTABLISHED
                var addr = new byte[addrLen];
                Marshal.Copy(row + remoteAddrOffset, addr, 0, addrLen);
                if (IsLocal(addr)) continue;
                pids.Add(Marshal.ReadInt32(row + pidOffset));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static void ReadUdp(int af, int rowSize, int pidOffset, HashSet<int> pids)
    {
        var buf = GetTable((b, s) => { int sz = s; var rc = GetExtendedUdpTable(b, ref sz, false, af, UDP_TABLE_OWNER_PID, 0); return (rc, sz); });
        if (buf == IntPtr.Zero) return;
        try
        {
            int n = Marshal.ReadInt32(buf);
            for (int i = 0; i < n; i++)
            {
                var row = buf + 4 + i * rowSize;
                var addr = new byte[af == AF_INET ? 4 : 16];
                Marshal.Copy(row, addr, 0, addr.Length);
                if (addr.Length == 4 && addr[0] == 127) continue;             // bound to loopback only
                if (addr.Length == 16 && addr.Take(15).All(b => b == 0) && addr[15] == 1) continue;
                pids.Add(Marshal.ReadInt32(row + pidOffset));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static bool IsLocal(byte[] a) =>
        a.All(b => b == 0) ||
        (a.Length == 4 && a[0] == 127) ||
        (a.Length == 16 && a.Take(15).All(b => b == 0) && a[15] == 1);

    public static string? ExeOf(int pid) => PathOf(pid);

    private static string? PathOf(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    // ---------- holding new apps while you decide ----------

    /// <summary>True while an app is blocked only because it's waiting for your answer.</summary>
    public static bool IsHeld(NetApp app) => !app.Decided && !app.Allowed && (app.TemporaryBlock || AppSettings.Current.FirewallStrict);

    private static readonly HashSet<string> Asked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Strict mode: a blocked attempt by an app you haven't decided on – show the popup (once per app until answered).</summary>
    internal static void Ask(NetApp app)
    {
        lock (Asked) if (!Asked.Add(app.Path)) return;
        NewAppDetected?.Invoke(app);
    }

    internal static void Answered(NetApp app) { lock (Asked) Asked.Remove(app.Path); }

    internal static void RaiseChanged() => AppsChanged?.Invoke();

    /// <summary>Shows the Allow / Block popup again for an app you'd already decided about (it changed).</summary>
    public static void AskAgain(NetApp app)
    {
        var s = AppSettings.Current;
        if (s.AppFirewallOn && s.NetworkGuardEnabled) NewAppDetected?.Invoke(app);
    }

    /// <summary>Blocks an app until you answer its popup (lifted at restart, then asked again).</summary>
    public static async Task BlockUntilAnsweredAsync(NetApp app)
    {
        if (CriticalNames.Contains(app.Name)) { app.Decided = false; return; }
        if (await SetAllowedAsync(app, false, log: false)) { app.Decided = false; app.TemporaryBlock = true; }
        else app.Decided = false;
    }

    /// <summary>Blocks the app straight away (and cuts its open connections) until you answer.
    /// Uses the "until restart" kind of block, so it can never stay blocked forever by accident.</summary>
    private static async Task HoldAsync(NetApp app)
    {
        if (CriticalNames.Contains(app.Name) || app.IsWindows) return;
        if (AppSettings.Current.FirewallStrict) return; // strict mode already blocks it
        if (!await FirewallService.BlockAsync(app.Path)) { ConnectionLog.Add(app, "Couldn't hold it – Windows Firewall refused the rule"); return; }
        app.Allowed = false; app.TemporaryBlock = true; app.Decided = false;
        int cut = CloseConnections(app.Path);
        AppSettings.Current.Save();
        ConnectionLog.Add(app, "Blocked until you answer" + (cut > 0 ? $" ({cut} open connection(s) closed)" : ""));
        AppsChanged?.Invoke();
    }

    /// <summary>The popup wasn't answered in time: apply the "if I don't answer" setting.</summary>
    public static async Task NoAnswerAsync(NetApp app)
    {
        if (app.Decided) return;
        if (AppSettings.Current.NoAnswerAction == "allow")
        {
            await SetAllowedAsync(app, true, log: false);
            app.Decided = false; AppSettings.Current.Save();
            ConnectionLog.Add(app, "No answer – allowed for now (your setting); asked again next time");
        }
        else if (IsHeld(app))
            ConnectionLog.Add(app, "No answer – stays blocked until PC Optimizer restarts, then you're asked again");
        else
            ConnectionLog.Add(app, "No answer – left allowed (hold is off); asked again next time");
        AppsChanged?.Invoke();
    }

    /// <summary>Closes the app's open IPv4 TCP connections (a new firewall rule only stops new ones).
    /// IPv6 connections can't be closed this way; the firewall rule still stops new ones.</summary>
    public static int CloseConnections(string path)
    {
        int closed = 0;
        var buf = GetTable((b, s) => { int sz = s; var rc = GetExtendedTcpTable(b, ref sz, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0); return (rc, sz); });
        if (buf == IntPtr.Zero) return 0;
        try
        {
            int n = Marshal.ReadInt32(buf);
            for (int i = 0; i < n; i++)
            {
                var row = buf + 4 + i * 24;
                int state = Marshal.ReadInt32(row);
                if (state is 1 or 2) continue; // CLOSED / LISTEN
                int pid = Marshal.ReadInt32(row + 20);
                if (pid is 0 or 4 || !string.Equals(PathOf(pid), path, StringComparison.OrdinalIgnoreCase)) continue;
                var r = new MIB_TCPROW
                {
                    State = 12, // MIB_TCP_STATE_DELETE_TCB: reset the connection
                    LocalAddr = (uint)Marshal.ReadInt32(row + 4), LocalPort = (uint)Marshal.ReadInt32(row + 8),
                    RemoteAddr = (uint)Marshal.ReadInt32(row + 12), RemotePort = (uint)Marshal.ReadInt32(row + 16),
                };
                if (SetTcpEntry(ref r) == 0) closed++;
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return closed;
    }

    // ---------- decisions ----------

    /// <summary>"Block" without "remember my choice" lasts until PC Optimizer restarts.</summary>
    private static async Task LiftTemporaryBlocksAsync()
    {
        foreach (var app in AppSettings.Current.NetApps.Where(a => a.TemporaryBlock).ToList())
        {
            await FirewallService.UnblockAsync(app.Path);
            app.TemporaryBlock = false; app.Allowed = !AppSettings.Current.FirewallStrict; app.Decided = false;
            ConnectionLog.Add(app, "Temporary block lifted (will ask again)");
        }
        AppSettings.Current.Save();
        AppsChanged?.Invoke();
    }

    /// <summary>Popup answer. remember=false: decision lasts only until PC Optimizer restarts.</summary>
    public static async Task<bool> DecideAsync(NetApp app, bool allow, bool remember)
    {
        bool ok = await SetAllowedAsync(app, allow, log: false);
        Answered(app);
        if (!ok) return false;
        Trusted(app, allow);
        app.Decided = remember;
        app.TemporaryBlock = !allow && !remember;
        AppSettings.Current.Save();
        ConnectionLog.Add(app, (allow ? "Allowed" : "Blocked") + (remember ? " (remembered)" : allow ? " (this time only)" : " (until restart)"));
        AppsChanged?.Invoke();
        return true;
    }

    public static async Task<bool> SetAllowedAsync(NetApp app, bool allowed)
    {
        bool ok = await SetAllowedAsync(app, allowed, log: true);
        if (ok) Trusted(app, allowed);
        return ok;
    }

    /// <summary>You answered: the reason for asking is done, and an allowed program as it is now becomes the one you trust.
    /// (A popup that times out with "allow this time" doesn't count – the change is asked about again.)</summary>
    private static void Trusted(NetApp app, bool allowed)
    {
        app.AskReason = "";
        if (allowed) AppChangeWatch.Remember(app);
        AppSettings.Current.Save();
    }

    private static async Task<bool> SetAllowedAsync(NetApp app, bool allowed, bool log)
    {
        if (!allowed && CriticalNames.Contains(app.Name))
        {
            SkinDialog.Show($"{app.Name} is a core Windows networking component. Blocking it would cut off the internet for everything, so it is protected.",
                "App Firewall", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        bool ok = true;
        bool strict = AppSettings.Current.FirewallStrict;
        if (allowed)
        {
            await FirewallService.UnblockAsync(app.Path); // "no rule found" is fine
            if (strict) ok = await FirewallService.AllowAsync(app.Path);
        }
        else
        {
            if (strict) await FirewallService.DisallowAsync(app.Path);
            ok = await FirewallService.BlockAsync(app.Path);
            if (ok) CloseConnections(app.Path);
        }
        if (ok)
        {
            app.Allowed = allowed;
            app.Decided = true;
            app.TemporaryBlock = false;
            AppSettings.Current.Save();
            if (log) ConnectionLog.Add(app, allowed ? "Allowed (changed in App Firewall)" : "Blocked (changed in App Firewall)");
            if (allowed) ActivityLog.Add("App Firewall", $"Allowed {app.Path}");
            AppsChanged?.Invoke();
        }
        return ok;
    }
}
