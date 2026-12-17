using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

public record DnsProvider(string Name, string Primary, string Secondary);

public class DnsResult
{
    public required DnsProvider Provider { get; init; }
    public double? AverageMs { get; set; }
    public int Failures { get; set; }
    public bool Tested { get; set; }
    public string? Note { get; set; }
    public string Display => !Tested ? "not tested" : AverageMs is { } ms ? $"{ms:0.0} ms" : "no response" + (Note != null ? " – " + Note : "");
    public string Name => Provider.Name;
    public string Servers => $"{Provider.Primary}, {Provider.Secondary}";
}

public record PingStats(string Target, double AvgMs, double MinMs, double MaxMs, double JitterMs, double LossPercent);

public static class NetworkService
{
    public static readonly List<DnsProvider> Providers = new()
    {
        new("Cloudflare", "1.1.1.1", "1.0.0.1"),
        new("Google", "8.8.8.8", "8.8.4.4"),
        new("Quad9", "9.9.9.9", "149.112.112.112"),
        new("OpenDNS", "208.67.222.222", "208.67.220.220"),
        new("AdGuard (blocks ads)", "94.140.14.14", "94.140.15.15"),
    };

    private static readonly string[] TestDomains = { "google.com", "microsoft.com", "wikipedia.org", "amazon.com", "github.com", "netflix.com" };

    // ---------- quick fixes ----------

    private static async Task<string> RunLogged(string title, string file, string args)
    {
        var r = await ProcessRunner.RunAsync(file, args);
        ActivityLog.Add("Network", $"{title}: {(r.ExitCode == 0 ? "done" : "failed")}");
        return $"> {file} {args}\n{r.Output}";
    }

    public static Task<string> FlushDnsAsync() => RunLogged("Flush DNS cache", "ipconfig", "/flushdns");

    public static async Task<string> RenewIpAsync() =>
        await RunLogged("Release IP", "ipconfig", "/release") + "\n\n" + await RunLogged("Renew IP", "ipconfig", "/renew");

    public static Task<string> ResetTcpIpAsync() => RunLogged("Reset TCP/IP stack", "netsh", "int ip reset");

    public static async Task<string> ResetNetworkStackAsync() =>
        await RunLogged("Reset Winsock", "netsh", "winsock reset") + "\n\n" +
        await RunLogged("Reset TCP/IP", "netsh", "int ip reset") + "\n\n" +
        await RunLogged("Flush DNS", "ipconfig", "/flushdns");

    // ---------- DNS benchmark (raw UDP queries so the OS cache is bypassed) ----------

    private static byte[] BuildQuery(string domain, ushort id)
    {
        var bytes = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in domain.Split('.'))
        {
            bytes.Add((byte)label.Length);
            bytes.AddRange(System.Text.Encoding.ASCII.GetBytes(label));
        }
        bytes.AddRange(new byte[] { 0, 0, 1, 0, 1 }); // end, type A, class IN
        return bytes.ToArray();
    }

    private static async Task<double?> QueryOnce(string server, string domain)
    {
        using var udp = new UdpClient();
        ushort id = (ushort)Random.Shared.Next(ushort.MaxValue);
        var query = BuildQuery(domain, id);
        var sw = Stopwatch.StartNew();
        try
        {
            await udp.SendAsync(query, query.Length, new IPEndPoint(IPAddress.Parse(server), 53));
            using var cts = new CancellationTokenSource(2000);
            var res = await udp.ReceiveAsync(cts.Token);
            sw.Stop();
            return res.Buffer.Length > 2 && res.Buffer[0] == (byte)(id >> 8) && res.Buffer[1] == (byte)id ? sw.Elapsed.TotalMilliseconds : null;
        }
        catch { return null; }
    }

    /// <summary>When a DNS server never answers: is the server reachable at all (HTTPS port), i.e. is only DNS to it blocked?</summary>
    private static async Task<string> WhyNoAnswer(DnsProvider p)
    {
        try
        {
            using var tcp = new TcpClient();
            using var cts = new CancellationTokenSource(3000);
            await tcp.ConnectAsync(IPAddress.Parse(p.Primary), 443, cts.Token);
            return "your network or internet provider blocks plain DNS to it (the server itself is reachable)";
        }
        catch { return "can't be reached from this network right now (blocked or down)"; }
    }

    public static async Task<List<DnsResult>> BenchmarkAsync(IProgress<string>? progress = null)
    {
        var results = new List<DnsResult>();
        foreach (var p in Providers)
        {
            progress?.Report($"Testing {p.Name}…");
            var times = new List<double>();
            int fails = 0;
            foreach (var d in TestDomains)
            {
                // first address, a second try, then the provider's second address (one lost UDP packet isn't "no response")
                var t = await QueryOnce(p.Primary, d) ?? await QueryOnce(p.Primary, d) ?? await QueryOnce(p.Secondary, d);
                if (t is { } ms) times.Add(ms); else fails++;
            }
            string? note = null;
            if (times.Count == 0) note = await WhyNoAnswer(p);
            results.Add(new DnsResult { Provider = p, AverageMs = times.Count > 0 ? times.Average() : null, Failures = fails, Tested = true, Note = note });
        }
        ActivityLog.Add("Network", "DNS benchmark: " + string.Join(", ", results.Select(r => $"{r.Name} {r.Display}")));
        return results.OrderBy(r => r.AverageMs ?? double.MaxValue).ToList();
    }

    // ---------- DNS switcher ----------

    /// <summary>Connected adapters that have a default gateway (i.e. the ones actually used for internet).</summary>
    public static List<string> ActiveAdapters() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                        && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
            .Select(n => n.Name).ToList();

    public static async Task<string> SetDnsAsync(DnsProvider p)
    {
        var log = new List<string>();
        foreach (var name in ActiveAdapters())
        {
            var a = await ProcessRunner.RunAsync("netsh", $"interface ipv4 set dnsservers name=\"{name}\" static {p.Primary} primary validate=no");
            var b = await ProcessRunner.RunAsync("netsh", $"interface ipv4 add dnsservers name=\"{name}\" {p.Secondary} index=2 validate=no");
            log.Add($"{name}: {(a.ExitCode == 0 && b.ExitCode == 0 ? "OK" : a.Output + b.Output)}");
        }
        await ProcessRunner.RunAsync("ipconfig", "/flushdns");
        ActivityLog.Add("Network", $"DNS set to {p.Name} ({p.Primary}, {p.Secondary})");
        return log.Count == 0 ? "No active network adapter found." : string.Join("\n", log);
    }

    public static async Task<string> ResetDnsToAutomaticAsync()
    {
        var log = new List<string>();
        foreach (var name in ActiveAdapters())
        {
            var r = await ProcessRunner.RunAsync("netsh", $"interface ipv4 set dnsservers name=\"{name}\" source=dhcp");
            log.Add($"{name}: {(r.ExitCode == 0 ? "OK" : r.Output)}");
        }
        await ProcessRunner.RunAsync("ipconfig", "/flushdns");
        ActivityLog.Add("Network", "DNS reset to automatic (DHCP)");
        return log.Count == 0 ? "No active network adapter found." : string.Join("\n", log);
    }

    public static string CurrentDnsServers() =>
        string.Join(", ", NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().DnsAddresses)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.ToString()).Distinct());

    // ---------- ping / jitter / loss ----------

    public static async Task<PingStats> PingTestAsync(string target, int count = 20)
    {
        using var ping = new Ping();
        var times = new List<double>();
        int lost = 0;
        for (int i = 0; i < count; i++)
        {
            try
            {
                var reply = await ping.SendPingAsync(target, 2000);
                if (reply.Status == IPStatus.Success) times.Add(reply.RoundtripTime); else lost++;
            }
            catch { lost++; }
            await Task.Delay(150);
        }
        double jitter = times.Count > 1 ? times.Zip(times.Skip(1), (a, b) => Math.Abs(a - b)).Average() : 0;
        var stats = new PingStats(target,
            times.Count > 0 ? times.Average() : 0, times.Count > 0 ? times.Min() : 0, times.Count > 0 ? times.Max() : 0,
            jitter, 100.0 * lost / count);
        ActivityLog.Add("Network", $"Ping {target}: avg {stats.AvgMs:0} ms, jitter {stats.JitterMs:0.0} ms, loss {stats.LossPercent:0}%");
        return stats;
    }
}
