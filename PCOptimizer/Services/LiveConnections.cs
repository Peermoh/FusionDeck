using System.Net;
using System.Runtime.InteropServices;

namespace PCOptimizer.Services;

/// <summary>One network connection right now: which program, from where to where, and the destination's country.</summary>
public record LiveConn(int Pid, string Path, string Proto, IPAddress Local, int LocalPort, IPAddress Remote, int RemotePort, string State)
{
    public string App => Path.Length > 0 ? System.IO.Path.GetFileName(Path) : (Pid == 4 ? "System" : $"PID {Pid}");
    public string Source => Ep(Local, LocalPort);
    public string Destination => RemotePort == 0 && Remote.Equals(IPAddress.Any) ? "(listening / any)" : Ep(Remote, RemotePort);
    public string Country => GeoIp.Describe(Remote);
    public string Service => Known(RemotePort);
    public string Line => $"{Proto} {Source} → {Destination}" + (Service.Length > 0 ? $" ({Service})" : "") + $" · {State}";

    public static string Ep(IPAddress a, int port) => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{a}]:{port}" : $"{a}:{port}";

    public static string Known(int port) => port switch
    {
        20 or 21 => "FTP", 22 => "SSH", 25 or 465 or 587 => "mail (SMTP)", 53 => "DNS", 80 => "web (HTTP)", 110 or 995 => "mail (POP3)",
        123 => "time (NTP)", 143 or 993 => "mail (IMAP)", 443 => "web (HTTPS)", 853 => "DNS-over-TLS", 3389 => "Remote Desktop",
        3478 or 3479 or 19302 => "voice/video (STUN)", 5222 or 5223 => "chat/push", 5228 => "Google push", 1194 => "OpenVPN",
        51820 => "WireGuard", 9001 or 9030 => "Tor", 8080 => "web (alt)", _ => "",
    };
}

public static class LiveConnections
{
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

    private const int AF_INET = 2, AF_INET6 = 23, TCP_TABLE_OWNER_PID_ALL = 5, UDP_TABLE_OWNER_PID = 1;
    private static readonly string[] States = { "", "closed", "listening", "connecting", "connecting", "connected", "closing", "closing", "closing", "closing", "closing", "waiting (TIME_WAIT)", "deleted" };
    private static readonly Dictionary<int, string> PathCache = new();

    /// <summary>All TCP connections (not plain listeners) plus UDP sockets, with the owning program.</summary>
    public static List<LiveConn> Snapshot(bool includeUdp = true)
    {
        var list = new List<LiveConn>();
        Tcp(AF_INET, list); Tcp(AF_INET6, list);
        if (includeUdp) { Udp(AF_INET, list); Udp(AF_INET6, list); }
        if (PathCache.Count > 4000) PathCache.Clear();
        return list;
    }

    private static string PathOf(int pid)
    {
        if (pid is 0 or 4) return "";
        lock (PathCache)
        {
            if (!PathCache.TryGetValue(pid, out var p)) PathCache[pid] = p = NetworkGuard.ExeOf(pid) ?? "";
            return p;
        }
    }

    private static int Port(IntPtr p) { var b0 = Marshal.ReadByte(p); var b1 = Marshal.ReadByte(p + 1); return b0 << 8 | b1; }

    private static IPAddress Addr(IntPtr p, int len)
    {
        var b = new byte[len];
        Marshal.Copy(p, b, 0, len);
        return new IPAddress(b);
    }

    private static IntPtr Table(bool tcp, int af)
    {
        int size = 0;
        for (int tries = 0; tries < 5; tries++)
        {
            var buf = size > 0 ? Marshal.AllocHGlobal(size) : IntPtr.Zero;
            int s = size;
            uint rc = tcp ? GetExtendedTcpTable(buf, ref s, false, af, TCP_TABLE_OWNER_PID_ALL, 0)
                          : GetExtendedUdpTable(buf, ref s, false, af, UDP_TABLE_OWNER_PID, 0);
            if (rc == 0 && buf != IntPtr.Zero) return buf;
            if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
            size = s + 4096;
        }
        return IntPtr.Zero;
    }

    private static void Tcp(int af, List<LiveConn> list)
    {
        var buf = Table(true, af);
        if (buf == IntPtr.Zero) return;
        try
        {
            int n = Marshal.ReadInt32(buf);
            bool v4 = af == AF_INET;
            int rowSize = v4 ? 24 : 56;
            for (int i = 0; i < n; i++)
            {
                var r = buf + 4 + i * rowSize;
                int state = Marshal.ReadInt32(r + (v4 ? 0 : 48));
                if (state == 2) continue; // listening sockets aren't connections
                var local = v4 ? Addr(r + 4, 4) : Addr(r, 16);
                int lport = Port(r + (v4 ? 8 : 20));
                var remote = v4 ? Addr(r + 12, 4) : Addr(r + 24, 16);
                int rport = Port(r + (v4 ? 16 : 44));
                int pid = Marshal.ReadInt32(r + (v4 ? 20 : 52));
                list.Add(new LiveConn(pid, PathOf(pid), "TCP", local, lport, remote, rport, state < States.Length ? States[state] : state.ToString()));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static void Udp(int af, List<LiveConn> list)
    {
        var buf = Table(false, af);
        if (buf == IntPtr.Zero) return;
        try
        {
            int n = Marshal.ReadInt32(buf);
            bool v4 = af == AF_INET;
            int rowSize = v4 ? 12 : 28;
            for (int i = 0; i < n; i++)
            {
                var r = buf + 4 + i * rowSize;
                var local = v4 ? Addr(r, 4) : Addr(r, 16);
                int lport = Port(r + (v4 ? 4 : 20));
                int pid = Marshal.ReadInt32(r + (v4 ? 8 : 24));
                list.Add(new LiveConn(pid, PathOf(pid), "UDP", local, lport, v4 ? IPAddress.Any : IPAddress.IPv6Any, 0, "open (UDP has no fixed destination)"));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    // ---------- connection log: every new destination an app talks to ----------

    private static readonly Dictionary<string, DateTime> Logged = new();

    /// <summary>Called every second by the firewall monitor: logs each new (app, destination) once per 10 minutes.</summary>
    public static void LogNew()
    {
        var st = AppSettings.Current;
        if (!st.LogDestinations && !st.AskNewCountry) return;
        List<LiveConn> now;
        try { now = Snapshot(includeUdp: false); } catch { return; }
        var cutoff = DateTime.Now.AddMinutes(-10);
        foreach (var c in now)
        {
            if (c.State is not ("connected" or "connecting")) continue;
            if (IPAddress.IsLoopback(c.Remote) || c.Remote.Equals(IPAddress.Any) || c.Remote.Equals(IPAddress.IPv6Any)) continue;
            var key = $"{c.Path}|{c.Remote}|{c.RemotePort}";
            lock (Logged)
            {
                if (Logged.TryGetValue(key, out var t) && t > cutoff) continue;
                Logged[key] = DateTime.Now;
                if (Logged.Count > 20000) foreach (var k in Logged.Where(x => x.Value < cutoff).Select(x => x.Key).ToList()) Logged.Remove(k);
            }
            if (st.AskNewCountry) AppChangeWatch.SeenCountry(c.Path, GeoIp.Code(c.Remote), c.Destination + (c.Service.Length > 0 ? $" ({c.Service})" : "") + " · " + c.Country);
            if (!st.LogDestinations) continue;
            ConnectionLog.AddConnection(c.App, c.Path, c.Source, c.Destination + (c.Service.Length > 0 ? $" ({c.Service})" : ""), c.Country,
                c.State == "connected" ? "Connected" : "Connecting");
        }
    }
}
