using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace PCOptimizer.Services;

/// <summary>
/// Offline IP → country lookup with DB-IP's free "IP to Country Lite" database (CC BY 4.0, https://db-ip.com).
/// The file (~4.5 MB) is downloaded once when you ask for it and kept in %LocalAppData%\PCOptimizer\geoip;
/// lookups happen on this PC, so the addresses your apps talk to are never sent anywhere.
/// </summary>
public static class GeoIp
{
    private static readonly string Dir = Path.Combine(AppSettings.Folder, "geoip");
    private static readonly string FilePath = Path.Combine(Dir, "dbip-country-lite.csv.gz");
    public const string Attribution = "Country data: IP Geolocation by DB-IP (db-ip.com), CC BY 4.0";

    private static uint[] _v4Start = Array.Empty<uint>(), _v4End = Array.Empty<uint>();
    private static string[] _v4Cc = Array.Empty<string>();
    private static UInt128[] _v6Start = Array.Empty<UInt128>(), _v6End = Array.Empty<UInt128>();
    private static string[] _v6Cc = Array.Empty<string>();
    private static Task? _loading;
    private static readonly object Gate = new();

    public static bool Downloaded => File.Exists(FilePath);
    public static bool Ready => _v4Start.Length > 0;
    public static DateTime? FileDate => Downloaded ? File.GetLastWriteTime(FilePath) : null;

    /// <summary>Loads the database in the background (once). Lookups return "" until it's ready.</summary>
    public static void EnsureLoaded()
    {
        if (Ready || !Downloaded) return;
        lock (Gate) _loading ??= Task.Run(Load);
    }

    public static async Task<string> DownloadAsync()
    {
        Directory.CreateDirectory(Dir);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PCOptimizer/2.18");
        Exception? last = null;
        for (int back = 0; back < 3; back++)
        {
            var month = DateTime.UtcNow.AddMonths(-back).ToString("yyyy-MM");
            try
            {
                var bytes = await http.GetByteArrayAsync($"https://download.db-ip.com/free/dbip-country-lite-{month}.csv.gz");
                if (bytes.Length < 1_000_000) throw new InvalidDataException("download too small");
                var tmp = FilePath + ".tmp";
                await File.WriteAllBytesAsync(tmp, bytes);
                File.Move(tmp, FilePath, true);
                lock (Gate) { _loading = null; _v4Start = Array.Empty<uint>(); }
                await Task.Run(Load);
                ActivityLog.Add("App Firewall", $"Country database downloaded ({month})");
                return $"Country database ready ({month}, {_v4Start.Length + _v6Start.Length:N0} ranges).";
            }
            catch (Exception ex) { last = ex; }
        }
        return "Couldn't download the country database: " + last?.Message;
    }

    private static void Load()
    {
        try
        {
            var s4 = new List<uint>(400_000); var e4 = new List<uint>(400_000); var c4 = new List<string>(400_000);
            var s6 = new List<UInt128>(350_000); var e6 = new List<UInt128>(350_000); var c6 = new List<string>(350_000);
            var codes = new Dictionary<string, string>();
            using var gz = new GZipStream(File.OpenRead(FilePath), CompressionMode.Decompress);
            using var rd = new StreamReader(gz);
            string? line;
            while ((line = rd.ReadLine()) != null)
            {
                var p = line.Split(',');
                if (p.Length < 3 || !IPAddress.TryParse(p[0], out var a) || !IPAddress.TryParse(p[1], out var b)) continue;
                var cc = p[2].Trim().Trim('"');
                if (!codes.TryGetValue(cc, out var shared)) codes[cc] = shared = cc;
                if (a.AddressFamily == AddressFamily.InterNetwork) { s4.Add(V4(a)); e4.Add(V4(b)); c4.Add(shared); }
                else { s6.Add(V6(a)); e6.Add(V6(b)); c6.Add(shared); }
            }
            _v4End = e4.ToArray(); _v4Cc = c4.ToArray(); _v6End = e6.ToArray(); _v6Cc = c6.ToArray(); _v6Start = s6.ToArray();
            _v4Start = s4.ToArray(); // last: marks Ready
        }
        catch (Exception ex) { ActivityLog.Add("App Firewall", "Couldn't read the country database: " + ex.Message); }
    }

    private static uint V4(IPAddress a) { var b = a.GetAddressBytes(); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }
    private static UInt128 V6(IPAddress a)
    {
        var b = a.GetAddressBytes();
        UInt128 v = 0;
        foreach (var x in b) v = (v << 8) | x;
        return v;
    }

    /// <summary>Two-letter country code, "LAN" for private/local addresses, or "" if unknown / not downloaded.</summary>
    public static string Code(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IsPrivate(ip)) return "LAN";
        EnsureLoaded();
        if (!Ready) return "";
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var v = V4(ip);
            int i = Array.BinarySearch(_v4Start, v);
            if (i < 0) i = ~i - 1;
            return i >= 0 && v <= _v4End[i] ? Clean(_v4Cc[i]) : "";
        }
        else
        {
            var v = V6(ip);
            int i = Array.BinarySearch(_v6Start, v);
            if (i < 0) i = ~i - 1;
            return i >= 0 && v <= _v6End[i] ? Clean(_v6Cc[i]) : "";
        }
    }

    private static string Clean(string cc) => cc == "ZZ" ? "" : cc;

    /// <summary>"US · United States", "LAN · local network", or "" when unknown.</summary>
    public static string Describe(IPAddress ip)
    {
        var cc = Code(ip);
        if (cc == "") return "";
        if (cc == "LAN") return "LAN · local network";
        return $"{cc} · {Name(cc)}";
    }

    public static string Name(string cc)
    {
        try { return new RegionInfo(cc).EnglishName; } catch { return cc; }
    }

    public static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) ||
                   (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || b[0] == 0 || b[0] >= 224;
        return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || (b[0] & 0xFE) == 0xFC;
    }
}
