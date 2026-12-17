using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

public enum TorState { Off, Starting, On, Stopping }

/// <summary>What PC Optimizer changed on the PC while Tor runs – saved first, so it can always be put back (even after a crash).</summary>
public class NetBackup
{
    public bool ProxyTouched { get; set; }
    public int? ProxyEnable { get; set; }
    public string? ProxyServer { get; set; }
    public string? ProxyOverride { get; set; }
    public string? AutoConfigURL { get; set; }
    public List<DnsBackup> Dns { get; set; } = new();
    public List<string> HostRoutes { get; set; } = new();
}

public class DnsBackup
{
    public string Name { get; set; } = "";
    public string Guid { get; set; } = "";
    public string V4 { get; set; } = ""; // "" = automatic (DHCP)
    public string V6 { get; set; } = "";
}

/// <summary>
/// Runs the real Tor network client (tor.exe from the official Tor Project bundle) and sends traffic through it:
///  • "Browsers &amp; apps": Windows' proxy setting points at Tor (SOCKS5 via an auto-config file, so names are looked up by Tor too).
///  • "Whole PC": a virtual network adapter (Wintun + tun2socks) routes every TCP connection of every app into Tor,
///    and Windows' DNS goes to Tor. UDP can't go through Tor, so it's blocked rather than leaked.
/// Everything changed is backed up first and restored on Stop, on exit, by a watchdog if the app is killed,
/// and at the next start after a power cut.
/// </summary>
public static class TorService
{
    public static readonly string Root = Path.Combine(AppSettings.Folder, "Net");
    public static readonly string BundleDir = Path.Combine(Root, "tor");
    private static readonly string TunDir = Path.Combine(Root, "tun");
    private static readonly string DataDir = Path.Combine(Root, "TorData");
    public const string TunName = "PCOptTor";
    private const string TunIp = "10.66.66.2", TunGw = "10.66.66.1", TunIp6 = "fd66:66::2";

    // tun2socks (MIT, github.com/xjasonlyu/tun2socks) and Wintun (wintun.net, signed by WireGuard LLC):
    // hashes taken when this version was built – a download that doesn't match exactly is refused.
    public const string Tun2SocksUrl = "https://github.com/xjasonlyu/tun2socks/releases/download/v2.6.0/tun2socks-windows-amd64.zip";
    public const string Tun2SocksSha = "1429e2e3b1ea09052da2c65e5005538b5730d63da37e304f4ad6fd2698a66695";
    public const string WintunUrl = "https://www.wintun.net/builds/wintun-0.14.1.zip";
    public const string WintunSha = "07c256185d6ee3652e09fa55c0b673e2624b565e02c4b9091c79ca7d2f24ef51";

    public static TorState State { get; private set; } = TorState.Off;
    public static string Mode { get; private set; } = "";   // "proxy" or "pc"
    public static int Percent { get; private set; }
    public static string Status { get; private set; } = "Tor is off.";
    public static int SocksPort { get; private set; }
    public static int HttpPort { get; private set; }
    public static string ExitInfo { get; private set; } = "";
    public static event Action? Changed;
    /// <summary>Raised when Tor or the tunnel stopped by itself (the PC is back on the normal connection).</summary>
    public static event Action<string>? Lost;

    private static Process? _tor, _tun, _watchdog;
    private static int _controlPort;
    private static TcpListener? _pac;
    private static System.Threading.Timer? _monitor;
    private static readonly StringBuilder LogBuf = new();
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static AppSettings S => AppSettings.Current;
    private static void Set(string status, int? pct = null) { Status = status; if (pct != null) Percent = pct.Value; Changed?.Invoke(); }

    public static string RecentLog() { lock (LogBuf) return LogBuf.ToString(); }
    private static void Log(string line) { lock (LogBuf) { LogBuf.AppendLine(line); if (LogBuf.Length > 40_000) LogBuf.Remove(0, 10_000); } }

    // ---------- engine ----------

    public static string OwnTor => Path.Combine(BundleDir, "tor", "tor.exe");

    /// <summary>tor.exe: our own copy of the official bundle, else the one inside an installed Tor Browser.</summary>
    public static string? TorExe()
    {
        if (File.Exists(OwnTor)) return OwnTor;
        var tb = VpnService.TorBrowserPath();
        if (tb != null)
        {
            var p = Path.Combine(Path.GetDirectoryName(tb)!, "TorBrowser", "Tor", "tor.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public static bool TunReady => File.Exists(Path.Combine(TunDir, "tun2socks.exe")) && File.Exists(Path.Combine(TunDir, "wintun.dll"));

    public static string EngineText()
    {
        var t = TorExe();
        if (t == null) return "Tor isn't downloaded yet.";
        var v = File.Exists(Path.Combine(BundleDir, "version.txt")) && t == OwnTor ? File.ReadAllText(Path.Combine(BundleDir, "version.txt")).Trim() : "";
        return t == OwnTor ? $"Tor {v} (official Tor Project bundle)".Replace("  ", " ") : "Tor from your Tor Browser";
    }

    private static HttpClient NewHttp(int seconds = 300)
    {
        var h = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(seconds) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("PCOptimizer");
        return h;
    }

    private static async Task<byte[]> GetBytes(HttpClient http, string url, IProgress<string>? p, string what)
    {
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? 0;
        await using var s = await resp.Content.ReadAsStreamAsync();
        var ms = new MemoryStream();
        var buf = new byte[81920]; int n; long last = 0;
        while ((n = await s.ReadAsync(buf)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length - last > 1_000_000) { last = ms.Length; p?.Report($"Downloading {what}… {ms.Length / 1048576.0:0.0} MB" + (total > 0 ? $" of {total / 1048576.0:0.0} MB" : "")); }
            if (ms.Length > 200_000_000) throw new IOException("download is far bigger than expected");
        }
        return ms.ToArray();
    }

    private static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    /// <summary>Downloads the newest official Tor Expert Bundle from dist.torproject.org and checks its SHA-256 before using it.</summary>
    public static async Task<string> DownloadTorAsync(IProgress<string>? p)
    {
        using var http = NewHttp();
        p?.Report("Finding the newest Tor release on dist.torproject.org…");
        string version;
        try { version = TorConfig.NewestVersion(await http.GetStringAsync(TorConfig.DistRoot)) ?? TorConfig.KnownVersion; }
        catch { version = TorConfig.KnownVersion; }
        var file = TorConfig.BundleName(version);
        var dir = TorConfig.DistRoot + version + "/";

        string? expected;
        try { expected = TorConfig.ShaFor(await http.GetStringAsync(dir + "sha256sums-signed-build.txt"), file); }
        catch { expected = null; }
        if (version == TorConfig.KnownVersion && expected != null && expected != TorConfig.KnownSha256)
            throw new InvalidOperationException("The checksum list on the server doesn't match the one this version of PC Optimizer knows – refusing to use it.");
        if (expected == null && version == TorConfig.KnownVersion) expected = TorConfig.KnownSha256;
        if (expected == null) throw new InvalidOperationException($"Couldn't read the checksum for Tor {version}, so it wasn't installed.");

        var bytes = await GetBytes(http, dir + file, p, "Tor " + version);
        var got = Sha(bytes);
        if (got != expected) throw new InvalidOperationException($"The download doesn't match its published checksum (got {got[..12]}…, expected {expected[..12]}…). Nothing was installed.");

        p?.Report("Checksum OK – unpacking…");
        var tmp = BundleDir + ".new";
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        Directory.CreateDirectory(tmp);
        await using (var gz = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress))
            await TarFile.ExtractToDirectoryAsync(gz, tmp, overwriteFiles: true); // refuses entries that point outside the folder
        if (!File.Exists(Path.Combine(tmp, "tor", "tor.exe"))) throw new InvalidOperationException("tor.exe wasn't in the download.");
        File.WriteAllText(Path.Combine(tmp, "version.txt"), version);
        if (Directory.Exists(BundleDir)) Directory.Delete(BundleDir, true);
        Directory.Move(tmp, BundleDir);
        ActivityLog.Add("Tor", $"Installed Tor {version} (SHA-256 {got[..16]}…)");
        return $"Tor {version} downloaded from torproject.org and checked (SHA-256 matches the published list).";
    }

    /// <summary>The two parts whole-PC mode needs: Wintun (the virtual adapter driver) and tun2socks. Both checked against fixed hashes.</summary>
    public static async Task<string> DownloadTunAsync(IProgress<string>? p)
    {
        using var http = NewHttp();
        var t2s = await GetBytes(http, Tun2SocksUrl, p, "tun2socks");
        if (Sha(t2s) != Tun2SocksSha) throw new InvalidOperationException("tun2socks download doesn't match the expected checksum – not installed.");
        var wt = await GetBytes(http, WintunUrl, p, "Wintun");
        if (Sha(wt) != WintunSha) throw new InvalidOperationException("Wintun download doesn't match the expected checksum – not installed.");
        Directory.CreateDirectory(TunDir);
        using (var z = new ZipArchive(new MemoryStream(t2s)))
        {
            var e = z.Entries.FirstOrDefault(x => x.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("tun2socks.exe missing in zip");
            e.ExtractToFile(Path.Combine(TunDir, "tun2socks.exe"), true);
        }
        using (var z = new ZipArchive(new MemoryStream(wt)))
        {
            var e = z.GetEntry("wintun/bin/amd64/wintun.dll") ?? throw new InvalidOperationException("wintun.dll missing in zip");
            e.ExtractToFile(Path.Combine(TunDir, "wintun.dll"), true);
        }
        ActivityLog.Add("Tor", "Installed tun2socks 2.6.0 and Wintun 0.14.1 (checksums matched)");
        return "Whole-PC parts downloaded and checked.";
    }

    // ---------- ports ----------

    private static bool TcpFree(IPAddress a, int port)
    {
        try { var l = new TcpListener(a, port); l.Start(); l.Stop(); return true; } catch { return false; }
    }

    private static bool UdpFree(IPAddress a, int port)
    {
        try { using var u = new UdpClient(new IPEndPoint(a, port)); return true; } catch { return false; }
    }

    private static int FreePort(int preferred)
    {
        for (int p = preferred; p < preferred + 50; p++) if (TcpFree(IPAddress.Loopback, p)) return p;
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); int port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return port;
    }

    // ---------- start / stop ----------

    public static async Task StartAsync(string mode, IProgress<string>? p)
    {
        await Gate.WaitAsync();
        try
        {
            if (State != TorState.Off) return;
            State = TorState.Starting; Mode = mode; ExitInfo = ""; Set("Starting Tor…", 0);
            _startCts = new CancellationTokenSource();
            lock (LogBuf) LogBuf.Clear();

            var exe = TorExe() ?? throw new InvalidOperationException("Tor isn't downloaded yet.");
            if (mode == "pc")
            {
                if (!TunReady) throw new InvalidOperationException("The whole-PC parts aren't downloaded yet.");
                if (VpnService.ActiveTunnels().Count > 0) throw new InvalidOperationException("Another VPN is on. Turn it off first – two tunnels fighting over the routes would leak traffic.");
                if (!TcpFree(IPAddress.Loopback, 53) || !UdpFree(IPAddress.Loopback, 53))
                    throw new InvalidOperationException("Something else on this PC already answers DNS on 127.0.0.1:53 (another DNS app or VPN), so whole-PC mode can't take over DNS safely.");
            }

            // bridges (for networks that block Tor)
            var bridges = new List<string>();
            string? line1 = null, line2 = null;
            var ptDir = Path.Combine(Path.GetDirectoryName(exe)!, exe == OwnTor ? "pluggable_transports" : "PluggableTransports");
            var ptJson = Path.Combine(ptDir, "pt_config.json");
            string choice = S.TorBridges;
            if (choice != "none")
            {
                if (!File.Exists(ptJson)) throw new InvalidOperationException("Bridges need the official Tor bundle (download Tor here) – the pluggable transports weren't found.");
                var rel = Path.GetRelativePath(Path.GetDirectoryName(exe)!, ptDir); // tor runs with its own folder as working directory
                var (ly, sf, built) = TorConfig.ReadPtConfig(File.ReadAllText(ptJson), rel.Contains(' ') || Path.IsPathRooted(rel) ? ptDir : rel);
                line1 = ly; line2 = sf;
                if (choice == "custom") bridges = TorConfig.ParseCustomBridges(S.TorCustomBridges);
                else if (built.TryGetValue(choice, out var list)) bridges = list;
                if (bridges.Count == 0) throw new InvalidOperationException(choice == "custom" ? "No valid bridge lines were pasted." : $"No built-in {choice} bridges were found.");
                if (mode == "pc" && bridges.Any(b => TorConfig.TransportOf(b) is "snowflake" or "meek" or "meek_lite"))
                    throw new InvalidOperationException("Snowflake and meek bridges reach Tor through big cloud providers whose addresses change all the time, so they can't be kept out of the whole-PC tunnel. Use obfs4 (built-in or your own) for whole-PC mode, or use Browsers & apps mode.");
            }

            // physical connection – Tor itself must keep using it, not the tunnel
            var phys = mode == "pc" ? PhysicalAdapter() ?? throw new InvalidOperationException("No working network connection with a gateway was found.") : default;

            SocksPort = FreePort(9050);
            HttpPort = FreePort(9080 == SocksPort ? 9081 : 9080);
            _controlPort = FreePort(9051 == SocksPort ? 9052 : 9051);
            Directory.CreateDirectory(DataDir);
            var dataFolder = Path.GetDirectoryName(Path.GetDirectoryName(exe)!)!;
            string? geo = Path.Combine(dataFolder, "data", "geoip"), geo6 = Path.Combine(dataFolder, "data", "geoip6");
            if (!File.Exists(geo)) geo = Path.Combine(dataFolder, "Data", "Tor", "geoip");       // Tor Browser's layout
            if (!File.Exists(geo6)) geo6 = Path.Combine(dataFolder, "Data", "Tor", "geoip6");
            if (!File.Exists(geo)) geo = null;
            if (!File.Exists(geo6)) geo6 = null;
            var torrc = TorConfig.BuildTorrc(new TorOptions(DataDir, geo, geo6, SocksPort, HttpPort, _controlPort,
                mode == "pc" ? 53 : null, mode == "pc" ? phys.ip : null, Environment.ProcessId, line1, line2, bridges, S.TorExitCountry));
            var torrcPath = Path.Combine(Root, "torrc");
            File.WriteAllText(torrcPath, torrc);

            // start tor
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var emptyDefaults = Path.Combine(Root, "torrc-defaults");
            File.WriteAllText(emptyDefaults, "# intentionally empty\n");
            var psi = new ProcessStartInfo(exe, $"-f \"{torrcPath}\" --defaults-torrc \"{emptyDefaults}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!, StandardOutputEncoding = Encoding.UTF8,
            };
            _tor = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _tor.OutputDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                Log(e.Data);
                if (TorConfig.ParseBootstrap(e.Data) is { } b)
                {
                    Set($"Connecting to Tor… {b.percent}% – {b.text}", b.percent);
                    if (b.percent >= 100) tcs.TrySetResult(true);
                }
                else if (e.Data.Contains("[err]")) tcs.TrySetException(new InvalidOperationException(e.Data[(e.Data.IndexOf("[err]") + 5)..].Trim()));
                else if (e.Data.Contains("Managed proxy") && (e.Data.Contains("failed") || e.Data.Contains("exited") || e.Data.Contains("Could not launch")))
                    tcs.TrySetException(new InvalidOperationException("The bridge program couldn't start (" + e.Data[(e.Data.IndexOf(']') + 1)..].Trim() + "). Try \"Download Tor\" again, or another bridge type."));
            };
            _tor.ErrorDataReceived += (_, e) => { if (e.Data != null) Log(e.Data); };
            _tor.Exited += (_, _) => tcs.TrySetException(new InvalidOperationException("Tor stopped while connecting. " + LastLines(3)));
            _tor.Start();
            JobObject.Adopt(_tor);
            _tor.BeginOutputReadLine(); _tor.BeginErrorReadLine();
            ActivityLog.Add("Tor", $"Started ({(mode == "pc" ? "whole PC" : "browsers & apps")}, bridges: {choice})");

            var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromMinutes(choice == "none" ? 2 : 4), _startCts.Token).ContinueWith(_ => { }));
            if (_startCts.IsCancellationRequested) throw new OperationCanceledException("Stopped.");
            if (done != tcs.Task) throw new InvalidOperationException(choice == "none"
                ? "Tor couldn't connect in time. If your network blocks Tor, choose a bridge (obfs4 or snowflake) and try again."
                : $"Tor couldn't reach the {choice} bridges in time. Try another bridge type (Snowflake usually gets through), or \"None (direct)\" – most networks don't block Tor at all.");
            await tcs.Task; // rethrows tor's error

            // route traffic into it – back up first, and start the watchdog before changing anything
            S.NetBackup = new NetBackup(); S.Save();
            StartWatchdog();
            if (mode == "proxy") SetSystemProxy();
            else await StartTunnelAsync(phys, bridges, p);

            State = TorState.On;
            Set(mode == "pc" ? "Connected – the whole PC goes through Tor." : "Connected – browsers and apps that use Windows' proxy setting go through Tor.", 100);
            _monitor = new System.Threading.Timer(_ => Monitor(), null, 3000, 3000);
            _ = Task.Run(async () => { ExitInfo = await CheckExitAsync(); Changed?.Invoke(); });
        }
        catch (Exception ex)
        {
            ActivityLog.Add("Tor", "Start failed: " + ex.Message);
            await TeardownAsync();
            State = TorState.Off; Set(ex is OperationCanceledException ? "Tor is off – connecting was stopped." : "Tor is off. " + ex.Message, 0);
            throw;
        }
        finally { Gate.Release(); }
    }

    private static CancellationTokenSource _startCts = new();

    public static async Task StopAsync()
    {
        _startCts.Cancel(); // a connect still in progress gives up at once (it holds the gate until then)
        await Gate.WaitAsync();
        try
        {
            if (State == TorState.Off) return;
            State = TorState.Stopping; Set("Stopping Tor and putting your connection back…");
            await TeardownAsync();
            State = TorState.Off; ExitInfo = ""; Set("Tor is off – you're on your normal connection.", 0);
            ActivityLog.Add("Tor", "Stopped");
        }
        finally { Gate.Release(); }
    }

    /// <summary>Called when PC Optimizer exits: synchronous, so nothing is left pointing at a Tor that's gone.</summary>
    public static void StopForExit()
    {
        if (State == TorState.Off && S.NetBackup == null) return;
        // on a worker thread: blocking the UI thread on code that awaits back onto it would deadlock
        try { Task.Run(TeardownAsync).Wait(TimeSpan.FromSeconds(45)); } catch { }
        State = TorState.Off;
    }

    private static string LastLines(int n)
    {
        var lines = RecentLog().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", lines.TakeLast(n).Select(l => l.Trim()));
    }

    private static void Monitor()
    {
        if (State != TorState.On) return;
        string? why = null;
        if (_tor == null || _tor.HasExited) why = "Tor stopped unexpectedly.";
        else if (Mode == "pc" && (_tun == null || _tun.HasExited)) why = "The whole-PC tunnel stopped unexpectedly.";
        if (why == null) return;
        _ = Task.Run(async () =>
        {
            await StopAsync();
            Set("Tor is off. " + why + " Your connection was put back to normal.", 0);
            Lost?.Invoke(why + " Your PC is back on its normal connection – traffic is NOT going through Tor now.");
        });
    }

    private static async Task TeardownAsync()
    {
        _monitor?.Dispose(); _monitor = null;
        try { await RestoreAsync(S.NetBackup); } catch (Exception ex) { ActivityLog.Add("Tor", "Restore: " + ex.Message); }
        Kill(ref _tun);
        Kill(ref _tor);
        try { _pac?.Stop(); } catch { }
        _pac = null;
        S.NetBackup = null; S.Save();
        Kill(ref _watchdog);
    }

    private static void Kill(ref Process? p)
    {
        try { if (p != null && !p.HasExited) { p.Kill(true); p.WaitForExit(5000); } } catch { }
        p?.Dispose(); p = null;
    }

    private static void StartWatchdog()
    {
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!, $"--net-watchdog {Environment.ProcessId}") { UseShellExecute = false, CreateNoWindow = true };
            _watchdog = Process.Start(psi); // not in the job: it must outlive us to clean up
        }
        catch (Exception ex) { ActivityLog.Add("Tor", "Watchdog: " + ex.Message); }
    }

    /// <summary>Runs in the tiny watchdog process: when PC Optimizer ends without stopping Tor, put proxy and DNS back.</summary>
    public static void RunWatchdog(int parentPid)
    {
        try { using var p = Process.GetProcessById(parentPid); p.WaitForExit(); } catch { }
        var s = AppSettings.Load();
        if (s.NetBackup == null) return; // stopped cleanly
        try { Task.Run(() => RestoreAsync(s.NetBackup)).Wait(TimeSpan.FromMinutes(2)); } catch { }
        s.NetBackup = null; s.Save();
    }

    /// <summary>At start-up: anything left over from a crash or power cut is put back.</summary>
    public static async Task RecoverAsync()
    {
        if (S.NetBackup == null) return;
        ActivityLog.Add("Tor", "Putting back proxy/DNS left over from the last session");
        try { await RestoreAsync(S.NetBackup); } catch (Exception ex) { ActivityLog.Add("Tor", "Recover: " + ex.Message); }
        S.NetBackup = null; S.Save();
    }

    // ---------- mode 1: Windows proxy (PAC) ----------

    private static void SetSystemProxy()
    {
        var pacText = Encoding.ASCII.GetBytes(TorConfig.BuildPac(SocksPort));
        _pac = new TcpListener(IPAddress.Loopback, 0);
        _pac.Start();
        int port = ((IPEndPoint)_pac.LocalEndpoint).Port;
        var listener = _pac;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient c;
                try { c = await listener.AcceptTcpClientAsync(); } catch { return; }
                _ = Task.Run(async () =>
                {
                    using (c)
                    {
                        try
                        {
                            var st = c.GetStream();
                            var buf = new byte[2048];
                            _ = await st.ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
                            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/x-ns-proxy-autoconfig\r\nContent-Length: {pacText.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                            await st.WriteAsync(head); await st.WriteAsync(pacText);
                        }
                        catch { }
                    }
                });
            }
        });

        using var k = Registry.CurrentUser.CreateSubKey(InetKey);
        var b = S.NetBackup!;
        b.ProxyEnable = k.GetValue("ProxyEnable") as int?;
        b.ProxyServer = k.GetValue("ProxyServer") as string;
        b.ProxyOverride = k.GetValue("ProxyOverride") as string;
        b.AutoConfigURL = k.GetValue("AutoConfigURL") as string;
        b.ProxyTouched = true;
        S.Save(); // saved BEFORE the change
        k.SetValue("AutoConfigURL", $"http://127.0.0.1:{port}/tor.pac");
        k.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
        NotifyProxyChanged();
    }

    private const string InetKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOption(IntPtr h, int option, IntPtr buf, int len);
    private static void NotifyProxyChanged()
    {
        try { InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0); InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0); } catch { }
    }

    private static void Restore(RegistryKey k, string name, object? value, RegistryValueKind kind)
    {
        if (value == null) k.DeleteValue(name, false); else k.SetValue(name, value, kind);
    }

    // ---------- mode 2: whole PC ----------

    private record struct Phys(string name, int index, string ip, string gateway);

    private static Phys? PhysicalAdapter()
    {
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces()
                     .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                     .Where(n => !n.Name.Equals(TunName, StringComparison.OrdinalIgnoreCase)))
        {
            var props = n.GetIPProperties();
            var gw = props.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            var ip = props.UnicastAddresses.Select(u => u.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (gw == null || ip == null) continue;
            int idx;
            try { idx = props.GetIPv4Properties().Index; } catch { continue; }
            return new Phys(n.Name, idx, ip.ToString(), gw.ToString());
        }
        return null;
    }

    private static async Task StartTunnelAsync(Phys? physN, List<string> bridges, IProgress<string>? p)
    {
        var phys = physN!.Value;
        Set("Creating the virtual network adapter…");
        var psi = new ProcessStartInfo(Path.Combine(TunDir, "tun2socks.exe"),
            $"-device tun://{TunName} -proxy socks5://127.0.0.1:{SocksPort} -loglevel warning")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = TunDir };
        _tun = new Process { StartInfo = psi };
        _tun.OutputDataReceived += (_, e) => { if (e.Data != null) Log("[tun2socks] " + e.Data); };
        _tun.ErrorDataReceived += (_, e) => { if (e.Data != null) Log("[tun2socks] " + e.Data); };
        _tun.Start();
        JobObject.Adopt(_tun);
        _tun.BeginOutputReadLine(); _tun.BeginErrorReadLine();

        NetworkInterface? tun = null;
        for (int i = 0; i < 40 && tun == null; i++)
        {
            if (_tun.HasExited) throw new InvalidOperationException("The tunnel didn't start. " + LastLines(2));
            await Task.Delay(250);
            tun = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name.Equals(TunName, StringComparison.OrdinalIgnoreCase));
        }
        if (tun == null) throw new InvalidOperationException("Windows didn't create the virtual adapter (Wintun).");

        await Netsh($"interface ipv4 set address name=\"{TunName}\" static {TunIp} 255.255.255.0");
        await Netsh($"interface ipv6 add address interface=\"{TunName}\" address={TunIp6}/64 store=active");

        // bridges are reached directly (by the pluggable transport, which doesn't use Tor's bind address)
        var b = S.NetBackup!;
        foreach (var ip in TorConfig.BridgeIPv4s(bridges))
        {
            b.HostRoutes.Add(ip); S.Save();
            await Netsh($"interface ipv4 add route {ip}/32 interface={phys.index} nexthop={phys.gateway} metric=1 store=active");
        }

        // DNS: every adapter → Tor (so the router's DNS isn't asked directly)
        Set("Pointing Windows' DNS at Tor…");
        await TakeOverDnsAsync();

        // finally the routes that send everything else into the tunnel (more specific than the normal 0.0.0.0/0, so they win)
        await Netsh($"interface ipv4 add route 0.0.0.0/1 interface=\"{TunName}\" nexthop={TunGw} metric=1 store=active", must: true);
        await Netsh($"interface ipv4 add route 128.0.0.0/1 interface=\"{TunName}\" nexthop={TunGw} metric=1 store=active", must: true);
        // IPv6 too – if this PC has IPv6 internet and the routes can't be added, stop rather than leak around Tor
        bool v6 = HasGlobalIPv6();
        await Netsh($"interface ipv6 add route ::/1 interface=\"{TunName}\" metric=1 store=active", must: v6);
        await Netsh($"interface ipv6 add route 8000::/1 interface=\"{TunName}\" metric=1 store=active", must: v6);
        await ProcessRunner.RunAsync("ipconfig", "/flushdns", 15_000);
    }

    private static bool HasGlobalIPv6() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && !n.Name.Equals(TunName, StringComparison.OrdinalIgnoreCase))
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Any(u => u.Address.AddressFamily == AddressFamily.InterNetworkV6 && !u.Address.IsIPv6LinkLocal && !u.Address.IsIPv6SiteLocal
                      && !IPAddress.IsLoopback(u.Address) && (u.Address.GetAddressBytes()[0] & 0xE0) == 0x20); // 2000::/3 = internet

    private static async Task Netsh(string args, bool must = false)
    {
        var r = await ProcessRunner.RunAsync("netsh", args, 20_000);
        Log($"netsh {args} → {r.ExitCode} {r.Output.Trim()}");
        if (must && r.ExitCode != 0) throw new InvalidOperationException($"Windows refused a network change (netsh {args.Split(' ')[0]} … : {r.Output.Trim()}).");
    }

    private static string ReadNameServer(string family, string guid)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{family}\Parameters\Interfaces\{guid}");
            return (k?.GetValue("NameServer") as string ?? "").Trim();
        }
        catch { return ""; }
    }

    private static async Task TakeOverDnsAsync()
    {
        var b = S.NetBackup!;
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces()
                     .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
        {
            b.Dns.Add(new DnsBackup { Name = n.Name, Guid = n.Id, V4 = ReadNameServer("Tcpip", n.Id), V6 = ReadNameServer("Tcpip6", n.Id) });
            S.Save(); // saved BEFORE each change
            await Netsh($"interface ipv4 set dnsservers name=\"{n.Name}\" source=static address=127.0.0.1 register=none validate=no");
            await Netsh($"interface ipv6 set dnsservers name=\"{n.Name}\" source=static address=::1 register=none validate=no");
        }
    }

    private static string[] Split(string list) => list.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Puts back exactly what was saved. Safe to call twice.</summary>
    private static async Task RestoreAsync(NetBackup? b)
    {
        if (b == null) return;
        if (b.ProxyTouched)
        {
            using var k = Registry.CurrentUser.CreateSubKey(InetKey);
            // only undo our own setting – if you changed the proxy yourself meanwhile, leave yours
            var now = k.GetValue("AutoConfigURL") as string;
            if (now == null || now.StartsWith("http://127.0.0.1:", StringComparison.Ordinal) && now.EndsWith("/tor.pac", StringComparison.Ordinal))
            {
                Restore(k, "AutoConfigURL", b.AutoConfigURL, RegistryValueKind.String);
                Restore(k, "ProxyEnable", b.ProxyEnable, RegistryValueKind.DWord);
                Restore(k, "ProxyServer", b.ProxyServer, RegistryValueKind.String);
                Restore(k, "ProxyOverride", b.ProxyOverride, RegistryValueKind.String);
            }
            NotifyProxyChanged();
        }
        foreach (var d in b.Dns)
        {
            if (d.Name.Equals(TunName, StringComparison.OrdinalIgnoreCase)) continue;
            await RestoreFamily("ipv4", d.Name, d.V4);
            await RestoreFamily("ipv6", d.Name, d.V6);
        }
        foreach (var ip in b.HostRoutes) await ProcessRunner.RunAsync("route", "delete " + ip, 10_000);
        if (b.Dns.Count > 0) await ProcessRunner.RunAsync("ipconfig", "/flushdns", 15_000);
    }

    private static async Task RestoreFamily(string fam, string name, string saved)
    {
        var list = Split(saved);
        if (list.Length == 0) { await Netsh($"interface {fam} set dnsservers name=\"{name}\" source=dhcp"); return; }
        await Netsh($"interface {fam} set dnsservers name=\"{name}\" source=static address={list[0]} register=primary validate=no");
        for (int i = 1; i < list.Length; i++) await Netsh($"interface {fam} add dnsservers name=\"{name}\" address={list[i]} index={i + 1} validate=no");
    }

    // ---------- while running ----------

    /// <summary>Asks Tor (through the control port) for fresh circuits – new exit, new IP for new connections.</summary>
    public static async Task<string> NewIdentityAsync()
    {
        if (State != TorState.On) return "Tor isn't on.";
        try
        {
            var cookie = await File.ReadAllBytesAsync(Path.Combine(DataDir, "control_auth_cookie"));
            using var c = new TcpClient();
            await c.ConnectAsync(IPAddress.Loopback, _controlPort);
            var st = c.GetStream();
            var r = new StreamReader(st, Encoding.ASCII);
            async Task<string> Cmd(string s) { var b = Encoding.ASCII.GetBytes(s + "\r\n"); await st.WriteAsync(b); return await r.ReadLineAsync() ?? ""; }
            if (!(await Cmd("AUTHENTICATE " + Convert.ToHexString(cookie))).StartsWith("250")) return "Tor refused the control login.";
            var ans = await Cmd("SIGNAL NEWNYM");
            await Cmd("QUIT");
            if (!ans.StartsWith("250")) return "Tor said: " + ans;
            ActivityLog.Add("Tor", "New identity");
            _ = Task.Run(async () => { await Task.Delay(2000); ExitInfo = await CheckExitAsync(); Changed?.Invoke(); });
            return "New identity: new connections use new Tor circuits (tabs already open may keep the old one – reload them). Tor allows this about every 10 seconds.";
        }
        catch (Exception ex) { return "Couldn't reach Tor's control port: " + ex.Message; }
    }

    /// <summary>Asks check.torproject.org, through Tor, whether the traffic really arrives from Tor and which exit IP sites see.</summary>
    public static async Task<string> CheckExitAsync()
    {
        try
        {
            using var h = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"socks5://127.0.0.1:{SocksPort}"), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(30) };
            var json = await h.GetStringAsync("https://check.torproject.org/api/ip");
            using var d = JsonDocument.Parse(json);
            bool isTor = d.RootElement.TryGetProperty("IsTor", out var t) && t.GetBoolean();
            var ip = d.RootElement.TryGetProperty("IP", out var i) ? i.GetString() : "?";
            return isTor ? $"✔ check.torproject.org confirms you're using Tor – sites see {ip}" : $"✖ check.torproject.org says this is NOT Tor ({ip})";
        }
        catch (Exception ex) { return "Couldn't check with torproject.org: " + ex.Message; }
    }
}
