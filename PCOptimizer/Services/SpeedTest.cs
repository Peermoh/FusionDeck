using System.Diagnostics;
using System.Net;
using System.Net.Http;

namespace PCOptimizer.Services;

public sealed record SpeedResult(double PingMs, double JitterMs, double DownMbps, double UpMbps, string Ip, string Location, string Via);

/// <summary>
/// Internet speed test against Cloudflare's speed test servers (speed.cloudflare.com – the same ones its website uses).
/// Runs either over the normal route (which is the VPN / whole-PC Tor when one is on) or explicitly through
/// Tor's SOCKS port, so you can see what the tunnel costs. Only random test data is sent.
/// </summary>
public static class SpeedTest
{
    private const string Host = "https://speed.cloudflare.com";

    public static async Task<SpeedResult> RunAsync(bool throughTor, IProgress<string> p, CancellationToken ct = default)
    {
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2), AutomaticDecompression = DecompressionMethods.None };
        string via = "your normal connection (through the VPN / whole-PC Tor if one is on)";
        if (throughTor)
        {
            if (TorService.State != TorState.On) throw new InvalidOperationException("Connect to Tor first.");
            handler.Proxy = new WebProxy($"socks5://127.0.0.1:{TorService.SocksPort}");
            handler.UseProxy = true;
            via = "Tor";
        }
        else if (VpnService.SystemProxyUrl() is { } px)
        {
            // Psiphon / Tor "browsers & apps" mode: measure the way browsers go
            handler.Proxy = new WebProxy(px);
            handler.UseProxy = true;
            via = "the Windows proxy (Psiphon or Tor proxy mode – what browsers use)";
        }
        else handler.UseProxy = false; // straight out – the tunnel (if any) is the route
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(throughTor ? 90 : 45) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 PC-Optimizer-SpeedTest");

        // where the test servers see us coming from
        p.Report("Finding the test server…");
        string ip = "", loc = "";
        var trace = await http.GetStringAsync(Host + "/cdn-cgi/trace", ct);
        foreach (var line in trace.Split('\n'))
        {
            if (line.StartsWith("ip=")) ip = line[3..].Trim();
            if (line.StartsWith("loc=")) loc = line[4..].Trim();
            if (line.StartsWith("colo=")) loc += " (server " + line[5..].Trim() + ")";
        }

        // latency: time to first byte of tiny requests (median), jitter = average change between them
        var pings = new List<double>();
        for (int i = 0; i < (throughTor ? 5 : 10); i++)
        {
            p.Report($"Measuring ping… {i + 1}");
            var sw = Stopwatch.StartNew();
            using var r = await http.GetAsync(Host + "/__down?bytes=0", HttpCompletionOption.ResponseHeadersRead, ct);
            sw.Stop();
            pings.Add(sw.Elapsed.TotalMilliseconds);
        }
        pings.RemoveAt(0); // the first one includes setting up the connection
        var sorted = pings.OrderBy(x => x).ToList();
        double ping = sorted[sorted.Count / 2];
        double jitter = pings.Zip(pings.Skip(1), (a, b) => Math.Abs(a - b)).DefaultIfEmpty(0).Average();

        // download: a few seconds of data, measured after the connection has warmed up
        long downBytes = throughTor ? 10_000_000 : 50_000_000;
        double down = await MeasureAsync(async () =>
        {
            using var r = await http.GetAsync($"{Host}/__down?bytes={downBytes}", HttpCompletionOption.ResponseHeadersRead, ct);
            r.EnsureSuccessStatusCode();
            await using var s = await r.Content.ReadAsStreamAsync(ct);
            var buf = new byte[1 << 16];
            long got = 0; int n; var sw = Stopwatch.StartNew(); var last = TimeSpan.Zero;
            while ((n = await s.ReadAsync(buf, ct)) > 0)
            {
                got += n;
                if (sw.Elapsed - last > TimeSpan.FromMilliseconds(300)) { last = sw.Elapsed; p.Report($"Download: {got * 8 / sw.Elapsed.TotalSeconds / 1e6:0.0} Mbps…"); }
                if (sw.Elapsed > TimeSpan.FromSeconds(12)) break; // slow links: stop after 12 s
            }
            return (got, sw.Elapsed.TotalSeconds);
        });

        // upload
        long upBytes = throughTor ? 2_000_000 : 15_000_000;
        var data = new byte[upBytes];
        Random.Shared.NextBytes(data);
        p.Report("Upload…");
        double up = await MeasureAsync(async () =>
        {
            var sw = Stopwatch.StartNew();
            using var content = new ByteArrayContent(data);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            using var r = await http.PostAsync(Host + "/__up", content, ct);
            r.EnsureSuccessStatusCode();
            return (upBytes, sw.Elapsed.TotalSeconds);
        });
        ActivityLog.Add("Network", $"Speed test via {via}: {down:0.0} down / {up:0.0} up Mbps, ping {ping:0} ms");
        return new SpeedResult(ping, jitter, down, up, ip, loc, via);
    }

    private static async Task<double> MeasureAsync(Func<Task<(long bytes, double secs)>> run)
    {
        var (bytes, secs) = await run();
        return secs <= 0 ? 0 : bytes * 8 / secs / 1e6;
    }

    /// <summary>A plain-words verdict for the numbers.</summary>
    public static string Verdict(SpeedResult r) =>
        r.DownMbps >= 100 ? "Very fast – 4K streaming, big downloads and games are fine."
        : r.DownMbps >= 25 ? "Fast – HD/4K streaming and video calls are fine."
        : r.DownMbps >= 8 ? "OK – HD video and browsing are fine; big downloads take a while."
        : r.DownMbps >= 2 ? "Slow – browsing works, video may buffer. Normal for Tor."
        : "Very slow – try another bridge / server, or New identity for Tor.";
}
