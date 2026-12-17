using System.IO;
using System.Net.Http;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

public record WgTunnel(string Name, bool Running, string Endpoint = "", string Country = "")
{
    public string Text => $"{Name}  ·  {(Running ? "Connected" : "Off")}" +
                          (Country.Length > 0 ? $"  ·  🌍 {Country}" : "") + (Endpoint.Length > 0 ? $"  ·  server {Endpoint}" : "");
}

/// <summary>
/// Real VPN through WireGuard: import a provider's .conf file (Proton VPN – free plan included –, Mullvad, IVPN, your own server…)
/// and connect / disconnect it from PC Optimizer. The tunnel itself is run by the official WireGuard service.
/// </summary>
public static class WireGuardService
{
    public static readonly string ConfDir = Path.Combine(TorService.Root, "wg");
    public const string InstallerUrl = "https://download.wireguard.com/windows-client/wireguard-installer.exe";
    private static AppSettings S => AppSettings.Current;

    public static string? Exe => VpnService.WireGuardPath();

    private static string ConfPath(string name) => Path.Combine(ConfDir, name + ".conf");

    /// <summary>WireGuard app's own config folder (Program Files\WireGuard\Data\Configurations); only Administrators can read it.</summary>
    private static string? AppConfDir => Exe is { } wg ? Path.Combine(Path.GetDirectoryName(wg)!, "Data", "Configurations") : null;

    /// <summary>
    /// Puts a copy where the WireGuard app looks, so the tunnel also shows in its Tunnels list.
    /// WireGuard encrypts a .conf dropped there into .conf.dpapi (tied to this PC) the next time it lists tunnels.
    /// </summary>
    private static void ShowInWireGuardApp(string name)
    {
        try
        {
            if (AppConfDir is not { } dir || !File.Exists(ConfPath(name))) return;
            if (File.Exists(Path.Combine(dir, name + ".conf.dpapi")) || File.Exists(Path.Combine(dir, name + ".conf"))) return;
            Directory.CreateDirectory(dir);
            File.Copy(ConfPath(name), Path.Combine(dir, name + ".conf"));
        }
        catch (Exception ex) { ActivityLog.Add("VPN", $"Couldn't add {name} to the WireGuard app's list: {ex.Message}"); }
    }

    private static void HideFromWireGuardApp(string name)
    {
        if (AppConfDir is not { } dir) return;
        foreach (var f in new[] { name + ".conf", name + ".conf.dpapi" })
            try { File.Delete(Path.Combine(dir, f)); } catch { }
    }

    /// <summary>Downloads the official installer, checks it's signed by WireGuard LLC, then runs it.</summary>
    public static async Task<string> InstallAsync(IProgress<string>? p)
    {
        var dir = Path.Combine(TorService.Root, "download");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "wireguard-installer.exe");
        p?.Report("Downloading WireGuard from download.wireguard.com…");
        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("PCOptimizer");
            await File.WriteAllBytesAsync(file, await http.GetByteArrayAsync(InstallerUrl));
        }
        p?.Report("Checking the digital signature…");
        var ps = $"$ProgressPreference='SilentlyContinue'; $s = Get-AuthenticodeSignature -LiteralPath '{file.Replace("'", "''")}'; \"SIG|$($s.Status)|$($s.SignerCertificate.Subject)\"";
        var enc = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(ps));
        var r = await ProcessRunner.RunAsync("powershell", $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {enc}", 60_000);
        // only our own marked line counts – PowerShell may print other things (progress, warnings) around it
        var line = r.Output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("SIG|")) ?? "";
        var parts = line.Length > 4 ? line[4..].Split('|', 2) : Array.Empty<string>();
        if (parts.Length != 2 || parts[0] != "Valid" || !parts[1].Contains("WireGuard LLC", StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(file); } catch { }
            return "The download isn't validly signed by WireGuard LLC, so it wasn't run. (" + (line.Length > 0 ? line[4..] : r.Output.Trim()) + ")";
        }
        p?.Report("Signature OK (WireGuard LLC) – installing…");
        var run = await ProcessRunner.RunAsync(file, "", 600_000);
        ActivityLog.Add("VPN", $"WireGuard installer exit {run.ExitCode}");
        try { File.Delete(file); } catch { }
        return Exe != null ? "WireGuard is installed." : "The installer finished, but WireGuard wasn't found – try again or install it from wireguard.com.";
    }

    /// <summary>Copies a .conf into PC Optimizer's folder (readable only by Administrators and SYSTEM, since it holds the private key).</summary>
    public static async Task<string> ImportAsync(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return "File not found.";
        if (info.Length > 64_000) return "That file is too big to be a WireGuard config.";
        var text = await File.ReadAllTextAsync(path);
        var problems = TorConfig.CheckWireGuardConf(text);
        if (problems.Count > 0) return "This doesn't look like a complete WireGuard config: " + string.Join(", ", problems) + ".";
        var name = TorConfig.WireGuardName(info.Name);
        Directory.CreateDirectory(ConfDir);
        await ProcessRunner.RunAsync("icacls", $"\"{ConfDir}\" /inheritance:r /grant:r *S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)F", 20_000);
        await File.WriteAllTextAsync(ConfPath(name), text);
        if (!S.WgTunnels.Contains(name, StringComparer.OrdinalIgnoreCase)) { S.WgTunnels.Add(name); S.Save(); }
        ShowInWireGuardApp(name);
        ActivityLog.Add("VPN", $"Imported WireGuard tunnel {name}");
        return $"Imported \"{name}\". You can delete the original file now – PC Optimizer keeps its own protected copy.";
    }

    /// <summary>Imports one .conf, several, or a .zip of them (Mullvad and others give one zip with a config per server).</summary>
    public static async Task<string> ImportManyAsync(IEnumerable<string> paths)
    {
        int ok = 0; var fails = new List<string>();
        foreach (var path in paths)
        {
            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var tmp = Path.Combine(Path.GetTempPath(), "pco-wg-" + Guid.NewGuid().ToString("N")[..8]);
                try
                {
                    Directory.CreateDirectory(tmp);
                    using var zip = System.IO.Compression.ZipFile.OpenRead(path);
                    foreach (var en in zip.Entries.Where(en => en.Name.EndsWith(".conf", StringComparison.OrdinalIgnoreCase) && en.Length is > 0 and < 64_000).Take(500))
                    {
                        var f = Path.Combine(tmp, Path.GetFileName(en.Name)); // file name only: never write outside tmp
                        System.IO.Compression.ZipFileExtensions.ExtractToFile(en, f, true);
                        var r = await ImportAsync(f);
                        if (r.StartsWith("Imported")) ok++; else fails.Add($"{en.Name}: {r}");
                    }
                }
                catch (Exception ex) { fails.Add($"{Path.GetFileName(path)}: {ex.Message}"); }
                finally { try { Directory.Delete(tmp, true); } catch { } }
            }
            else
            {
                var r = await ImportAsync(path);
                if (r.StartsWith("Imported")) ok++; else fails.Add($"{Path.GetFileName(path)}: {r}");
            }
        }
        var msg = ok == 0 ? "Nothing imported." : $"Imported {ok} tunnel{(ok == 1 ? "" : "s")} – pick a country under \"Connect by country\".";
        if (fails.Count > 0) msg += "  Skipped: " + string.Join("; ", fails.Take(3)) + (fails.Count > 3 ? $" (+{fails.Count - 3} more)" : "");
        return msg;
    }

    /// <summary>Round-trip time to a tunnel's server in ms (ICMP ping; null if it doesn't answer pings).</summary>
    public static async Task<long?> PingAsync(string endpoint)
    {
        try
        {
            var host = endpoint.StartsWith('[') ? endpoint[1..endpoint.IndexOf(']')]
                : endpoint.Count(c => c == ':') == 1 ? endpoint[..endpoint.LastIndexOf(':')] : endpoint;
            using var p = new System.Net.NetworkInformation.Ping();
            var r = await p.SendPingAsync(host, 1200);
            return r.Status == System.Net.NetworkInformation.IPStatus.Success ? r.RoundtripTime : null;
        }
        catch { return null; }
    }

    public static async Task<bool> IsRunningAsync(string name)
    {
        var r = await ProcessRunner.RunAsync("sc", $"query \"WireGuardTunnel${name}\"", 10_000);
        return r.Output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<List<WgTunnel>> TunnelsAsync()
    {
        var list = new List<WgTunnel>();
        foreach (var n in S.WgTunnels.ToList())
        {
            if (!File.Exists(ConfPath(n))) { S.WgTunnels.Remove(n); continue; }
            bool running = await IsRunningAsync(n);
            if (running) ShowInWireGuardApp(n);
            var (ep, country) = await EndpointCountryAsync(n);
            list.Add(new WgTunnel(n, running, ep, country));
        }
        return list;
    }

    /// <summary>The tunnel's server (Endpoint line) and which country it's in (offline database; host names are looked up in DNS).</summary>
    public static async Task<(string endpoint, string country)> EndpointCountryAsync(string name)
    {
        try
        {
            var line = File.ReadLines(ConfPath(name)).Select(l => l.Trim())
                           .FirstOrDefault(l => l.StartsWith("Endpoint", StringComparison.OrdinalIgnoreCase) && l.Contains('='));
            if (line == null) return ("", "");
            var ep = line[(line.IndexOf('=') + 1)..].Trim();
            var host = ep.StartsWith('[') ? ep[1..ep.IndexOf(']')] : ep.Contains(':') && ep.Count(c => c == ':') == 1 ? ep[..ep.LastIndexOf(':')] : ep;
            if (host.EndsWith("cloudflareclient.com", StringComparison.OrdinalIgnoreCase) || host.StartsWith("162.159."))
                return (ep, "nearest Cloudflare location (WARP has no country choice)");
            if (!System.Net.IPAddress.TryParse(host, out var ip))
            {
                using var cts = new CancellationTokenSource(3000);
                var addrs = await System.Net.Dns.GetHostAddressesAsync(host, cts.Token);
                ip = addrs.FirstOrDefault();
            }
            if (ip == null) return (ep, "");
            GeoIp.EnsureLoaded();
            for (int i = 0; i < 30 && GeoIp.Downloaded && !GeoIp.Ready; i++) await Task.Delay(100);
            var c = GeoIp.Describe(ip);
            return (ep, c.Length > 0 ? c : GeoIp.Downloaded ? "" : "country: download the database in App Firewall");
        }
        catch { return ("", ""); }
    }

    public static async Task<string> ConnectAsync(string name)
    {
        if (Exe is not { } wg) return "WireGuard isn't installed yet.";
        if (TorService.State != TorState.Off && TorService.Mode == "pc") return "Tor whole-PC mode is on – stop it first (two tunnels at once would leak traffic).";
        ShowInWireGuardApp(name); // tunnels imported by older versions show up in the WireGuard app too
        var r = await ProcessRunner.RunAsync(wg, $"/installtunnelservice \"{ConfPath(name)}\"", 60_000);
        for (int i = 0; i < 20 && !await IsRunningAsync(name); i++) await Task.Delay(500);
        bool ok = await IsRunningAsync(name);
        ActivityLog.Add("VPN", $"WireGuard {name}: connect exit {r.ExitCode}, running {ok}");
        return ok ? $"Connected to {name} (WireGuard)." : $"WireGuard couldn't start {name}. {r.Output.Trim()}";
    }

    public static async Task<string> DisconnectAsync(string name)
    {
        if (Exe is not { } wg) return "WireGuard isn't installed.";
        var r = await ProcessRunner.RunAsync(wg, $"/uninstalltunnelservice \"{name}\"", 60_000);
        ActivityLog.Add("VPN", $"WireGuard {name}: disconnect exit {r.ExitCode}");
        return await IsRunningAsync(name) ? $"Couldn't disconnect {name}: {r.Output.Trim()}" : $"Disconnected {name}.";
    }

    public static async Task<string> RemoveAsync(string name)
    {
        if (await IsRunningAsync(name)) await DisconnectAsync(name);
        try { File.Delete(ConfPath(name)); } catch { }
        HideFromWireGuardApp(name);
        S.WgTunnels.RemoveAll(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)); S.Save();
        return $"Removed {name}.";
    }

    /// <summary>For reset / exit: disconnect every tunnel PC Optimizer started.</summary>
    public static async Task<List<string>> DisconnectAllAsync()
    {
        var r = new List<string>();
        foreach (var t in await TunnelsAsync()) if (t.Running) r.Add(await DisconnectAsync(t.Name));
        return r;
    }
}
