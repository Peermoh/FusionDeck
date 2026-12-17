using System.Diagnostics;
using System.IO;
using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>One Windows service that starts on its own (Automatic or Automatic (delayed)).</summary>
public sealed class ServiceRow : System.ComponentModel.INotifyPropertyChanged
{
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Description { get; init; } = "";
    public string Category { get; init; } = "";
    public string Company { get; init; } = "";
    public string Exe { get; init; } = "";
    public bool IsMicrosoft { get; init; }
    private string _start = "", _state = "";
    public string StartMode { get => _start; set { _start = value; Changed(); } }   // "Automatic", "Automatic (delayed)", "Manual", "Disabled"
    public string State { get => _state; set { _state = value; Changed(); } }       // "Running", "Stopped"…
    public bool IsRunning => State == "Running";
    public bool CanChange => !IsMicrosoft;
    public string Summary
    {
        get
        {
            var d = Description;
            var cut = d.IndexOf(". ", StringComparison.Ordinal);
            if (cut > 0) d = d[..(cut + 1)];
            return d.Length > 180 ? d[..177] + "…" : d;
        }
    }
    public string Sub => $"{State} · {StartMode} · " + (IsMicrosoft ? "Windows" : Company.Length > 0 ? Company : "unknown maker") + $" · {Name}";
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private void Changed()
    {
        foreach (var p in new[] { nameof(StartMode), nameof(State), nameof(IsRunning), nameof(Sub) })
            PropertyChanged?.Invoke(this, new(p));
    }
}

/// <summary>
/// Services that start automatically, sorted into groups by what they do. Windows' own services are shown but can't be
/// changed here (that's how PCs get broken); other makers' services can be set to Manual / Disabled / Automatic, and
/// every change is remembered so Reset can put it back.
/// </summary>
public static class AutoServices
{
    // ---------- categories ----------

    public static readonly string[] Categories =
    {
        "Security & antivirus", "Updates & installers", "Networking & internet", "VPN & remote access", "Bluetooth & wireless devices",
        "Audio & video", "Graphics & display", "Printing & scanning", "Storage, disks & backup", "Cloud & sync",
        "Laptop & hardware utilities", "Power, battery & thermals", "Gaming", "Sign-in, accounts & passwords",
        "Telemetry & diagnostics", "Search & indexing", "Time, location & sensors", "Apps & Store", "Virtualization & developer tools",
        "Core Windows", "Other",
    };

    /// <summary>Windows services whose name alone says what they are.</summary>
    private static readonly Dictionary<string, string> ByName = new(StringComparer.OrdinalIgnoreCase)
    {
        // core
        ["RpcSs"] = "Core Windows", ["RpcEptMapper"] = "Core Windows", ["DcomLaunch"] = "Core Windows", ["PlugPlay"] = "Core Windows",
        ["EventLog"] = "Core Windows", ["Schedule"] = "Core Windows", ["Power"] = "Power, battery & thermals", ["SENS"] = "Core Windows",
        ["gpsvc"] = "Core Windows", ["CryptSvc"] = "Security & antivirus", ["BFE"] = "Security & antivirus", ["Winmgmt"] = "Core Windows",
        ["Themes"] = "Core Windows", ["FontCache"] = "Core Windows", ["SysMain"] = "Core Windows", ["ShellHWDetection"] = "Core Windows",
        ["CoreMessagingRegistrar"] = "Core Windows", ["StateRepository"] = "Apps & Store", ["SystemEventsBroker"] = "Core Windows",
        ["TimeBrokerSvc"] = "Core Windows", ["BrokerInfrastructure"] = "Core Windows", ["LSM"] = "Sign-in, accounts & passwords",
        ["ProfSvc"] = "Sign-in, accounts & passwords", ["SamSs"] = "Sign-in, accounts & passwords", ["KeyIso"] = "Sign-in, accounts & passwords",
        ["VaultSvc"] = "Sign-in, accounts & passwords", ["UserManager"] = "Sign-in, accounts & passwords", ["Netlogon"] = "Sign-in, accounts & passwords",
        ["WbioSrvc"] = "Sign-in, accounts & passwords", ["NgcSvc"] = "Sign-in, accounts & passwords", ["NgcCtnrSvc"] = "Sign-in, accounts & passwords",
        ["wlidsvc"] = "Sign-in, accounts & passwords", ["TokenBroker"] = "Sign-in, accounts & passwords",
        ["DispBrokerDesktopSvc"] = "Graphics & display", ["DisplayEnhancementService"] = "Graphics & display", ["UdkUserSvc"] = "Core Windows",
        ["CDPSvc"] = "Core Windows", ["CDPUserSvc"] = "Core Windows", ["WpnService"] = "Core Windows", ["WpnUserService"] = "Core Windows",
        ["camsvc"] = "Apps & Store", ["AppXSvc"] = "Apps & Store", ["ClipSVC"] = "Apps & Store", ["InstallService"] = "Apps & Store",
        ["TabletInputService"] = "Core Windows", ["TextInputManagementService"] = "Core Windows", ["webthreatdefusersvc"] = "Security & antivirus",
        ["StorSvc"] = "Storage, disks & backup", ["VSS"] = "Storage, disks & backup", ["defragsvc"] = "Storage, disks & backup", ["sdrsvc"] = "Storage, disks & backup",
        ["DiagTrack"] = "Telemetry & diagnostics", ["DPS"] = "Telemetry & diagnostics", ["WdiServiceHost"] = "Telemetry & diagnostics",
        ["WdiSystemHost"] = "Telemetry & diagnostics", ["WerSvc"] = "Telemetry & diagnostics", ["PcaSvc"] = "Telemetry & diagnostics",
        ["diagsvc"] = "Telemetry & diagnostics", ["dmwappushservice"] = "Telemetry & diagnostics",
        ["WSearch"] = "Search & indexing", ["W32Time"] = "Time, location & sensors", ["lfsvc"] = "Time, location & sensors",
        ["SensorService"] = "Time, location & sensors", ["SensrSvc"] = "Time, location & sensors", ["tzautoupdate"] = "Time, location & sensors",
        ["Spooler"] = "Printing & scanning", ["stisvc"] = "Printing & scanning", ["Fax"] = "Printing & scanning",
        ["Audiosrv"] = "Audio & video", ["AudioEndpointBuilder"] = "Audio & video", ["FrameServer"] = "Audio & video",
        ["bthserv"] = "Bluetooth & wireless devices", ["BTAGService"] = "Bluetooth & wireless devices", ["BthAvctpSvc"] = "Bluetooth & wireless devices",
        ["wuauserv"] = "Updates & installers", ["BITS"] = "Updates & installers", ["UsoSvc"] = "Updates & installers", ["WaaSMedicSvc"] = "Updates & installers",
        ["TrustedInstaller"] = "Updates & installers", ["msiserver"] = "Updates & installers", ["DoSvc"] = "Updates & installers",
        ["WinDefend"] = "Security & antivirus", ["mpssvc"] = "Security & antivirus", ["SecurityHealthService"] = "Security & antivirus",
        ["wscsvc"] = "Security & antivirus", ["Sense"] = "Security & antivirus", ["WdNisSvc"] = "Security & antivirus", ["SgrmBroker"] = "Security & antivirus",
        ["Dnscache"] = "Networking & internet", ["Dhcp"] = "Networking & internet", ["NlaSvc"] = "Networking & internet", ["netprofm"] = "Networking & internet",
        ["nsi"] = "Networking & internet", ["Wcmsvc"] = "Networking & internet", ["WlanSvc"] = "Networking & internet", ["LanmanWorkstation"] = "Networking & internet",
        ["LanmanServer"] = "Networking & internet", ["iphlpsvc"] = "Networking & internet", ["WinHttpAutoProxySvc"] = "Networking & internet",
        ["lmhosts"] = "Networking & internet", ["FDResPub"] = "Networking & internet", ["SSDPSRV"] = "Networking & internet", ["NcbService"] = "Networking & internet",
        ["Dot3svc"] = "Networking & internet", ["DusmSvc"] = "Networking & internet", ["NetSetupSvc"] = "Networking & internet",
        ["RasMan"] = "VPN & remote access", ["IKEEXT"] = "VPN & remote access", ["PolicyAgent"] = "VPN & remote access", ["SstpSvc"] = "VPN & remote access",
        ["TermService"] = "VPN & remote access", ["SessionEnv"] = "VPN & remote access", ["UmRdpService"] = "VPN & remote access", ["WinRM"] = "VPN & remote access",
        ["RemoteRegistry"] = "VPN & remote access", ["sshd"] = "VPN & remote access",
        ["vmms"] = "Virtualization & developer tools", ["vmcompute"] = "Virtualization & developer tools", ["LxssManager"] = "Virtualization & developer tools",
        ["XblAuthManager"] = "Gaming", ["XblGameSave"] = "Gaming", ["XboxNetApiSvc"] = "Gaming", ["XboxGipSvc"] = "Gaming", ["BcastDVRUserService"] = "Gaming",
    };

    /// <summary>Keyword rules, checked in order (makers' own services usually name themselves well).</summary>
    private static readonly (string Category, string Pattern)[] Rules =
    {
        ("VPN & remote access", @"\b(vpn|wireguard|openvpn|tor|psiphon|proton|nord|expressvpn|surfshark|mullvad|teamviewer|anydesk|rustdesk|parsec|vnc|remote desktop|remote access|ssh)\b"),
        ("Security & antivirus", @"antivirus|anti-virus|malware|defender|firewall|kaspersky|avast|\bavg\b|norton|mcafee|eset|bitdefender|sophos|trend micro|webroot|threat|security"),
        ("Gaming", @"\b(steam|epic games|battle\.net|blizzard|origin|ea app|ubisoft|uplay|riot|vanguard|easyanticheat|battleye|xbox|gaming|game)\b"),
        ("Graphics & display", @"nvidia|geforce|radeon|amd external events|\bamd\b.*(graphics|display)|intel.*graphics|igfx|display"),
        ("Audio & video", @"audio|sound|realtek.*(hd|audio)|nahimic|dolby|\bdts\b|waves|maxx|camera|webcam|video|media"),
        ("Bluetooth & wireless devices", @"bluetooth|\bbth|wireless (mouse|keyboard)|unifying|logi"),
        ("Printing & scanning", @"print|spool|scan|epson|canon|brother|\bhp\b.*(print|scan)|lexmark|xerox"),
        ("Cloud & sync", @"onedrive|dropbox|google drive|drivefs|icloud|mega|nextcloud|sync|cloud"),
        ("Storage, disks & backup", @"backup|restore|disk|storage|volume|raid|rapid storage|\brst\b|nvme|ssd|samsung magician|acronis|macrium|shadow"),
        ("Power, battery & thermals", @"power|battery|thermal|\bfan\b|dynamic tuning|dptf|energy|charging"),
        ("Laptop & hardware utilities", @"asus|armoury|\brog\b|atk|myasus|\bmsi\b|dell|lenovo|vantage|\bhp\b|acer|razer|synapse|corsair|icue|steelseries|logitech|g hub|synaptics|elan|hotkey|thunderbolt|management engine|\bmei\b|\blms\b|\bjhi\b|chipset|sensor|rgb|hardware"),
        ("Updates & installers", @"update|updater|installer|patch|maintenance"),
        ("Telemetry & diagnostics", @"telemetry|diagnostic|crash|error report|feedback|analytics|usage data|experience improvement"),
        ("Networking & internet", @"network|internet|\bdns\b|dhcp|wi-?fi|wlan|ethernet|\blan\b|killer|smart byte|proxy|tcp|router"),
        ("Sign-in, accounts & passwords", @"password|credential|sign-?in|logon|account|biometric|fingerprint|face|hello|vault|keychain|1password|bitwarden|lastpass|dashlane"),
        ("Search & indexing", @"search|index"),
        ("Time, location & sensors", @"\btime\b|clock|location|geoloc|sensor"),
        ("Virtualization & developer tools", @"hyper-v|virtual|vmware|virtualbox|docker|wsl|sql|mysql|postgres|mongo|redis|node|java|jenkins|\bgit\b|apache|nginx|iis|web server"),
        ("Apps & Store", @"store|appx|license|app readiness"),
    };

    public static string Categorize(string name, string display, string description, string company)
    {
        if (ByName.TryGetValue(name, out var c)) return c;
        // per-user services are "Name_1a2b3c": look up the template name
        var baseName = Regex.Replace(name, @"_[0-9a-f]{4,8}$", "", RegexOptions.IgnoreCase);
        if (ByName.TryGetValue(baseName, out c)) return c;
        var text = $"{name} {display} {company} {description}".ToLowerInvariant();
        // judge by the name first (descriptions mention lots of things), then the whole text
        var nameText = $"{name} {display} {company}".ToLowerInvariant();
        foreach (var (cat, pat) in Rules) if (Regex.IsMatch(nameText, pat, RegexOptions.IgnoreCase)) return cat;
        foreach (var (cat, pat) in Rules) if (Regex.IsMatch(text, pat, RegexOptions.IgnoreCase)) return cat;
        return company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) ? "Core Windows" : "Other";
    }

    // ---------- listing ----------

    private static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

    /// <summary>The program behind a service ("C:\…\x.exe" -k … → path; svchost services → their DLL).</summary>
    private static string ExeOf(string name, string pathName)
    {
        var p = pathName.Trim();
        string exe = p.StartsWith('"') ? p[1..Math.Max(1, p.IndexOf('"', 1))] : Regex.Match(p, @"^.*?\.exe", RegexOptions.IgnoreCase).Value;
        if (exe.Length == 0) exe = p.Split(' ')[0];
        exe = Environment.ExpandEnvironmentVariables(exe);
        if (Path.GetFileName(exe).Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}\Parameters");
                if (k?.GetValue("ServiceDll") is string dll) return Environment.ExpandEnvironmentVariables(dll);
            }
            catch { }
        }
        return exe;
    }

    private static string CompanyOf(string file)
    {
        try { return File.Exists(file) ? (FileVersionInfo.GetVersionInfo(file).CompanyName ?? "").Trim() : ""; } catch { return ""; }
    }

    /// <summary>Every service set to start automatically (plus any that we changed, so you can change them back).</summary>
    public static List<ServiceRow> List()
    {
        var ours = AppSettings.Current.ServicesChangedByUs.Select(x => x.Split('|')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = new List<ServiceRow>();
        using var s = new ManagementObjectSearcher("SELECT Name, DisplayName, Description, StartMode, State, PathName FROM Win32_Service");
        foreach (ManagementObject o in s.Get())
            using (o)
            {
                var name = o["Name"]?.ToString() ?? "";
                var mode = o["StartMode"]?.ToString() ?? "";
                if (!mode.Equals("Auto", StringComparison.OrdinalIgnoreCase) && !ours.Contains(name)) continue;
                bool delayed = false;
                try
                {
                    using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
                    delayed = k?.GetValue("DelayedAutostart") is int dv && dv == 1;
                }
                catch { }
                var exe = ExeOf(name, o["PathName"]?.ToString() ?? "");
                var company = CompanyOf(exe);
                bool ms = company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)
                          || (company.Length == 0 && exe.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase));
                var display = o["DisplayName"]?.ToString() ?? name;
                var desc = o["Description"]?.ToString() ?? "";
                list.Add(new ServiceRow
                {
                    Name = name, DisplayName = display, Description = desc, Exe = exe, Company = company, IsMicrosoft = ms,
                    Category = Categorize(name, display, desc, company),
                    StartMode = ModeText(mode, delayed), State = o["State"]?.ToString() ?? "",
                });
            }
        return list.OrderBy(r => Array.IndexOf(Categories, r.Category)).ThenBy(r => r.IsMicrosoft).ThenBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string ModeText(string wmi, bool delayed) => wmi.ToLowerInvariant() switch
    {
        "auto" => delayed ? "Automatic (delayed)" : "Automatic",
        "manual" => "Manual",
        "disabled" => "Disabled",
        _ => wmi,
    };

    // ---------- changes (other makers' services only) ----------

    /// <summary>mode: "auto", "delayed-auto", "demand" (Manual) or "disabled".</summary>
    public static async Task<string?> SetStartAsync(ServiceRow r, string mode)
    {
        if (r.IsMicrosoft) return "Windows' own services aren't changed here.";
        var before = r.StartMode switch { "Automatic (delayed)" => "delayed-auto", "Manual" => "demand", "Disabled" => "disabled", _ => "auto" };
        var res = await ProcessRunner.RunAsync("sc.exe", $"config \"{r.Name}\" start= {mode}");
        if (res.ExitCode != 0) return res.Output.Trim();
        var s = AppSettings.Current;
        // remember the ORIGINAL start type (first change only), so Reset puts back what you had
        if (!s.ServicesChangedByUs.Any(x => x.StartsWith(r.Name + "|", StringComparison.OrdinalIgnoreCase)))
            s.ServicesChangedByUs.Add($"{r.Name}|{before}");
        var orig = s.ServicesChangedByUs.First(x => x.StartsWith(r.Name + "|", StringComparison.OrdinalIgnoreCase)).Split('|')[1];
        if (orig == mode) s.ServicesChangedByUs.RemoveAll(x => x.StartsWith(r.Name + "|", StringComparison.OrdinalIgnoreCase));
        s.Save();
        r.StartMode = mode switch { "delayed-auto" => "Automatic (delayed)", "demand" => "Manual", "disabled" => "Disabled", _ => "Automatic" };
        ActivityLog.Add("Services", $"{r.DisplayName} ({r.Name}): start type → {r.StartMode}");
        return null;
    }

    public static async Task<string?> RunAsync(ServiceRow r, bool start)
    {
        if (r.IsMicrosoft) return "Windows' own services aren't changed here.";
        var res = await ProcessRunner.RunAsync("sc.exe", $"{(start ? "start" : "stop")} \"{r.Name}\"", 60_000);
        await Task.Delay(1500);
        try
        {
            using var s = new ManagementObjectSearcher($"SELECT State FROM Win32_Service WHERE Name='{r.Name.Replace("'", "''")}'");
            foreach (ManagementObject o in s.Get()) using (o) r.State = o["State"]?.ToString() ?? r.State;
        }
        catch { }
        ActivityLog.Add("Services", $"{(start ? "Started" : "Stopped")} {r.DisplayName}");
        return res.ExitCode == 0 || (start ? r.State == "Running" : r.State == "Stopped") ? null : res.Output.Trim();
    }

    /// <summary>Reset: every service we changed goes back to its original start type.</summary>
    public static async Task<int> RestoreAllAsync()
    {
        var s = AppSettings.Current;
        int n = 0;
        foreach (var e in s.ServicesChangedByUs.ToList())
        {
            var f = e.Split('|');
            if (f.Length != 2) continue;
            var r = await ProcessRunner.RunAsync("sc.exe", $"config \"{f[0]}\" start= {f[1]}");
            if (r.ExitCode == 0) n++;
        }
        s.ServicesChangedByUs.Clear();
        s.Save();
        return n;
    }
}
