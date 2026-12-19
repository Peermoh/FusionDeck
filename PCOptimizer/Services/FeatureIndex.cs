namespace PCOptimizer.Services;

/// <summary>One searchable option: which page, which tab on it, and which heading / button / tick box to scroll to.</summary>
public record Feature(string Title, string Page, string? Tab, string? Anchor, string Glyph, string Keywords = "")
{
    public string PageName => FeatureIndex.PageNames.TryGetValue(Page, out var n) ? n : Page;
    public string Where => Tab != null ? $"{PageName} › {Tab}" : PageName;
    public bool Pinned => AppSettings.Current.PinnedFeatures.Contains(Title);
    public string PinGlyph => Pinned ? "" : ""; // Unpin / Pin
}

/// <summary>Everything the global search can find. Anchors are the exact text of a heading, button or tick box on the page.</summary>
public static class FeatureIndex
{
    public static readonly Dictionary<string, string> PageNames = new()
    {
        ["studio"]="Appearance", ["dashboard"] = "Dashboard", ["cleaner"] = "Junk Cleaner", ["startup"] = "Startup Apps", ["privacy"] = "Privacy", ["tools"] = "Disk & Tools",
        ["asus"] = "Device Control", ["sysinfo"] = "System Info", ["performance"] = "Performance", ["thermal"] = "Fans & Thermals", ["network"] = "Network", ["torvpn"] = "Tor & VPN",
        ["firewall"] = "App Firewall", ["vault"] = "Vault", ["passwords"] = "Passwords", ["log"] = "Activity Log", ["selftest"] = "Self-test", ["settings"] = "Settings",
    };

    public static readonly List<Feature> All = new()
    {
        new("Appearance studio","studio",null,null,"\uE790","themes wallpaper blur motion animation font"),
        new("Why is my PC slow right now?","dashboard",null,"Why is my PC slow right now?","\uE9D9","diagnose lag snapshot memory disk cpu network"),
        new("Bag mode & quiet hours","dashboard",null,"Bag mode & quiet hours","\uE708","lid sleep night silent schedule eco"),
        new("Before & after","dashboard",null,"Before & after","\uE9D2","proof benchmark comparisons"),
        new("Mood ring","dashboard",null,"Mood ring","\uE790","gadget color glow"),
        new("Undervolt check","thermal",null,"CPU efficiency tuning","","efficiency tuning ryzen cpu voltage baseline"),
        new("About FusionDeck","settings",null,"About FusionDeck","","version build executable path"),
        new("Battery history","performance",null,"Battery history","","degradation charge chart wear"),
        new("Game history","performance",null,"Game history","","gameplay reports fps"),
        new("App bandwidth","network",null,"App bandwidth","","windivert gaming streaming priority download priority limit upload windows qos install"),
        new("Manufacturer controls","asus",null,"Manufacturer controls","","lenovo dell hp thermal firmware"),
        new("Session reports","performance",null,"Session reports","","fps games battery history recording export"),
        new("Live app traffic","network",null,"Live app traffic","","monitor tcp usage graph"),
        new("Download with a speed limit","network",null,"Download with a speed limit","","bandwidth throttle cap"),
        new("Keyboard effects","asus",null,"Keyboard effects","","rgb openrgb install lighting lenovo hp dell firmware"),
        new("Windows tweaks", "performance", null, "Windows tweaks", "", "gaming game mode effects capture transparency gpu graphics storage indexing notifications"),
        new("Automatic app profiles", "network", null, "App focus", "", "automatic profiles power upload"),
        new("CPU and RAM before and after", "performance", null, "CPU and RAM before and after", "", "compare system load baseline memory usage"),
        new("Smart Scan", "dashboard", null, "Smart Scan", "", "health check fix all overview home"),
        new("Junk cleaner", "cleaner", null, "Scan", "", "temp files cache recycle bin clean free space browser cache"),
        new("Startup apps", "startup", null, null, "", "boot autostart run login slow startup"),
        new("Startup watch (new startup apps)", "startup", null, "Tell me when an app adds itself to startup", "", "notify alert"),
        new("Privacy eraser", "privacy", "Privacy eraser", null, "", "history cookies traces browser clear"),
        new("Privacy switches (telemetry)", "privacy", "Privacy switches", null, "", "telemetry tracking advertising id cortana diagnostics"),
        new("File shredder", "privacy", "File shredder", null, "", "secure delete wipe file"),
        new("Password generator", "privacy", "Password generator", null, "", "random strong password"),
        new("Uninstaller", "tools", "Uninstaller", null, "", "remove program app leftovers registry"),
        new("Large files", "tools", "Large files", null, "", "big files disk space"),
        new("Duplicate files", "tools", "Duplicate files", null, "", "same copies dupes"),
        new("Optimize drives (TRIM / defrag)", "tools", "Optimize drives", null, "", "ssd trim defragment"),
        new("Shutdown timer", "tools", "Shutdown timer", null, "", "sleep restart schedule"),
        new("System report", "sysinfo", "Full report", null, "", "hardware cpu gpu ram specs"),
        new("Battery health", "sysinfo", "Battery health", "Battery health", "", "wear capacity cycles"),
        new("Battery charge limit", "sysinfo", "Battery health", "Charge limit", "", "80% asus threshold charging"),
        new("Driver updates", "sysinfo", "Driver updates", null, "", "drivers update nvidia asus amd windows update"),
        new("Game FPS counter", "performance", null, "Game FPS", "", "frames per second games overlay"),
        new("Power plan", "performance", null, "Power plan", "", "ultimate high performance balanced"),
        new("System Restore point", "performance", null, "System Restore", "", "restore point backup"),
        new("Top memory users", "performance", null, "Top memory users", "", "ram processes end task"),
        new("Fan mode", "thermal", null, "Fan mode", "", "silent performance turbo"),
        new("Fan curve", "thermal", null, "Fan curve", "", "temperature fan speed bios"),
        new("Temperature threshold (overheat guard)", "thermal", null, "Temperature threshold", "", "hot warning"),
        new("Network quick fixes", "network", null, "Quick fixes", "", "flush dns reset winsock ip"),
        new("Ping, jitter & loss test", "network", null, "Connection quality", "", "latency lag test"),
        new("DNS benchmark & switcher", "network", null, "DNS benchmark & switcher", "", "cloudflare google quad9 dns speed"),
        new("Tor", "torvpn", "Tor network", null, "", "anonymous bridges onion"),
        new("WireGuard VPN", "torvpn", "WireGuard VPN", null, "", "vpn tunnel conf warp country"),
        new("Windows VPNs", "torvpn", "Windows VPNs", null, "", "vpn connections built-in"),
        new("App firewall – apps", "firewall", "Other apps", null, "", "block allow internet apps"),
        new("Strict mode (block by default)", "firewall", null, "Block by default (strict mode, like simplewall)", "", "simplewall whitelist block all wfp windows filtering platform"),
        new("App Firewall on / off (use Windows Firewall only)", "firewall", null, "App Firewall on", "", "disable turn off windows firewall wf.msc defender"),
        new("Ask again when an app's program changes", "firewall", null, "Ask again when an allowed app's program file changes (update, patch or tampering)", "", "simplewall hash changed updated signature publisher tamper"),
        new("Ask when an app connects to a new country", "firewall", null, "Ask when an allowed app connects to a country it never used before", "", "country geo new destination"),
        new("ASUS GPU mode (Eco / Standard / Ultimate / Optimized)", "asus", null, "GPU mode", "", "armoury crate mux dgpu nvidia off battery eco ultimate optimized"),
        new("ASUS CPU power limits (SPL / PPT)", "asus", null, "CPU power limits", "", "watts tdp ppt spl fppt sppt power limit cooler"),
        new("ASUS performance mode (Silent / Balanced / Turbo)", "asus", null, "Performance mode", "", "silent turbo balanced fn f5 armoury crate"),
        new("Screen refresh rate (60 / 144 Hz)", "asus", null, "Screen", "", "hz refresh rate overdrive display 144 165 60 battery auto"),
        new("App focus", "network", null, "App focus", "", "bandwidth qos upload limit gaming streaming buffering"),
        new("Keyboard backlight", "asus", null, "Keyboard backlight", "", "keyboard light brightness backlight"),
        new("CPU speed limit (max GHz) & turbo boost", "thermal", null, "CPU & GPU speed limits", "", "max cpu frequency ghz 3 ghz 4 ghz mhz turbo boost off cap clock limit cooler slower processor"),
        new("GPU temperature target & clock limit", "thermal", null, "CPU & GPU speed limits", "", "gpu temperature target dynamic boost nvidia clock limit cooler graphics"),
        new("CPU stress test (throttling check)", "thermal", null, "CPU stress test – is the CPU being limited?", "", "stress test throttling thermal power limit benchmark clock speed burn"),
        new("Recommended to block (Windows telemetry)", "firewall", null, "Recommended to block – Windows telemetry & extras", "", "telemetry diagtrack privacy bing search block windows services internet"),
        new("Live connections", "firewall", "Live connections", null, "", "netstat destinations country trace route packet capture"),
        new("Connection log", "firewall", "Connection log", null, "", "history source destination country export"),
        new("Vault", "vault", null, null, "", "hide files encrypt lock unlock folder"),
        new("Vault backups", "vault", null, "Backups…", "", "backup cloud restore"),
        new("Passwords", "passwords", null, null, "", "password manager logins"),
        new("Import passwords from browser", "passwords", null, "Import from browser…", "", "chrome edge brave firefox csv"),
        new("Password folders", "passwords", null, "Folders", "", "organize categories auto-organize"),
        new("Check passwords for leaks", "passwords", null, "Check for leaks", "", "pwned breach"),
        new("Browser extension", "passwords", null, "Browser extension…", "", "autofill chrome edge brave firefox"),
        new("Activity log", "log", null, null, "", "history what changed"),
        new("Self-test", "selftest", null, null, "", "check diagnostics"),
        new("Start with Windows", "settings", null, "Start with Windows (in the tray)", "", "autostart tray"),
        new("Right-click menu manager", "tools", "Right-click menu", null, "", "context menu explorer shell extension disable enable clean up remove entries"),
        new("FusionDeck in the right-click menu", "tools", "Right-click menu", "FusionDeck in the right-click menu", "", "context menu shred hash defender vault block internet"),
        new("Classic right-click menu (Windows 11)", "tools", "Right-click menu", "Classic right-click menu (Windows 11)", "", "show more options old context menu windows 11"),
        new("Gadget (always-on-top)", "settings", null, "Gadget", "", "overlay cpu gpu temperature widget"),
        new("Theme", "settings", null, "Theme", "", "dark light colour accent"),
        new("Hotkeys", "settings", null, "Hotkeys", "", "keyboard shortcut"),
        new("Registered email (recovery)", "settings", null, "Registered email (recovery)", "", "google sign in recovery"),
        new("Reset everything", "settings", null, "Reset everything", "", "defaults undo"),
    };

    public static List<Feature> Search(string q)
    {
        q = q.Trim();
        if (q.Length == 0) return new();
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return All.Select(f => (f, score: Score(f, q, words))).Where(x => x.score > 0)
                  .OrderByDescending(x => x.score).ThenBy(x => x.f.Title).Select(x => x.f).Take(12).ToList();
    }

    private static int Score(Feature f, string q, string[] words)
    {
        var hay = $"{f.Title} {f.PageName} {f.Tab} {f.Anchor} {f.Keywords}";
        if (!words.All(w => hay.Contains(w, StringComparison.OrdinalIgnoreCase))) return 0;
        int s = 1;
        if (f.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase)) s += 10;
        else if (f.Title.Contains(q, StringComparison.OrdinalIgnoreCase)) s += 5;
        if (f.PageName.Contains(q, StringComparison.OrdinalIgnoreCase)) s += 2;
        return s;
    }

    static FeatureIndex()
    {
        foreach(var (key,page) in PCOptimizer.Views.ToolkitView.Pages)
        {
            PageNames[key]=page.Title;
            foreach(var title in page.Tabs) All.Add(new(title,key,title,title,page.Glyph,page.Title+(key switch{"kitapps"=>" winget update remove shader NVIDIA","kitpower"=>" hibernate lid battery drain","kitwatch"=>" webcam microphone","kithealth"=>" dust wear fan paste storage",_=>" diagnostics"})));
        }
        for(int i=0;i<All.Count;i++){
            var f=All[i];
            if(string.IsNullOrWhiteSpace(f.Glyph)||f.Glyph=="?"||f.Glyph=="\uFFFD")
                All[i]=f with{Glyph=f.Title switch{
                    "Game history" or "Session reports"=>"\uE7FC","Battery history"=>"\uE83F","Power plan"=>"\uE945",
                    "Keyboard effects"=>"\uE765","Windows tweaks"=>"\uE713",_=>f.Page switch{
                        "network"=>"\uE774","performance"=>"\uE9D9","asus"=>"\uE7F4","tools"=>"\uEDA2",
                        "privacy" or "vault" or "passwords"=>"\uE72E",_=>"\uE8A5"}}};
        }
    }
    public static Feature? ByTitle(string t) => All.FirstOrDefault(f => f.Title == t);

    public static void TogglePin(Feature f)
    {
        var p = AppSettings.Current.PinnedFeatures;
        if (!p.Remove(f.Title)) p.Add(f.Title);
        AppSettings.Current.Save();
        PinsChanged?.Invoke();
    }

    public static event Action? PinsChanged;
}
