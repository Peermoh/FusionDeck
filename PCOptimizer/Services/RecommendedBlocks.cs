using System.IO;
using Microsoft.Win32;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>A Windows service or program that can be cut off from the internet without breaking Windows.</summary>
public sealed class RecBlock : System.ComponentModel.INotifyPropertyChanged
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Why { get; init; } = "";
    public string Breaks { get; init; } = "";
    public bool Safe { get; init; }                   // true: nothing you'd notice stops working
    public List<(string Service, string Program)> Targets { get; init; } = new();
    public string Level => Safe ? "Recommended" : "Optional";
    public string What => string.Join(", ", Targets.Select(t => t.Service.Length > 0 ? $"service {t.Service}" : Path.GetFileName(t.Program)));
    private bool _blocked;
    public bool Blocked { get => _blocked; set { _blocked = value; foreach (var p in new[] { nameof(Blocked), nameof(StateText), nameof(ButtonText) }) PropertyChanged?.Invoke(this, new(p)); } }
    public string StateText => Blocked ? "⛔ Blocked" : "Allowed";
    public string ButtonText => Blocked ? "Allow again" : "Block";
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// "Recommended to block" for the App Firewall: Windows' telemetry and extras that phone home but that you don't need,
/// blocked from the internet with Windows Firewall rules (per service where they run inside svchost). Nothing is
/// disabled or deleted – the service still runs, it just can't reach the internet – and each one can be allowed again.
/// Rules are named "PCOptimizer Block rec-…", so the App Firewall's off switch and Reset cover them too.
/// Not on the list on purpose: Windows Update, Defender, SmartScreen, time sync, DNS/DHCP, sign-in and Store – blocking
/// those makes the PC less safe or breaks things.
/// </summary>
public static class RecommendedBlocks
{
    private static string Sys(string exe) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), exe);
    private static string WinDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    private static List<RecBlock> Catalogue() => new()
    {
        new() { Id = "telemetry", Title = "Windows telemetry (Connected User Experiences and Telemetry)", Safe = true,
            Why = "Sends usage and diagnostic data to Microsoft.", Breaks = "Nothing you'd notice. Windows may show 'diagnostic data' as limited.",
            Targets = { ("DiagTrack", ""), ("dmwappushservice", "") } },
        new() { Id = "compattel", Title = "Compatibility & device census telemetry", Safe = true,
            Why = "CompatTelRunner and DeviceCensus collect app-compatibility and hardware inventory data for Microsoft.", Breaks = "Nothing you'd notice.",
            Targets = { ("", Sys("CompatTelRunner.exe")), ("", Sys("DeviceCensus.exe")) } },
        new() { Id = "wer", Title = "Windows Error Reporting uploads", Safe = true,
            Why = "Uploads crash reports and memory dumps to Microsoft.", Breaks = "Crash reports stay on the PC (you can still view them in Reliability Monitor); Microsoft doesn't get them.",
            Targets = { ("WerSvc", ""), ("", Sys("wermgr.exe")), ("", Sys("WerFault.exe")) } },
        new() { Id = "nvtelemetry", Title = "NVIDIA telemetry (older drivers)", Safe = true,
            Why = "NVIDIA's telemetry container (only on older drivers).", Breaks = "Nothing – graphics drivers and the NVIDIA app keep working.",
            Targets = { ("NvTelemetryContainer", "") } },
        new() { Id = "retaildemo", Title = "Retail demo service", Safe = true,
            Why = "Only used for shop display PCs.", Breaks = "Nothing.",
            Targets = { ("RetailDemo", "") } },
        new() { Id = "insider", Title = "Windows Insider service", Safe = true,
            Why = "Talks to the Windows Insider programme.", Breaks = "Only matters if you're a Windows Insider (preview builds).",
            Targets = { ("wisvc", "") } },
        new() { Id = "search-web", Title = "Bing web results in Start search", Safe = false,
            Why = "Start-menu search sends what you type to Bing to show web results and 'search highlights'.",
            Breaks = "Start search shows only results from your PC (apps, files, settings) – faster and private, but no web results.",
            Targets = { ("", Path.Combine(WinDir, @"SystemApps\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\SearchHost.exe")),
                        ("", Path.Combine(WinDir, @"SystemApps\Microsoft.Windows.Search_cw5n1h2txyewy\SearchApp.exe")) } },
        new() { Id = "maps", Title = "Offline maps downloads", Safe = false,
            Why = "Downloads and updates maps in the background for the Maps app.", Breaks = "The Windows Maps app can't download offline maps.",
            Targets = { ("MapsBroker", "") } },
        new() { Id = "location", Title = "Location lookups (Geolocation service)", Safe = false,
            Why = "Looks up where you are (from nearby Wi-Fi) for apps and Windows.",
            Breaks = "Apps can't find your location, and 'Set time zone automatically' stops working when you travel.",
            Targets = { ("lfsvc", "") } },
        new() { Id = "xbox", Title = "Xbox services", Safe = false,
            Why = "Xbox sign-in, cloud saves and multiplayer networking.", Breaks = "The Xbox app, Game Pass PC games, cloud saves and Game Bar's social features.",
            Targets = { ("XblAuthManager", ""), ("XblGameSave", ""), ("XboxNetApiSvc", "") } },
    };

    private static bool Exists((string Service, string Program) t) =>
        t.Service.Length > 0 ? Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{t.Service}") is { } k && Close(k) : File.Exists(t.Program);
    private static bool Close(RegistryKey k) { k.Dispose(); return true; }

    private static string Rule(RecBlock b, (string Service, string Program) t) =>
        $"PCOptimizer Block rec-{b.Id}-" + (t.Service.Length > 0 ? t.Service : Path.GetFileNameWithoutExtension(t.Program));

    /// <summary>The items that exist on this PC, with whether they're blocked now.</summary>
    public static async Task<List<RecBlock>> ListAsync()
    {
        var list = await Task.Run(() => Catalogue()
            .Select(b => new RecBlock { Id = b.Id, Title = b.Title, Why = b.Why, Breaks = b.Breaks, Safe = b.Safe, Targets = b.Targets.Where(Exists).ToList() })
            .Where(b => b.Targets.Count > 0).ToList());
        var ours = AppSettings.Current.RecommendedBlocked;
        foreach (var b in list)
        {
            if (!ours.Contains(b.Id)) continue;
            // check the rule is really there (it may have been deleted in Windows Firewall)
            var r = await ProcessRunner.RunAsync("netsh", $"advfirewall firewall show rule name=\"{Rule(b, b.Targets[0])}\"");
            b.Blocked = r.ExitCode == 0;
        }
        return list;
    }

    public static async Task<string?> SetAsync(RecBlock b, bool block)
    {
        foreach (var t in b.Targets)
        {
            var name = Rule(b, t);
            await ProcessRunner.RunAsync("netsh", $"advfirewall firewall delete rule name=\"{name}\"");
            if (!block) continue;
            var target = t.Service.Length > 0 ? $"service=\"{t.Service}\"" : $"program=\"{t.Program}\"";
            var r = await ProcessRunner.RunAsync("netsh", $"advfirewall firewall add rule name=\"{name}\" dir=out action=block {target} enable=yes profile=any");
            if (r.ExitCode != 0) return r.Output.Trim();
        }
        var s = AppSettings.Current;
        s.RecommendedBlocked.Remove(b.Id);
        if (block) s.RecommendedBlocked.Add(b.Id);
        s.Save();
        b.Blocked = block;
        ActivityLog.Add("App Firewall", (block ? "Blocked from the internet: " : "Allowed again: ") + b.Title);
        return null;
    }

    /// <summary>Reset: remove every recommended-block rule.</summary>
    public static async Task<int> UnblockAllAsync()
    {
        int n = 0;
        foreach (var b in Catalogue().Where(b => AppSettings.Current.RecommendedBlocked.Contains(b.Id)))
            foreach (var t in b.Targets)
                if ((await ProcessRunner.RunAsync("netsh", $"advfirewall firewall delete rule name=\"{Rule(b, t)}\"")).ExitCode == 0) n++;
        AppSettings.Current.RecommendedBlocked.Clear();
        AppSettings.Current.Save();
        return n;
    }
}
