using PCOptimizer.Helpers;
using System.Diagnostics;
using System.IO;
using System.Net.Http;

namespace PCOptimizer.Services;

/// <summary>
/// Psiphon – a free censorship-circumvention tool from Psiphon Inc. (Toronto). It hides traffic inside
/// SSH / obfuscated protocols and is built to get through blocked networks. PC Optimizer downloads the
/// official Windows client (one exe, no install), checks its digital signature, and starts it as you
/// (not as administrator). Region (country) and L2TP/IPSec mode vs. proxy mode are chosen in Psiphon's own window.
/// </summary>
public static class PsiphonService
{
    public const string DownloadUrl = "https://psiphon.ca/psiphon3.exe";
    public const string PageUrl = "https://psiphon.ca/en/download.html";
    public static readonly string Dir = Path.Combine(TorService.Root, "psiphon");
    public static string OurExe => Path.Combine(Dir, "psiphon3.exe");

    /// <summary>Our copy, or one you already have in Downloads / on the desktop.</summary>
    public static string? Exe
    {
        get
        {
            if (File.Exists(OurExe)) return OurExe;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var p in new[] { Path.Combine(home, "Downloads", "psiphon3.exe"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "psiphon3.exe") })
                if (File.Exists(p)) return p;
            return null;
        }
    }

    public static bool IsRunning
    {
        get { var ps = Process.GetProcessesByName("psiphon3"); var r = ps.Length > 0; foreach (var p in ps) p.Dispose(); return r; }
    }

    public static async Task<string> DownloadAsync(IProgress<string>? p)
    {
        Directory.CreateDirectory(Dir);
        var tmp = OurExe + ".download";
        try
        {
            p?.Report("Downloading Psiphon from psiphon.ca…");
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("PCOptimizer");
                await File.WriteAllBytesAsync(tmp, await http.GetByteArrayAsync(DownloadUrl));
            }
            p?.Report("Checking the digital signature…");
            var (ok, who) = await SignatureAsync(tmp);
            if (!ok || !who.Contains("Psiphon", StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(tmp);
                return $"The download isn't validly signed by Psiphon Inc., so it wasn't kept ({who}). Get it from {PageUrl} instead.";
            }
            File.Move(tmp, OurExe, true);
            ActivityLog.Add("VPN", "Psiphon downloaded (signature OK)");
            return "Psiphon downloaded and checked (signed by Psiphon Inc.). Press Start Psiphon.";
        }
        catch (Exception ex)
        {
            try { File.Delete(tmp); } catch { }
            return $"Couldn't download Psiphon ({ex.Message}). If psiphon.ca is blocked where you are, get it by e-mail: send any message to get@psiphon3.com, or from {PageUrl}.";
        }
    }

    /// <summary>Authenticode check through PowerShell: (valid, signer subject).</summary>
    public static async Task<(bool ok, string who)> SignatureAsync(string file)
    {
        var ps = $"$ProgressPreference='SilentlyContinue'; $s = Get-AuthenticodeSignature -LiteralPath '{file.Replace("'", "''")}'; \"SIG|$($s.Status)|$($s.SignerCertificate.Subject)\"";
        var enc = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(ps));
        var r = await ProcessRunner.RunAsync("powershell", $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {enc}", 60_000);
        var line = r.Output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("SIG|")) ?? "";
        var parts = line.Length > 4 ? line[4..].Split('|', 2) : Array.Empty<string>();
        return parts.Length == 2 ? (parts[0] == "Valid", parts[1]) : (false, r.Output.Trim());
    }

    public static async Task<string> StartAsync()
    {
        if (Exe is not { } exe) return "Download Psiphon first.";
        if (IsRunning) return "Psiphon is already running – its window is in the taskbar / tray.";
        if (TorService.State != TorState.Off && TorService.Mode == "pc")
            return "Tor whole-PC mode is on – stop it first (both would try to carry all traffic).";
        var (ok, who) = await SignatureAsync(exe);
        if (!ok || !who.Contains("Psiphon", StringComparison.OrdinalIgnoreCase))
            return $"{exe} isn't validly signed by Psiphon Inc., so it wasn't started ({who}).";
        UserLaunch.Program(exe, ""); // as you, not as administrator
        for (int i = 0; i < 20 && !IsRunning; i++) await Task.Delay(500);
        ActivityLog.Add("VPN", "Psiphon started");
        return IsRunning
            ? "Psiphon is starting. It connects by itself in a few seconds – choose the country under \"Psiphon Server Region\" in its Settings; for every app (not just browsers) tick Transport Mode → \"Use L2TP/IPSec mode\"."
            : "Psiphon didn't start – try opening it yourself: " + exe;
    }

    /// <summary>Asks Psiphon to close the normal way, so it puts your proxy settings back itself.</summary>
    public static async Task<string> StopAsync()
    {
        var ps = Process.GetProcessesByName("psiphon3");
        if (ps.Length == 0) return "Psiphon isn't running.";
        foreach (var p in ps) { try { p.CloseMainWindow(); } catch { } }
        for (int i = 0; i < 16 && IsRunning; i++) await Task.Delay(500);
        foreach (var p in ps) p.Dispose();
        if (IsRunning) return "Psiphon is still open (it may be minimised to the tray) – right-click its tray icon → Exit, so it restores your proxy settings.";
        ActivityLog.Add("VPN", "Psiphon closed");
        return "Psiphon closed.";
    }

    // ---------- L2TP/IPsec mode ("all apps") helpers ----------

    private const string NatKey = @"SYSTEM\CurrentControlSet\Services\PolicyAgent";
    private const string NatValue = "AssumeUDPEncapsulationContextOnSendRule";
    private static readonly (string Name, string Label)[] L2tpServices =
    {
        ("IKEEXT", "IKE and AuthIP IPsec Keying Modules"), ("PolicyAgent", "IPsec Policy Agent"),
        ("RasMan", "Remote Access Connection Manager"), ("SstpSvc", "Secure Socket Tunneling Protocol"),
    };

    /// <summary>Windows only allows L2TP/IPsec from behind a home router (NAT) with this value set to 2.</summary>
    public static bool NatFixOn
    {
        get { using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(NatKey); return k?.GetValue(NatValue) is int v && v == 2; }
    }

    /// <summary>What stops Psiphon's L2TP/IPsec mode from connecting on this PC (empty = nothing found).</summary>
    public static async Task<List<string>> L2tpProblemsAsync()
    {
        var list = new List<string>();
        foreach (var (name, label) in L2tpServices)
        {
            var qc = await ProcessRunner.RunAsync("sc", $"qc {name}", 10_000);
            if (qc.Output.Contains("DISABLED", StringComparison.OrdinalIgnoreCase)) list.Add($"Windows service \"{label}\" is disabled");
        }
        if (!NatFixOn) list.Add("Windows blocks L2TP/IPsec from behind a home router (NAT) – the setting that allows it is off");
        return list;
    }

    /// <summary>Sets the disabled services back to Windows' default (Manual), starts them, and allows L2TP/IPsec behind a router.</summary>
    public static async Task<string> FixL2tpAsync()
    {
        var done = new List<string>();
        foreach (var (name, label) in L2tpServices)
        {
            var qc = await ProcessRunner.RunAsync("sc", $"qc {name}", 10_000);
            if (qc.Output.Contains("DISABLED", StringComparison.OrdinalIgnoreCase))
            {
                await ProcessRunner.RunAsync("sc", $"config {name} start= demand", 10_000);
                done.Add($"service \"{label}\" set back to Manual");
            }
            await ProcessRunner.RunAsync("sc", $"start {name}", 15_000);
        }
        bool reboot = false;
        if (!NatFixOn)
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(NatKey);
            k.SetValue(NatValue, 2, Microsoft.Win32.RegistryValueKind.DWord);
            done.Add("L2TP/IPsec allowed behind your router (NAT-T)");
            reboot = true;
        }
        ActivityLog.Add("VPN", "L2TP/IPsec fix: " + (done.Count == 0 ? "nothing needed" : string.Join("; ", done)));
        return done.Count == 0 ? "Nothing to fix here – if L2TP/IPsec mode still doesn't connect, your network or router blocks IPsec (UDP 500/4500). Use proxy mode for browsers, or a WireGuard VPN for all apps."
            : "Done: " + string.Join("; ", done) + "." + (reboot ? " RESTART the PC, then turn on L2TP/IPSec mode in Psiphon again." : " Try L2TP/IPSec mode in Psiphon again.");
    }

    public static string UndoL2tpFix()
    {
        using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(NatKey, writable: true);
        k?.DeleteValue(NatValue, false);
        ActivityLog.Add("VPN", "L2TP/IPsec NAT setting removed");
        return "Removed the L2TP/IPsec router setting (back to Windows' default). Restart to apply.";
    }
}
