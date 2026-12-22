using System.IO;
using System.Security.Cryptography;
using System.Windows.Threading;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>
/// simplewall-style "ask again when something changes":
///  • an allowed app's program file is replaced (update, patch, tampering) → asked again,
///    unless it's still signed by the same publisher (optional, on by default);
///  • an allowed app connects to a country it never used before → asked again (optional, off by default).
/// The program file is checked cheaply (size + date) every 30 s; it's only hashed when that changes.
/// </summary>
public static class AppChangeWatch
{
    private static DispatcherTimer? _timer;
    private static bool _busy;
    private static readonly HashSet<string> Refreshing = new(StringComparer.OrdinalIgnoreCase);

    public static void Start()
    {
        if (_timer != null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _timer.Tick += async (_, _) => await PCOptimizer.Helpers.SafeTick.Run("App changes", CheckAsync);
        _timer.Start();
        _ = CheckAsync();
    }

    public static void Stop() { _timer?.Stop(); _timer = null; }

    private record Fp(long Size, DateTime Time, string Hash);
    private record Result(NetApp App, Fp Now, string Signer, bool Baseline);

    private static Fp? Fingerprint(string path, bool hash)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return null;
            string h = "";
            if (hash)
            {
                using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                h = Convert.ToHexString(SHA256.HashData(f));
            }
            return new Fp(fi.Length, fi.LastWriteTimeUtc, h);
        }
        catch { return null; }
    }

    /// <summary>Publisher of a validly signed program ("" when unsigned or the signature isn't valid).</summary>
    public static async Task<string> SignerAsync(string path)
    {
        var ps = $"$ProgressPreference='SilentlyContinue'; $s = Get-AuthenticodeSignature -LiteralPath '{path.Replace("'", "''")}'; \"SIG|$($s.Status)|$($s.SignerCertificate.Subject)\"";
        var r = await ProcessRunner.RunAsync("powershell", $"-NoProfile -NonInteractive -Command \"{ps.Replace("\"", "\\\"")}\"", 30_000);
        var line = r.Output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("SIG|")) ?? "";
        var parts = line.Split('|');
        if (parts.Length < 3 || !parts[1].Equals("Valid", StringComparison.OrdinalIgnoreCase)) return "";
        // "CN=Google LLC, O=Google LLC, L=…" → "Google LLC"
        var cn = parts[2].Split(',').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("CN=", StringComparison.OrdinalIgnoreCase));
        return cn != null ? cn[3..].Trim('"') : parts[2].Trim();
    }

    private static async Task CheckAsync()
    {
        var s = AppSettings.Current;
        if (_busy || !s.AppFirewallOn || !s.AskIfProgramChanges) return;
        _busy = true;
        try
        {
            var apps = s.NetApps.Where(a => a.Allowed && a.Decided && !a.IsWindows && !a.TemporaryBlock
                                           && a.Path.Contains('\\')).ToList();
            lock (Refreshing) apps.RemoveAll(a => Refreshing.Contains(a.Path));
            var results = await Task.Run(async () =>
            {
                var list = new List<Result>();
                int baselines = 0;
                foreach (var a in apps)
                {
                    if (a.FileHash.Length == 0)
                    {
                        if (baselines >= 3) continue; // learn a few per round so start-up stays light
                        var fp0 = Fingerprint(a.Path, hash: true);
                        if (fp0 == null) continue;
                        baselines++;
                        list.Add(new Result(a, fp0, await SignerAsync(a.Path), true));
                        continue;
                    }
                    var quick = Fingerprint(a.Path, hash: false);
                    if (quick == null || (quick.Size == a.FileSize && quick.Time == a.FileTime)) continue; // unchanged (or uninstalled)
                    var fp = Fingerprint(a.Path, hash: true);
                    if (fp == null) continue;
                    list.Add(new Result(a, fp, fp.Hash == a.FileHash ? a.Signer : await SignerAsync(a.Path), false));
                }
                return list;
            });

            bool save = false;
            foreach (var r in results)
            {
                var a = r.App;
                if (r.Baseline || r.Now.Hash == a.FileHash)
                {
                    Store(a, r.Now, r.Signer); save = true;
                    continue;
                }
                if (s.TrustSamePublisher && a.Signer.Length > 0 && r.Signer.Equals(a.Signer, StringComparison.OrdinalIgnoreCase))
                {
                    Store(a, r.Now, r.Signer); save = true;
                    ConnectionLog.Add(a, $"Program updated – still signed by {r.Signer}, kept allowed");
                    continue;
                }
                string why = a.Signer.Length == 0 && r.Signer.Length == 0 ? "The program file changed since you allowed it (it isn't signed, so we can't tell who changed it)."
                           : r.Signer.Length == 0 ? $"The program file changed and is NO LONGER SIGNED (it was signed by {a.Signer})."
                           : a.Signer.Length == 0 ? $"The program file changed since you allowed it (now signed by {r.Signer})."
                           : $"The program file changed and the PUBLISHER CHANGED: was {a.Signer}, now {r.Signer}.";
                if (s.HoldNewApps) await NetworkGuard.BlockUntilAnsweredAsync(a);
                else a.Decided = false;
                a.AskReason = "⚠ " + why;
                a.LastDestination = "";
                save = true;
                ConnectionLog.Add(a, "Program file changed – " + (s.HoldNewApps ? "blocked until you answer" : "asking you again"));
                ActivityLog.Add("App Firewall", $"{a.Path} changed since it was allowed – asking again");
                NetworkGuard.AskAgain(a);
            }
            if (save) { s.Save(); NetworkGuard.RaiseChanged(); }
        }
        catch (Exception ex) { ActivityLog.Add("App Firewall", "Change check error: " + ex.Message); }
        finally { _busy = false; }
    }

    private static void Store(NetApp a, Fp fp, string signer)
    {
        a.FileSize = fp.Size; a.FileTime = fp.Time; a.FileHash = fp.Hash; a.Signer = signer;
    }

    /// <summary>You allowed the app (again): the program as it is now becomes the one you trust.</summary>
    public static void Remember(NetApp a)
    {
        if (!a.Path.Contains('\\')) return;
        lock (Refreshing) if (!Refreshing.Add(a.Path)) return;
        _ = Task.Run(async () =>
        {
            var fp = Fingerprint(a.Path, hash: true);
            var signer = fp == null ? "" : await SignerAsync(a.Path);
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                lock (Refreshing) Refreshing.Remove(a.Path);
                if (fp != null) { Store(a, fp, signer); AppSettings.Current.Save(); }
            });
        });
    }

    // ---------- new country ----------

    /// <summary>Called (from any thread) for each new destination an app connects to.</summary>
    public static void SeenCountry(string path, string cc, string destination)
    {
        if (cc.Length != 2 || !AppSettings.Current.AskNewCountry || !AppSettings.Current.AppFirewallOn) return;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            var s = AppSettings.Current;
            var a = s.NetApps.FirstOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (a == null || !a.Allowed || !a.Decided || a.IsWindows || a.Countries.Contains(cc)) return;
            bool first = a.Countries.Count == 0;
            var before = string.Join(", ", a.Countries.Select(GeoIp.Name));
            a.Countries.Add(cc); // so it's asked once per new country
            if (first) { s.Save(); return; } // the first country it uses is just learned
            a.Decided = false;
            a.AskReason = $"🌍 It's connecting to a NEW COUNTRY: {GeoIp.Name(cc)}. Before it only used: {before}.";
            a.LastDestination = destination;
            s.Save();
            ConnectionLog.Add(a, $"New country {GeoIp.Name(cc)} – asking you (still allowed while you decide)");
            NetworkGuard.AskAgain(a);
            NetworkGuard.RaiseChanged();
        });
    }
}

/// <summary>Master switch: FusionDeck's App Firewall on, or off so only Windows Firewall's own rules apply.</summary>
public static class AppFirewall
{
    public static bool On => AppSettings.Current.AppFirewallOn;

    /// <summary>Starts monitoring at start-up (only when the App Firewall is on).</summary>
    public static void StartAll()
    {
        if (!On) return;
        NetworkGuard.Start();
        StrictFirewall.Start(); // strict mode: blocked attempts from Windows' log → popups
        AppChangeWatch.Start();
    }

    public static async Task<string> SetAsync(bool on, IProgress<string>? progress = null)
    {
        var s = AppSettings.Current;
        if (on == s.AppFirewallOn) return "";
        if (!on)
        {
            NetworkGuard.Stop(); AppChangeWatch.Stop();
            if (s.FirewallStrict)
            {
                s.StrictBeforeOff = true;
                await StrictFirewall.DisableAsync(progress);
            }
            progress?.Report("Turning off FusionDeck's block rules…");
            await ProcessRunner.RunAsync("powershell", "-NoProfile -NonInteractive -Command \"Get-NetFirewallRule -DisplayName 'PCOptimizer Block *' -ErrorAction SilentlyContinue | Disable-NetFirewallRule\"", 180_000);
            s.AppFirewallOn = false;
            s.Save();
            ActivityLog.Add("App Firewall", "Turned off – only Windows Firewall's own rules apply");
            NetworkGuard.RaiseChanged();
            return "App Firewall is off. Your block rules are kept but switched off, there are no popups, and Windows Firewall works on its own as normal. Turn it back on any time to restore them.";
        }
        progress?.Report("Turning FusionDeck's block rules back on…");
        await ProcessRunner.RunAsync("powershell", "-NoProfile -NonInteractive -Command \"Get-NetFirewallRule -DisplayName 'PCOptimizer Block *' -ErrorAction SilentlyContinue | Enable-NetFirewallRule\"", 180_000);
        s.AppFirewallOn = true;
        s.Save();
        string extra = "";
        if (s.StrictBeforeOff)
        {
            s.StrictBeforeOff = false; s.Save();
            extra = " " + await StrictFirewall.EnableAsync(progress);
        }
        StartAll();
        ActivityLog.Add("App Firewall", "Turned on");
        NetworkGuard.RaiseChanged();
        return "App Firewall is on again: your block rules are back and new apps are asked about." + extra;
    }
}
