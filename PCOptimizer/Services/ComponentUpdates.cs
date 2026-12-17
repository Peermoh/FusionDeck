using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace PCOptimizer.Services;

/// <summary>One downloaded part PC Optimizer uses (Tor, WireGuard, …) and whether a newer one is out.</summary>
public class Component
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Installed { get; set; } = "";
    public string Latest { get; set; } = "";
    public bool Present { get; set; }
    public bool UpdateAvailable { get; set; }
    public bool CanUpdateHere { get; set; }
    public string How { get; set; } = "";       // how this part gets updated
    public string Error { get; set; } = "";

    public string Title => Name + (Present ? $"  {Installed}".TrimEnd() : "  (not installed)");
    public string Status => !Present ? "Not installed – nothing to update"
        : Error.Length > 0 ? "Couldn't check: " + Error
        : UpdateAvailable ? $"⬆ Update available: {Latest}"
        : Latest.Length > 0 ? $"✔ Up to date ({Latest} is the newest)" : "✔ Up to date";
    public bool ShowUpdate => Present && UpdateAvailable && CanUpdateHere;
}

/// <summary>
/// Checks the official sources for newer versions of the parts PC Optimizer downloads, and updates them with the
/// same checks as the first download (Tor: SHA-256 from torproject.org's list; WireGuard: signed by WireGuard LLC;
/// Psiphon: signed by Psiphon Inc. and it also updates itself; country database: monthly file from DB-IP).
/// Only parts that are installed are checked, and only these official sites are contacted.
/// </summary>
public static class ComponentUpdates
{
    public static event Action<List<Component>>? UpdatesFound;

    public static async Task<List<Component>> CheckAsync()
    {
        var list = new List<Component>();
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PCOptimizer");

        // ---- Tor ----
        var tor = new Component { Id = "tor", Name = "Tor (Tor Project)", CanUpdateHere = true,
            How = "Downloaded from dist.torproject.org and checked against its published SHA-256 list. Stop Tor before updating." };
        var torExe = TorService.TorExe();
        tor.Present = torExe != null && torExe == TorService.OwnTor;
        if (torExe != null && torExe != TorService.OwnTor) { tor.Present = true; tor.CanUpdateHere = false; tor.Installed = "(from Tor Browser)"; tor.How = "Comes from your Tor Browser – Tor Browser updates itself."; }
        if (tor.Present && tor.CanUpdateHere)
        {
            var vf = Path.Combine(TorService.BundleDir, "version.txt");
            tor.Installed = File.Exists(vf) ? File.ReadAllText(vf).Trim() : "";
            try
            {
                tor.Latest = TorConfig.NewestVersion(await http.GetStringAsync(TorConfig.DistRoot)) ?? "";
                tor.UpdateAvailable = tor.Latest.Length > 0 && Newer(tor.Latest, tor.Installed);
            }
            catch (Exception ex) { tor.Error = Short(ex); }
        }
        list.Add(tor);

        // ---- WireGuard ----
        var wg = new Component { Id = "wireguard", Name = "WireGuard (WireGuard LLC)", CanUpdateHere = true,
            How = "Official installer from download.wireguard.com, run only if signed by WireGuard LLC. WireGuard's own window also offers updates. Tunnels reconnect by themselves." };
        if (WireGuardService.Exe is { } wgExe)
        {
            wg.Present = true;
            wg.Installed = Clean(FileVersionInfo.GetVersionInfo(wgExe).ProductVersion);
            try
            {
                var sig = await http.GetStringAsync("https://download.wireguard.com/windows-client/latest.sig");
                var m = Regex.Match(sig, @"wireguard-amd64-(\d+(?:\.\d+){1,3})\.msi");
                wg.Latest = m.Success ? m.Groups[1].Value : "";
                wg.UpdateAvailable = wg.Latest.Length > 0 && Newer(wg.Latest, wg.Installed);
            }
            catch (Exception ex) { wg.Error = Short(ex); }
        }
        list.Add(wg);

        // ---- Psiphon ----
        var psi = new Component { Id = "psiphon", Name = "Psiphon (Psiphon Inc.)", CanUpdateHere = true,
            How = "Psiphon updates itself while it runs. \"Update\" here downloads the newest copy again (signature checked). Close Psiphon first." };
        if (PsiphonService.Exe is { } pExe)
        {
            psi.Present = true;
            psi.Installed = Clean(FileVersionInfo.GetVersionInfo(pExe).FileVersion);
            // psiphon.ca publishes no version number; offer a fresh copy if ours is older than 60 days
            var age = DateTime.Now - File.GetLastWriteTime(pExe);
            psi.UpdateAvailable = pExe == PsiphonService.OurExe && age.TotalDays > 60;
            psi.Latest = psi.UpdateAvailable ? $"newer copy (yours is {age.TotalDays:0} days old)" : "";
        }
        list.Add(psi);

        // ---- country database ----
        var geo = new Component { Id = "geoip", Name = "Country database (DB-IP Lite)", CanUpdateHere = true,
            How = "A new edition comes out every month; PC Optimizer refreshes it by itself when it's over 40 days old." };
        if (GeoIp.FileDate is { } d)
        {
            geo.Present = true;
            geo.Installed = d.ToString("MMMM yyyy");
            geo.UpdateAvailable = (DateTime.Now - d).TotalDays > 35;
            geo.Latest = geo.UpdateAvailable ? DateTime.Now.ToString("MMMM yyyy") + " edition" : "";
        }
        list.Add(geo);

        // ---- tun2socks / wintun (Tor whole-PC mode) ----
        list.Add(new Component
        {
            Id = "tun", Name = "Whole-PC Tor driver (tun2socks + Wintun)", Present = TorService.TunReady, Installed = TorService.TunReady ? "pinned version" : "",
            How = "Fixed versions with known checksums, built into PC Optimizer – they change only with a new PC Optimizer version (these parts rarely change).",
        });

        // ---- PC Optimizer itself ----
        var ver = typeof(ComponentUpdates).Assembly.GetName().Version;
        list.Add(new Component
        {
            Id = "app", Name = "PC Optimizer", Present = true, Installed = ver == null ? "" : $"{ver.Major}.{ver.Minor}.{ver.Build}",
            How = "PC Optimizer has no update server (it doesn't phone home). New versions come as a new zip – run the new PCOptimizer.exe and your settings, vault and passwords are kept.",
        });

        AppSettings.Current.LastComponentCheck = DateTime.Now;
        AppSettings.Current.Save();
        return list;
    }

    /// <summary>Updates one part with the same checks as its first download.</summary>
    public static async Task<string> UpdateAsync(Component c, IProgress<string>? p)
    {
        switch (c.Id)
        {
            case "tor":
                if (TorService.State != TorState.Off) return "Stop Tor first (Tor tab → Stop), then update.";
                return await TorService.DownloadTorAsync(p);
            case "wireguard":
                return await WireGuardService.InstallAsync(p);
            case "psiphon":
                if (PsiphonService.IsRunning) return "Close Psiphon first, then update.";
                return await PsiphonService.DownloadAsync(p);
            case "geoip":
                return await GeoIp.DownloadAsync();
            default:
                return c.How;
        }
    }

    /// <summary>Weekly background check (only when switched on): a tray message when something can be updated; the country database is refreshed silently.</summary>
    public static void StartAuto()
    {
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        async void Tick()
        {
            var s = AppSettings.Current;
            if (!s.AutoCheckComponents || (DateTime.Now - s.LastComponentCheck).TotalDays < 7) return;
            try
            {
                var list = await CheckAsync();
                var geo = list.FirstOrDefault(c => c.Id == "geoip");
                if (geo is { Present: true } && GeoIp.FileDate is { } d && (DateTime.Now - d).TotalDays > 40) { await GeoIp.DownloadAsync(); geo.UpdateAvailable = false; }
                var due = list.Where(c => c.ShowUpdate).ToList();
                if (due.Count > 0) UpdatesFound?.Invoke(due);
            }
            catch (Exception ex) { ActivityLog.Add("Updates", ex.Message); }
        }
        t.Tick += (_, _) => Tick();
        t.Start();
        _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => System.Windows.Application.Current.Dispatcher.BeginInvoke(Tick));
    }

    private static bool Newer(string latest, string installed)
    {
        if (installed.Length == 0) return true;
        return Version.TryParse(Pad(latest), out var a) && Version.TryParse(Pad(installed), out var b) ? a > b : !latest.Equals(installed, StringComparison.OrdinalIgnoreCase);
    }

    private static string Pad(string v) { v = Clean(v); return v.Count(ch => ch == '.') == 0 ? v + ".0" : v; }
    private static string Clean(string? v) => Regex.Match(v ?? "", @"\d+(?:\.\d+){0,3}").Value;
    private static string Short(Exception ex) => ex is TaskCanceledException ? "no answer (timeout)" : ex.Message;
}
