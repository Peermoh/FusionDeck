using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PCOptimizer.Services;

/// <summary>Ports and options for one Tor run.</summary>
public record TorOptions(
    string DataDir, string? GeoIp, string? GeoIp6,
    int SocksPort, int HttpPort, int ControlPort, int? DnsPort,
    string? OutboundBind, int OwnerPid,
    string? TransportLine1, string? TransportLine2, IReadOnlyList<string> Bridges,
    string ExitCountry);

/// <summary>
/// The parts of the Tor feature that are plain text work (no Windows calls), so they can be tested anywhere:
/// picking the newest release, reading the checksum list, writing torrc, reading progress, bridges, PAC file.
/// </summary>
public static class TorConfig
{
    /// <summary>The release this build was checked against: its SHA-256 must match if that version is downloaded.</summary>
    public const string KnownVersion = "16.0.4";
    public const string KnownSha256 = "a604c095282582fb7a466a47c945715f0ea148cbe8bbfe71a070970c702dbbd9";
    public const string DistRoot = "https://dist.torproject.org/torbrowser/";

    public static string BundleName(string version) => $"tor-expert-bundle-windows-x86_64-{version}.tar.gz";

    private static readonly Regex DirLink = new(@"href=""(\d+(?:\.\d+){1,3})/""", RegexOptions.IgnoreCase);

    /// <summary>Newest stable version folder in the dist.torproject.org listing (alpha folders such as 15.0a4 are skipped).</summary>
    public static string? NewestVersion(string html)
    {
        Version? best = null; string? bestText = null;
        foreach (Match m in DirLink.Matches(html))
        {
            var t = m.Groups[1].Value;
            if (!Version.TryParse(t.Count(c => c == '.') == 1 ? t + ".0" : t, out var v)) continue;
            if (best == null || v > best) { best = v; bestText = t; }
        }
        return bestText;
    }

    /// <summary>Finds the SHA-256 for a file in a "sha256sums" list ("hash  filename" per line).</summary>
    public static string? ShaFor(string sums, string fileName)
    {
        foreach (var raw in sums.Split('\n'))
        {
            var parts = raw.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2) continue;
            var name = parts[1].TrimStart('*').Trim();
            if (name.Equals(fileName, StringComparison.Ordinal) && Regex.IsMatch(parts[0], "^[0-9a-fA-F]{64}$"))
                return parts[0].ToLowerInvariant();
        }
        return null;
    }

    private static readonly Regex Boot = new(@"Bootstrapped (\d{1,3})%(?: \(([^)]*)\))?:? ?(.*)$");

    /// <summary>Reads "Bootstrapped 45% (loading_descriptors): Loading relay descriptors" from tor's log.</summary>
    public static (int percent, string text)? ParseBootstrap(string line)
    {
        var m = Boot.Match(line);
        if (!m.Success) return null;
        int p = Math.Clamp(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), 0, 100);
        var text = m.Groups[3].Value.Trim();
        if (text.Length == 0) text = m.Groups[2].Value;
        return (p, text);
    }

    /// <summary>Paths in torrc: forward slashes and quotes, so spaces and backslashes in Windows paths are safe.</summary>
    public static string Q(string path) => "\"" + path.Replace('\\', '/').Replace("\"", "") + "\"";

    public static string BuildTorrc(TorOptions o)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Written by PC Optimizer for this run – it is rewritten every time Tor starts.");
        sb.AppendLine("DataDirectory " + Q(o.DataDir));
        if (o.GeoIp != null) sb.AppendLine("GeoIPFile " + Q(o.GeoIp));
        if (o.GeoIp6 != null) sb.AppendLine("GeoIPv6File " + Q(o.GeoIp6));
        sb.AppendLine($"SocksPort 127.0.0.1:{o.SocksPort} IPv6Traffic");
        sb.AppendLine($"HTTPTunnelPort 127.0.0.1:{o.HttpPort}");
        sb.AppendLine($"ControlPort 127.0.0.1:{o.ControlPort}");
        sb.AppendLine("CookieAuthentication 1");
        if (o.DnsPort is int d)
        {
            sb.AppendLine($"DNSPort 127.0.0.1:{d}");
            sb.AppendLine($"DNSPort [::1]:{d}");
            sb.AppendLine("AutomapHostsOnResolve 1");
        }
        if (!string.IsNullOrWhiteSpace(o.OutboundBind)) sb.AppendLine("OutboundBindAddress " + o.OutboundBind);
        sb.AppendLine("ClientOnly 1");
        sb.AppendLine("AvoidDiskWrites 1");
        sb.AppendLine("Log notice stdout");
        sb.AppendLine("__OwningControllerProcess " + o.OwnerPid.ToString(CultureInfo.InvariantCulture)); // tor quits if PC Optimizer dies
        if (o.Bridges.Count > 0 && o.TransportLine1 != null)
        {
            sb.AppendLine("UseBridges 1");
            sb.AppendLine(o.TransportLine1);
            if (o.TransportLine2 != null) sb.AppendLine(o.TransportLine2);
            foreach (var b in o.Bridges) sb.AppendLine("Bridge " + b);
        }
        var cc = NormalizeCountry(o.ExitCountry);
        if (cc != null)
        {
            sb.AppendLine("ExitNodes {" + cc + "}");
            sb.AppendLine("StrictNodes 1");
        }
        return sb.ToString();
    }

    public static string? NormalizeCountry(string? c)
    {
        c = (c ?? "").Trim().ToLowerInvariant();
        return Regex.IsMatch(c, "^[a-z]{2}$") ? c : null;
    }

    /// <summary>Built-in bridges shipped inside the Tor bundle (tor/pluggable_transports/pt_config.json).</summary>
    public static (string? lyrebirdLine, string? snowflakeLine, Dictionary<string, List<string>> bridges) ReadPtConfig(string json, string ptFolder)
    {
        var bridges = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string? ly = null, sf = null;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string pt = ptFolder.Replace('\\', '/').TrimEnd('/') + "/";
        if (pt.Contains(' ')) throw new InvalidOperationException("The bridge programs are in a folder whose path contains a space, which Tor can't start: " + ptFolder);
        if (root.TryGetProperty("pluggableTransports", out var pts))
        {
            if (pts.TryGetProperty("lyrebird", out var l)) ly = Fix(l.GetString());
            if (pts.TryGetProperty("snowflake", out var s)) sf = Fix(s.GetString());
        }
        if (root.TryGetProperty("bridges", out var br))
            foreach (var kind in br.EnumerateObject())
                bridges[kind.Name] = kind.Value.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList();
        return (ly, sf, bridges);

        // "exec ${pt_path}lyrebird.exe" → exec pluggable_transports/lyrebird.exe
        // Tor does NOT understand quotes here (it tried to run a file literally named "\"C:/…\"" and the bridges never
        // started – stuck at 0%). So the path is given relative to tor.exe's folder (tor's working directory), which has
        // no spaces; an absolute path is used only if the relative one is impossible, and must not contain spaces.
        string? Fix(string? line)
        {
            if (line == null) return null;
            return Regex.Replace(line, @"\$\{pt_path\}(\S+)", m => pt + m.Groups[1].Value);
        }
    }

    /// <summary>Bridge lines pasted by the user (from bridges.torproject.org or Telegram @GetBridgesBot): one per line, "Bridge " prefix optional.</summary>
    public static List<string> ParseCustomBridges(string text) =>
        text.Split('\n')
            .Select(l => l.Trim())
            .Select(l => l.StartsWith("Bridge ", StringComparison.OrdinalIgnoreCase) ? l[7..].Trim() : l)
            .Where(l => l.Length > 0 && !l.StartsWith('#') && Regex.IsMatch(l, @"^(?:[a-z0-9_]+\s+)?\[?[0-9a-fA-F:.]+\]?:\d+(\s|$)"))
            .ToList();

    /// <summary>The transport name of a bridge line ("obfs4 1.2.3.4:443 …" → obfs4; a bare "1.2.3.4:443 FP" → vanilla).</summary>
    public static string TransportOf(string bridge)
    {
        var first = bridge.Split(' ', 2)[0];
        return Regex.IsMatch(first, @"^\[?[0-9a-fA-F:.]+\]?:\d+$") ? "vanilla" : first.ToLowerInvariant();
    }

    private static readonly Regex V4Port = new(@"(?:^|\s)(\d{1,3}(?:\.\d{1,3}){3}):\d+(?:\s|$)");

    /// <summary>IPv4 addresses in bridge lines – in whole-PC mode they get a direct route so the bridge isn't sent into the tunnel.</summary>
    public static List<string> BridgeIPv4s(IEnumerable<string> bridges) =>
        bridges.Select(b => V4Port.Match(b)).Where(m => m.Success).Select(m => m.Groups[1].Value)
               .Where(ip => System.Net.IPAddress.TryParse(ip, out _)).Distinct().ToList();

    /// <summary>
    /// Proxy auto-config for "Browsers &amp; apps" mode: SOCKS5 sends the site name to Tor, so DNS goes through Tor too
    /// (a plain SOCKS4 or HTTP proxy setting would look names up locally and leak them). Local addresses stay direct.
    /// </summary>
    public static string BuildPac(int socksPort) =>
        "function FindProxyForURL(url, host) {\n" +
        "  if (isPlainHostName(host) || host == \"localhost\" || shExpMatch(host, \"127.*\") || shExpMatch(host, \"10.*\") ||\n" +
        "      shExpMatch(host, \"192.168.*\") || shExpMatch(host, \"169.254.*\") || isInNet(host, \"172.16.0.0\", \"255.240.0.0\"))\n" +
        "    return \"DIRECT\";\n" +
        $"  return \"SOCKS5 127.0.0.1:{socksPort}; SOCKS 127.0.0.1:{socksPort}\";\n" +
        "}\n";

    /// <summary>WireGuard tunnel names: 1–32 of letters, digits and _=+.-</summary>
    public static string WireGuardName(string fileName)
    {
        var n = Path.GetFileNameWithoutExtension(fileName);
        n = Regex.Replace(n, @"[^A-Za-z0-9_=+.\-]", "_");
        if (n.Length > 32) n = n[..32];
        return n.Length == 0 ? "tunnel" : n;
    }

    /// <summary>Checks a WireGuard .conf has what it needs (and says what's missing in plain words).</summary>
    public static List<string> CheckWireGuardConf(string text)
    {
        var problems = new List<string>();
        string section = "";
        bool iface = false, peer = false, key = false, addr = false, endpoint = false, allowed = false;
        foreach (var raw in text.Split('\n'))
        {
            var l = raw.Trim();
            if (l.Length == 0 || l.StartsWith('#') || l.StartsWith(';')) continue;
            if (l.StartsWith('[')) { section = l.ToLowerInvariant(); if (section == "[interface]") iface = true; if (section == "[peer]") peer = true; continue; }
            var k = l.Split('=', 2)[0].Trim().ToLowerInvariant();
            if (section == "[interface]" && k == "privatekey") key = true;
            if (section == "[interface]" && k == "address") addr = true;
            if (section == "[peer]" && k == "endpoint") endpoint = true;
            if (section == "[peer]" && k == "allowedips") allowed = true;
        }
        if (!iface) problems.Add("no [Interface] section");
        if (!key) problems.Add("no PrivateKey");
        if (!addr) problems.Add("no Address");
        if (!peer) problems.Add("no [Peer] section");
        if (!endpoint) problems.Add("no Endpoint (server address)");
        if (!allowed) problems.Add("no AllowedIPs");
        return problems;
    }
}
