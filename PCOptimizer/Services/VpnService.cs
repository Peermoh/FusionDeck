using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

public record VpnProfile(string Name, string Status, string Server, bool AllUsers)
{
    public bool Connected => Status.Equals("Connected", StringComparison.OrdinalIgnoreCase);
    public string Text => $"{Name}  ·  {Status}  ·  {Server}" + (AllUsers ? "  ·  all users" : "");
}

/// <summary>
/// Windows' own VPN connections (rasdial), detection of active tunnels, and the public-IP check.
/// Tor is in <see cref="TorService"/>, WireGuard in <see cref="WireGuardService"/>.
/// </summary>
public static class VpnService
{
    private static readonly string[] VpnWords = { "wireguard", "openvpn", "tap-windows", "wintun", "vpn", "nordlynx", "mullvad", "proton", "warp", "tailscale", "zerotier", "fortinet", "cisco anyconnect", "globalprotect", "pangp" };
    private static readonly string[] NotVpn = { "teredo", "isatap", "6to4", "ip-https", "loopback" };

    /// <summary>Network adapters that look like an active VPN tunnel right now.</summary>
    public static List<string> ActiveTunnels()
    {
        var list = new List<string>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up) continue;
            var d = (n.Description + " " + n.Name).ToLowerInvariant();
            if (NotVpn.Any(d.Contains)) continue;
            if (n.NetworkInterfaceType == NetworkInterfaceType.Ppp || VpnWords.Any(d.Contains))
                list.Add($"{n.Name} ({n.Description})");
        }
        return list;
    }

    public static async Task<List<VpnProfile>> ProfilesAsync()
    {
        const string ps =
            "Get-VpnConnection -ErrorAction SilentlyContinue | % { \"U|$($_.Name)|$($_.ConnectionStatus)|$($_.ServerAddress)\" }\n" +
            "Get-VpnConnection -AllUserConnection -ErrorAction SilentlyContinue | % { \"A|$($_.Name)|$($_.ConnectionStatus)|$($_.ServerAddress)\" }";
        var enc = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(ps));
        var r = await ProcessRunner.RunAsync("powershell", $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {enc}", 30_000);
        var list = new List<VpnProfile>();
        foreach (var line in r.Output.Split('\n'))
        {
            var p = line.Trim().Split('|');
            if (p.Length == 4 && (p[0] == "U" || p[0] == "A")) list.Add(new VpnProfile(p[1], p[2], p[3], p[0] == "A"));
        }
        return list;
    }

    /// <summary>Connects with the sign-in saved in Windows (rasdial). If none is saved, Windows' VPN settings are opened instead.</summary>
    public static async Task<string> ConnectAsync(VpnProfile v)
    {
        var r = await ProcessRunner.RunAsync("rasdial", $"\"{v.Name}\"", 90_000);
        ActivityLog.Add("VPN", $"Connect {v.Name}: exit {r.ExitCode}");
        if (r.ExitCode == 0) return $"Connected to {v.Name}.";
        if (r.ExitCode is 691 or 703) { OpenSettings(); return $"{v.Name} needs your user name and password – connect once from Windows' VPN settings (opened) and tick \"Remember my sign-in info\"."; }
        return $"Couldn't connect {v.Name} (error {r.ExitCode}): {r.Output.Trim()}";
    }

    public static async Task<string> DisconnectAsync(VpnProfile v)
    {
        var r = await ProcessRunner.RunAsync("rasdial", $"\"{v.Name}\" /disconnect", 30_000);
        ActivityLog.Add("VPN", $"Disconnect {v.Name}: exit {r.ExitCode}");
        return r.ExitCode == 0 ? $"Disconnected {v.Name}." : $"Couldn't disconnect {v.Name}: {r.Output.Trim()}";
    }

    public static void OpenSettings() => Shell("ms-settings:network-vpn");

    public static string? WireGuardPath()
    {
        var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WireGuard", "wireguard.exe");
        return File.Exists(p) ? p : null;
    }

    /// <summary>Tor Browser is a portable install – usually on the desktop.</summary>
    public static string? TorBrowserPath()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDrive", "Desktop"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        };
        foreach (var r in roots.Where(r => r.Length > 0).Distinct())
        {
            var p = Path.Combine(r, "Tor Browser", "Browser", "firefox.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public static void Shell(string target)
    {
        // web links open in the browser as the normal user, not as administrator like PC Optimizer
        if (UserLaunch.Url(target)) return;
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }

    /// <summary>Asks ipify.org (only when you press the button) which public IP address websites see.</summary>
    public static async Task<string> PublicIpAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("PCOptimizer");
            var ip = (await http.GetStringAsync("https://api.ipify.org")).Trim();
            return ip.Length is > 6 and < 46 ? ip : "unexpected answer";
        }
        catch (Exception ex) { return "couldn't check (" + ex.Message + ")"; }
    }

    public sealed record ExitInfo(string Ip, string CountryCode, string Country, string Via, string Error = "")
    {
        public bool Ok => Error.Length == 0;
        public string Text => !Ok ? "Couldn't check where you appear from (" + Error + ")"
            : $"🌍 Websites see you in {Country} ({CountryCode}) · IP {Ip}" + (Via.Length > 0 ? " · " + Via : "");
    }

    public enum Route { Proxy, Direct, DirectV4, DirectV6 }

    /// <summary>The proxy Windows is set to use right now (Psiphon / Tor proxy mode set this), read fresh each time.</summary>
    public static string? SystemProxyUrl()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (k?.GetValue("ProxyEnable") is not int en || en == 0) return null;
            var srv = (k.GetValue("ProxyServer") as string ?? "").Trim();
            if (srv.Length == 0) return null;
            if (!srv.Contains('=')) return "http://" + srv;
            var parts = srv.Split(';').Select(x => x.Split('=', 2)).Where(a => a.Length == 2)
                           .GroupBy(a => a[0].Trim().ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First()[1].Trim());
            if (parts.TryGetValue("https", out var h) || parts.TryGetValue("http", out h)) return "http://" + h;
            if (parts.TryGetValue("socks", out h)) return "socks4a://" + h;
            return null;
        }
        catch { return null; }
    }

    /// <summary>
    /// Where websites see you coming from: asks Cloudflare's public trace page. <paramref name="route"/>: through the
    /// Windows proxy (what browsers use), or straight out (what games and other apps use), optionally over IPv4 or IPv6 only.
    /// </summary>
    public static async Task<ExitInfo> ExitAsync(Route route = Route.Direct)
    {
        try
        {
            var handler = new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(6) };
            if (route == Route.Proxy)
            {
                var url = SystemProxyUrl();
                if (url == null) return new ExitInfo("", "", "", "", "no proxy is set");
                handler.Proxy = new System.Net.WebProxy(url);
                handler.UseProxy = true;
            }
            else if (route is Route.DirectV4 or Route.DirectV6)
            {
                var fam = route == Route.DirectV4 ? System.Net.Sockets.AddressFamily.InterNetwork : System.Net.Sockets.AddressFamily.InterNetworkV6;
                handler.ConnectCallback = async (ctx, ct) =>
                {
                    var addrs = await System.Net.Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, fam, ct);
                    if (addrs.Length == 0) throw new InvalidOperationException(fam == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "no IPv6" : "no IPv4");
                    var sock = new System.Net.Sockets.Socket(fam, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
                    try { await sock.ConnectAsync(addrs, ctx.DnsEndPoint.Port, ct); return new System.Net.Sockets.NetworkStream(sock, true); }
                    catch { sock.Dispose(); throw; }
                };
            }
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("PCOptimizer");
            var text = await http.GetStringAsync("https://www.cloudflare.com/cdn-cgi/trace");
            var kv = text.Split('\n').Select(l => l.Split('=', 2)).Where(a => a.Length == 2).GroupBy(a => a[0].Trim()).ToDictionary(g => g.Key, g => g.First()[1].Trim());
            var ip = kv.GetValueOrDefault("ip", "");
            var cc = kv.GetValueOrDefault("loc", "").ToUpperInvariant();
            if (ip.Length == 0) return new ExitInfo("", "", "", "", "unexpected answer");
            if (cc is "" or "XX" or "T1") // T1 = Tor exit
            {
                if (System.Net.IPAddress.TryParse(ip, out var a)) { GeoIp.EnsureLoaded(); var c2 = GeoIp.Code(a); if (c2.Length == 2) cc = c2; }
            }
            var via = kv.GetValueOrDefault("warp", "off") is "on" or "plus" ? "Cloudflare WARP" : kv.GetValueOrDefault("loc", "") == "T1" ? "Tor exit" : "";
            return new ExitInfo(ip, cc.Length == 2 ? cc : "?", cc.Length == 2 ? GeoIp.Name(cc) : "an unknown country", via);
        }
        catch (Exception ex) { return new ExitInfo("", "", "", "", ex.InnerException?.Message ?? ex.Message); }
    }

    /// <summary>Full picture: browsers (Windows proxy), other apps over IPv4 and over IPv6 – and what that means.</summary>
    public static async Task<string> ExitReportAsync(bool vpnOn, bool psiphon)
    {
        bool proxy = SystemProxyUrl() != null;
        var tp = proxy ? ExitAsync(Route.Proxy) : Task.FromResult<ExitInfo?>(null)!;
        var t4 = ExitAsync(Route.DirectV4);
        var t6 = ExitAsync(Route.DirectV6);
        await Task.WhenAll(t4, t6, proxy ? tp : Task.CompletedTask);
        var v4 = t4.Result; var v6 = t6.Result; var px = proxy ? tp.Result : null;
        string Line(ExitInfo x) => x.Ok ? $"{x.Country} ({x.CountryCode}) · {x.Ip}" + (x.Via.Length > 0 ? " · " + x.Via : "") : "couldn't check (" + x.Error + ")";
        var sb = new System.Text.StringBuilder();
        if (px != null)
        {
            sb.AppendLine($"🌍 Browsers (through the Windows proxy{(psiphon ? " – Psiphon" : "")}): {Line(px)}");
            sb.AppendLine($"🖥 Other apps (games, Windows, apps that ignore the proxy): {Line(v4)}");
        }
        else sb.AppendLine($"🌍 Websites see you in {Line(v4)}");
        if (v6.Ok && v6.Ip != v4.Ip) sb.AppendLine($"    over IPv6: {Line(v6)}");

        // what it means
        if (px is { Ok: true } && v4.Ok && px.Ip == v4.Ip && psiphon)
            sb.AppendLine("⏳ Psiphon isn't carrying traffic yet (same address as without it) – wait until its window says Connected, then check again.");
        else if (px is { Ok: true } && v4.Ok && px.CountryCode != v4.CountryCode)
            sb.AppendLine(psiphon
                ? "ℹ Psiphon is in proxy mode: only browsers go through it. For every app: Psiphon Settings → Transport Mode → \"Use L2TP/IPSec mode\" (if it won't connect, see \"Fix L2TP/IPSec mode\" on the Psiphon tab)."
                : "ℹ Only apps that use Windows' proxy setting go through it.");
        if (vpnOn && v6.Ok && v4.Ok && v6.CountryCode != v4.CountryCode && !(px != null && v6.CountryCode == px.CountryCode))
            sb.AppendLine($"⚠ IPv6 leak: over IPv6 you still appear in {v6.Country}. Sites that use IPv6 (Google, YouTube, Facebook…) see your real location. Use the VPN's IPv6 / leak protection, or turn IPv6 off on the network adapter while the VPN is on.");
        return sb.ToString().TrimEnd();
    }
}
