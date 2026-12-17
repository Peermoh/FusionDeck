using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>
/// Packet capture with Windows' built-in Packet Monitor (pktmon, Windows 10 2004+). Captures on the network cards only,
/// optionally just the traffic to/from chosen addresses (e.g. one app's current destinations), and saves a .pcapng that
/// Wireshark opens, plus a readable text version. Nothing is installed.
/// </summary>
public static class PacketCapture
{
    public static readonly string Folder = Path.Combine(AppSettings.Folder, "Captures");
    private static string? _etl;
    public static bool Running => _etl != null;
    public static DateTime Started { get; private set; }

    public static async Task<string> StartAsync(IEnumerable<string> onlyAddresses)
    {
        if (Running) return "A capture is already running.";
        Directory.CreateDirectory(Folder);
        await ProcessRunner.RunAsync("pktmon", "stop");
        await ProcessRunner.RunAsync("pktmon", "filter remove");
        var ips = onlyAddresses.Distinct().Take(30).ToList();
        foreach (var ip in ips)
        {
            var r = await ProcessRunner.RunAsync("pktmon", $"filter add -i {ip}");
            if (r.ExitCode != 0) return "Packet Monitor refused the filter: " + r.Output.Trim();
        }
        var etl = Path.Combine(Folder, $"capture-{DateTime.Now:yyyyMMdd-HHmmss}.etl");
        var start = await ProcessRunner.RunAsync("pktmon", $"start --capture --comp nics --pkt-size 0 --file-name \"{etl}\"");
        if (start.ExitCode != 0)
            return "Couldn't start Packet Monitor (pktmon needs Windows 10 version 2004 or newer): " + start.Output.Trim();
        _etl = etl;
        Started = DateTime.Now;
        ActivityLog.Add("App Firewall", "Packet capture started" + (ips.Count > 0 ? $" ({ips.Count} address filter(s))" : " (all traffic)"));
        return ips.Count > 0 ? $"Capturing traffic to/from {string.Join(", ", ips.Take(5))}{(ips.Count > 5 ? ", …" : "")}. Use the app, then press Stop." : "Capturing all traffic. Use the app, then press Stop.";
    }

    /// <summary>Stops and converts. Returns (message, pcapng path or null).</summary>
    public static async Task<(string message, string? pcap)> StopAsync()
    {
        if (_etl == null) return ("No capture is running.", null);
        var etl = _etl; _etl = null;
        await ProcessRunner.RunAsync("pktmon", "stop", 300_000);
        await ProcessRunner.RunAsync("pktmon", "filter remove");
        if (!File.Exists(etl)) return ("Packet Monitor didn't save a capture.", null);
        var pcap = Path.ChangeExtension(etl, ".pcapng");
        var txt = Path.ChangeExtension(etl, ".txt");
        await ProcessRunner.RunAsync("pktmon", $"etl2pcap \"{etl}\" --out \"{pcap}\"", 300_000);
        await ProcessRunner.RunAsync("pktmon", $"etl2txt \"{etl}\" --out \"{txt}\"", 300_000);
        var secs = (int)(DateTime.Now - Started).TotalSeconds;
        ActivityLog.Add("App Firewall", "Packet capture saved: " + pcap);
        return (File.Exists(pcap)
            ? $"Saved {secs} s of traffic ({Format.Bytes(new FileInfo(pcap).Length)}). Open the .pcapng in Wireshark to see every packet, or the .txt for a plain list."
            : "Capture saved as " + etl + " (couldn't convert it to .pcapng).", File.Exists(pcap) ? pcap : null);
    }

    /// <summary>Traces the route to an address (tracert), adding each hop's country. Lines are reported as they come.</summary>
    public static async Task TraceRouteAsync(string target, IProgress<string> line, CancellationToken ct)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("tracert", $"-d -h 30 -w 900 {target}")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using var p = System.Diagnostics.Process.Start(psi)!;
        using var reg = ct.Register(() => { try { p.Kill(); } catch { } });
        string? l;
        while ((l = await p.StandardOutput.ReadLineAsync()) != null)
        {
            if (l.Trim().Length == 0) continue;
            var m = Regex.Match(l, @"(\d{1,3}(\.\d{1,3}){3}|[0-9a-fA-F:]{3,}:[0-9a-fA-F:]+)\s*$");
            if (m.Success && IPAddress.TryParse(m.Groups[1].Value, out var ip))
            {
                var c = GeoIp.Describe(ip);
                if (c.Length > 0) l += "   ← " + c;
            }
            line.Report(l);
        }
    }
}
