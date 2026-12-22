using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PCOptimizer.Services;

public class NetApp
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsWindows { get; set; }
    public bool Allowed { get; set; } = true;
    public bool Decided { get; set; }
    public bool TemporaryBlock { get; set; } // "Block" without "remember": lifted when FusionDeck restarts
    public DateTime FirstSeen { get; set; } = DateTime.Now;
    /// <summary>Where it last tried to connect (for the popup; not saved).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string LastDestination { get; set; } = "";
    /// <summary>Why we're asking again (program changed / new country); shown in the popup, not saved.</summary>
    public string AskReason { get; set; } = "";
    // fingerprint of the program file when you allowed it (simplewall-style "ask again if the program changes")
    public long FileSize { get; set; }
    public DateTime FileTime { get; set; }
    public string FileHash { get; set; } = "";
    public string Signer { get; set; } = "";
    /// <summary>Countries (2-letter codes) this app has connected to since you allowed it.</summary>
    public List<string> Countries { get; set; } = new();
    /// <summary>Countries seen in the connection log (filled by the App Firewall page, not saved).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public List<string> SeenCountries { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public string CountriesText
    {
        get
        {
            var all = Countries.Concat(SeenCountries).Where(c => c.Length > 0 && c != "LAN").Distinct().ToList();
            if (all.Count == 0) return "";
            var names = all.Take(4).Select(c => $"{c} {PCOptimizer.Services.GeoIp.Name(c)}");
            return "Connects to: " + string.Join(" · ", names) + (all.Count > 4 ? $" +{all.Count - 4} more" : "");
        }
    }
    [System.Text.Json.Serialization.JsonIgnore] public bool HasCountries => CountriesText.Length > 0;
}

/// <summary>User settings, stored as JSON in %LocalAppData%\PCOptimizer\settings.json.</summary>
public class AppSettings
{
    public static readonly string Folder = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCOptimizer");
    private static readonly string FilePath = System.IO.Path.Combine(Folder, "settings.json");

    public static AppSettings Current { get; private set; } = Load();

    // general
    public bool FileReviewOnAC {get;set;}
    public bool AutoFileReview {get;set;}
    public DateTime LastFileReviewUtc {get;set;}
    public List<string> KnownGamePaths {get;set;}=new();
    public bool LaunchProfilesEnabled {get;set;}=true;
    public bool RunInBackground { get; set; } = true;
    public bool AutoStart { get; set; }
    public bool TrayHintShown { get; set; }
    public bool ClickThroughHintShown { get; set; }

    /// <summary>Startup entries FusionDeck turned off (hive|key|value), so a reset re-enables exactly those.</summary>
    public List<string> StartupDisabledByUs { get; set; } = new();

    // gadget
    public bool GadgetVisible { get; set; } = true;
    public double GadgetLeft { get; set; } = -1;
    public double GadgetTop { get; set; } = -1;
    public bool GadgetClickThrough { get; set; }
    /// <summary>Weekly check of torproject.org / wireguard.com / psiphon.ca for newer versions of the downloaded parts.</summary>
    public bool AutoCheckComponents { get; set; } = true;
    public DateTime LastComponentCheck { get; set; }
    /// <summary>"FusionDeck" submenu in Explorer's right-click menu, and which actions it shows.</summary>
    public bool ShellMenuOn { get; set; }
    public List<string> ShellMenuItems { get; set; } = new() { "shred", "vault", "hash", "scan", "net", "clean", "dns", "gadget", "explorer", "open" };
    /// <summary>Gadget slid to the screen edge as a small tab.</summary>
    public bool? GadgetDockRight { get; set; }
    public bool GadgetCollapsed { get; set; }
    public double GadgetExpandedLeft { get; set; } = -1;
    /// <summary>Gadget width in full mode (drag its right edge; kept between 200 and 460).</summary>
    public double GadgetWidth { get; set; } = 250;
    /// <summary>Compact gadget: one slim line of icons and values, no labels, bars or buttons.</summary>
    public bool GadgetCompact { get; set; }
    public string GadgetSkin { get; set; } = ""; // "" = same as the app
    /// <summary>Gadget size, 0.8–1.8 (Ctrl + wheel on the gadget, its edge grip in compact mode, or Settings).</summary>
    public double GadgetScale { get; set; } = 1.0;
    /// <summary>Gadget glass look: blurred see-through background (Windows acrylic) that firms up under the mouse.</summary>
    public bool AccessAlerts {get;set;}
    public bool HistoryEnabled {get;set;}
    public bool BagEnabled {get;set;}
    public bool QuietEnabled {get;set;}
    public int QuietFrom {get;set;}=22*60;
    public int QuietTo {get;set;}=7*60;
    public int QuietRestoreFan {get;set;}=-1;
    public int QuietRestoreHz {get;set;}
    public bool QuietRestoreGpu {get;set;}
    public bool TrackImpact {get;set;}
    public bool MoodRing {get;set;}
    public List<Guid> CreatedPlans {get;set;}=new();
    public string MoodSurface {get;set;}="Border";
    public bool GadgetGlass { get; set; } = true;
    /// <summary>Gadget shows every reading instead of the chosen list.</summary>
    public bool GadgetExpanded { get; set; }
    /// <summary>Ring gauges (CPU, memory, temperature) at the top of the full gadget.</summary>
    public bool GadgetGauges { get; set; } = true;
    /// <summary>Gadget fan drawings keep spinning while other apps are in front (costs a little power and heat).</summary>
    public bool GadgetAnimatedFans { get; set; }
    /// <summary>Show the second (GPU) fan in the gadget; it's also hidden by itself when the laptop reports none.</summary>
    /// <summary>Second fan in the gadget. Off by default (new name, so older "on" settings don't bring it back);
    /// it only shows when the laptop reports a GPU fan at all.</summary>
    public bool GadgetShowGpuFan { get; set; }
    /// <summary>Lightweight gadget: plain background, no gauges or spinning, updates every 3 s.</summary>
    public bool GadgetLite { get; set; }
    /// <summary>Simple mode: the tray icon, hotkey and app start open the small settings panel instead of the full app.</summary>
    public bool SimpleStart { get; set; }
    /// <summary>Size of the slid-away edge tab, 0.8–2.2.</summary>
    public double GadgetTabScale { get; set; } = 1.0;
    /// <summary>What the slid-away edge tab shows (cpu, ram, temp, gpu, fans, net, battery, clock).</summary>
    public List<string> GadgetTabItems { get; set; } = new() { "cpu", "temp" };
    /// <summary>Dashboard shows the three big gauges (Cockpit style) in every skin.</summary>
    public bool HomeGauges { get; set; } = true;
    /// <summary>Size of text and icons in the main window, 0.9–1.5 (Ctrl + plus / minus / 0).</summary>
    public double UiScale { get; set; } = 1.0;
    /// <summary>Menu pane open (labels) or closed (icons only), per skin; missing = the skin's default.</summary>
    public Dictionary<string, bool> NavPaneOpen { get; set; } = new();
    /// <summary>Insights: rules switched off with "Never" or in the rules list.</summary>
    public List<string> InsightsOff { get; set; } = new();
    /// <summary>Insights: a note dismissed with "Not now" stays hidden until this time.</summary>
    public Dictionary<string, DateTime> InsightsSnoozed { get; set; } = new();
    /// <summary>Home "Reviewed – hide until something changes": key → signature of what was shown; it shows again when the signature changes.</summary>
    public Dictionary<string, string> InsightsReviewed { get; set; } = new();
    /// <summary>After sleep, check whether the fan stopped while the CPU is warm and re-apply your own fan mode (off until you turn it on).</summary>
    public bool FanWakeCheck { get; set; }
    /// <summary>App lock: salted PBKDF2 hash of the optional window password (empty = no lock).</summary>
    public string AppLockHash { get; set; } = "";
    public string AppLockSalt { get; set; } = "";
    /// <summary>Lock again whenever the window is closed to the tray (otherwise only once per start).</summary>
    public bool AppLockOnHide { get; set; } = true;

    // hotkeys
    public string HotkeyGadget { get; set; } = "Ctrl+Alt+G";
    public string HotkeyOpen { get; set; } = "Ctrl+Alt+O";
    public string HotkeyVault { get; set; } = "Ctrl+Alt+Shift+V";
    public string HotkeyClickThrough { get; set; } = "Ctrl+Alt+T";

    // network guard
    public bool NetworkGuardEnabled { get; set; } = true;
    /// <summary>Block a new (non-Windows) app the moment it's seen, until you answer the popup.</summary>
    public bool HoldNewApps { get; set; } = true;
    /// <summary>What happens if the popup isn't answered in time: "block" (until restart) or "allow" (this time).</summary>
    public string NoAnswerAction { get; set; } = "block";
    public int AskTimeoutSeconds { get; set; } = 120;
    public bool NetworkBaselineDone { get; set; }
    /// <summary>Log every new destination (source → destination, country) apps connect to.</summary>
    public bool LogDestinations { get; set; } = true;
    /// <summary>Features pinned to the Dashboard (titles from FeatureIndex).</summary>
    public List<string> PinnedFeatures { get; set; } = new() { "Junk cleaner", "Battery charge limit", "Game FPS counter", "Live connections" };
    /// <summary>Strict mode: Windows Firewall blocks all outgoing traffic except allowed apps; blocked attempts ask you.</summary>
    public bool FirewallStrict { get; set; }
    /// <summary>Strict mode: Windows' own programs are allowed automatically when they first try.</summary>
    public bool StrictAllowWindows { get; set; } = true;
    /// <summary>Strict mode turned on the "Filtering Platform Connection" failure audit (so we turn it off again).</summary>
    public bool StrictAuditByUs { get; set; }
    public bool AppFirewallOn { get; set; } = true;
    public bool AskIfProgramChanges { get; set; } = true;
    public bool TrustSamePublisher { get; set; } = true;
    public bool AskNewCountry { get; set; }
    public bool StrictBeforeOff { get; set; }
    /// <summary>Services whose start type FusionDeck changed: "name|original" (sc start= value), for Reset.</summary>
    public List<string> ServicesChangedByUs { get; set; } = new();
    public bool StartupTasksLearned { get; set; }
    /// <summary>Recommended-to-block items (RecommendedBlocks ids) that FusionDeck blocked.</summary>
    public List<string> RecommendedBlocked { get; set; } = new();
    /// <summary>"wfp" = strict mode uses our own Windows Filtering Platform filters; "" = Windows Firewall rules (older method).</summary>
    public string StrictEngine { get; set; } = "";
    /// <summary>Use the older Windows Firewall rules method for strict mode even if WFP works.</summary>
    public bool StrictClassic { get; set; }
    /// <summary>Programs that have a WFP allow filter (so they can all be removed again).</summary>
    public List<string> WfpPaths { get; set; } = new();
    public List<NetApp> NetApps { get; set; } = new();

    // fans / thermals
    public int AsusFanMode { get; set; } = -1;          // -1 = leave as the BIOS has it
    /// <summary>"modes" (Silent/Balanced/Turbo only), "bios" (write the curve to the BIOS), "direct" (app drives the fans); "" = pick per model.</summary>
    public string AsusFanMethod { get; set; } = "";
    public bool AsusCustomCurves { get; set; }
    /// <summary>CPU curve offset kept while FusionDeck runs (0 = stock). Set only after a passed light-load check.</summary>
    public int CurveKeptOffset { get; set; }
    /// <summary>CPU boost during the last undervolt test / check: 1 on, 0 off, -1 not recorded (older tests).</summary>
    public int CurveTestBoost { get; set; } = -1;
    public int[] AsusCpuCurve { get; set; } = Array.Empty<int>();
    public int[] AsusGpuCurve { get; set; } = Array.Empty<int>();
    public string DellThermalMode { get; set; } = "Optimized";
    public bool ThermalGuardEnabled { get; set; }
    public int ThermalThreshold { get; set; } = 85;
    /// <summary>CPU top speed cap in MHz (0 = none) and turbo off, applied to the active power plan.</summary>
    public Guid CpuLimitPlan {get;set;}
    public bool CpuStateAssist {get;set;}
    public int CpuMaxMhz { get; set; }
    /// <summary>Highest CPU clock Windows has reported with turbo on (0 = not seen yet); hides speed choices the CPU can't reach.</summary>
    public int CpuPeakMhz { get; set; }
    public bool CpuBoostOff { get; set; }
    /// <summary>The plan's own PROCFREQMAX/PROCFREQMAX1/PERFBOOSTMODE values (AC,DC each) before we changed them.</summary>
    public string CpuLimitOriginal { get; set; } = "";
    /// <summary>ASUS NVIDIA temperature target °C / dynamic boost W (0 = laptop default); NVIDIA clock cap MHz (0 = none).</summary>
    public int GpuTempTarget { get; set; }
    public int GpuDynamicBoost { get; set; }
    public int GpuMaxClock { get; set; }
    /// <summary>ASUS page: CPU power limits in W (0 = firmware's), keyboard level (-1 = untouched), auto GPU / refresh rate.</summary>
    public int AsusSpl { get; set; }
    public int AsusSppt { get; set; }
    public int AsusFppt { get; set; }
    public int AsusKbdLevel { get; set; } = -1;
    public bool AsusGpuAuto { get; set; }
    public List<LaunchProfile> LaunchProfiles { get; set; } = new();
    public Appearance Look {get;set;}=new();
    // Older preferences saved only AdvancedView. Keep it synchronized for rollback.
    public bool AdvancedView {get;set;}
    public string DashboardMode {get;set;}="";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Dashboard => DashboardMode is "Everyday" or "Gaming" or "Expert" ? DashboardMode : AdvancedView?"Expert":"Everyday";
    public List<string> GamingOrder {get;set;}=[];
    public List<string> ExpertOrder {get;set;}=[];
    public void ChooseDashboard(string value){
        if(value is not ("Everyday" or "Gaming" or "Expert"))throw new ArgumentOutOfRangeException(nameof(value));
        DashboardMode=value;AdvancedView=value=="Expert";
    }
    public List<string> WidgetOrder {get;set;}=[];
    public int WidgetWidth {get;set;}=190;
    public int MotionMode { get; set; } = 4;
    public int KeyboardIdleSeconds { get; set; }
    public bool AsusRefreshAuto { get; set; }
    /// <summary>While the temperature guard limits the CPU: the plan's PROCTHROTTLEMAX AC,DC and PERFBOOSTMODE AC,DC to put back.</summary>
    public string GuardCpuOriginal { get; set; } = "";
    /// <summary>Keep reading the NVIDIA GPU temperature even when it's asleep (wakes it – uses more battery).</summary>
    public bool GpuTempAlwaysOn { get; set; }
    /// <summary>Run the (read-only) Smart Scan automatically when the app window opens.</summary>
    public bool ScanOnOpen { get; set; } = true;
    public bool HideUnsupported { get; set; } = true; // hide controls this PC's firmware doesn't offer instead of greying them out
    public bool ShortExplanations { get; set; } = true; // long help text shows 2 lines; click it for the rest
    /// <summary>Tell me when a program adds itself to startup.</summary>
    public bool WatchStartup { get; set; } = true;
    public string Skin { get; set; } = "Aurora";
    public string Theme { get; set; } = "Dark";
    public string Accent { get; set; } = "Blue";
    /// <summary>Gadget background opacity in percent (20–100).</summary>
    public bool GadgetFixedTint { get; set; }
    public int GadgetOpacity { get; set; } = 90;
    public int BatteryChargeLimit { get; set; } = 0;   // 0 = not managed by FusionDeck; 40–100 = ASUS charge limit
    public bool FpsOverlay { get; set; } = false;      // FPS row in the gadget while a game runs
    public int PasswordIdleMinutes { get; set; } = 10; // password manager: lock the vault after this many idle minutes (0 = never)
    public List<string> BrowserKeys { get; set; } = new(); // SHA-256 of each paired browser extension's key, "name|hash"
    /// <summary>What the gadget shows, in order.</summary>
    public List<string> GadgetItems { get; set; } = new() { "cpu", "ram", "temp", "net" };

    // Tor & VPN (2.13)
    public string TorMode { get; set; } = "proxy";          // "proxy" = browsers & apps, "pc" = whole PC
    public string TorBridges { get; set; } = "none";        // none, obfs4, snowflake, meek, custom
    public string TorCustomBridges { get; set; } = "";
    public string TorExitCountry { get; set; } = "";        // "" = any, else a 2-letter country code
    public NetBackup? NetBackup { get; set; }               // what Tor changed (proxy/DNS/routes) – restored on stop, exit or next start
    public List<string> WgTunnels { get; set; } = new();    // WireGuard tunnels imported in FusionDeck
    public bool? DriverLockPolicyWasOn { get; set; }         // "Keep ASUS driver": was Windows' DenyDeviceIDs policy on before us?
    public string DriverLockVersion { get; set; } = "";     // the SCI driver version being kept
    /// <summary>Startup entries already seen (StartupManager.Id).</summary>
    public List<string> KnownStartup { get; set; } = new();
    /// <summary>Registry values the privacy switches replaced ("key|name" → old value, null = wasn't set).</summary>
    public Dictionary<string, int?> TweakBackup { get; set; } = new();

    // vault + email
    public bool VaultMenuVisible { get; set; } = true;
    public string VaultPath { get; set; } = "";          // ...\vault.key (folder vault) or a 2.x data.pcv (any drive)
    public string VaultRecoveryProtected { get; set; } = ""; // DPAPI copy of the recovery key, only if email recovery is on
    public bool VaultHideFiles { get; set; } = true;     // folder vault: hidden+system in File Explorer, or visible
    public bool VaultDeleteLock { get; set; } = true;    // folder vault: deny Delete for Everyone on its files (NTFS)
    public string VaultOldFile { get; set; } = "";
    public DateTime VaultChangedAt { get; set; }         // last add/restore/password change – automatic backups compare against it       // data-before-upgrade.pcv kept after moving to the folder format
    public List<BackupTarget> BackupTargets { get; set; } = new();
    // "Sign in with …" (refresh tokens DPAPI-protected inside)
    public OAuthAccount Google { get; set; } = new();
    public OAuthAccount OneDrive { get; set; } = new();
    public OAuthAccount Dropbox { get; set; } = new();
    public bool EmailViaGoogle { get; set; } = true;     // send recovery mail through the signed-in Google account when possible
    public string RegisteredEmail { get; set; } = "";
    public string SmtpHost { get; set; } = "smtp.gmail.com";
    public int SmtpPort { get; set; } = 587;
    public string SmtpUser { get; set; } = "";
    public string SmtpPasswordProtected { get; set; } = ""; // DPAPI, current Windows user only

    public string SmtpPassword
    {
        get => Unprotect(SmtpPasswordProtected);
        set => SmtpPasswordProtected = Protect(value);
    }

    public static string Protect(string plain) => string.IsNullOrEmpty(plain) ? "" :
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser));

    public static string Unprotect(string b64)
    {
        if (string.IsNullOrEmpty(b64)) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(b64), null, DataProtectionScope.CurrentUser)); }
        catch { return ""; }
    }

    private static readonly object Gate = new();

    public void Save()=>TrySave();
    internal bool TrySave()
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, FilePath, overwrite: true); // atomic replace: a crash never leaves a half-written file
            }
            catch (Exception ex) { ActivityLog.Add("Settings", "Could not save settings: " + ex.Message); return false; }
            return true;
        }
    }

    /// <summary>Set when settings.json couldn't be read at start; shown to the user once the app is up.</summary>
    public static string? LoadWarning { get; private set; }

    public static AppSettings Load()
    {
        var backup = FilePath + ".bak";
        if (!File.Exists(FilePath)) return new AppSettings(); // deleted on purpose (e.g. a forgotten app lock): start fresh
        var loaded = TryRead(FilePath);
        if (loaded != null)
        {
            try { File.Copy(FilePath, backup, overwrite: true); } catch { } // last copy that was known to read fine
            return loaded;
        }
        // Damaged file: never overwrite it silently. Keep it, then fall back to the last good copy.
        string kept = FilePath + ".damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        try { File.Copy(FilePath, kept, overwrite: true); } catch { kept = "(could not be copied)"; }
        var fromBackup = TryRead(backup);
        LoadWarning = fromBackup != null
            ? $"FusionDeck's settings file was damaged, so the last good copy was used. The damaged file was kept as:\n{kept}"
            : $"FusionDeck's settings file was damaged and no good copy was found, so default settings are used for now. The damaged file was kept as:\n{kept}\n\nYour vault files themselves are not touched.";
        return fromBackup ?? new AppSettings();
    }

    static AppSettings? TryRead(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) : null; }
        catch { return null; }
    }
}
