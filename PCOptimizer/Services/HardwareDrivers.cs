using System.Management;
using System.Text.RegularExpressions;

namespace PCOptimizer.Services;

/// <summary>One device in this PC and the driver it uses now.</summary>
public sealed class HwDevice
{
    public string Group { get; init; } = "";
    public string Name { get; init; } = "";
    public string ChipMaker { get; init; } = "";
    public string Provider { get; init; } = "";       // who wrote the installed driver
    public string Version { get; init; } = "";
    public DateTime? Date { get; init; }
    public string PnpId { get; init; } = "";
    public string Problem { get; init; } = "";
    public string Note { get; set; } = "";
    public string ChipUrl { get; init; } = "";        // chip maker's driver page (or a search on its site)
    public string ChipLabel => ChipMaker == "Intel" ? "Intel Support Assistant" : ChipMaker.Length > 0 ? ChipMaker + " drivers" : "Search drivers";
    public bool HasProblem => Problem.Length > 0;
    public bool HasNote => Note.Length > 0;
    public string Status => HasProblem ? "Problem" : Note.StartsWith("Old") ? "Old driver" : Note.StartsWith("Basic") ? "Basic driver" : "OK";
    public string Sub => (ChipMaker.Length > 0 ? $"Chip: {ChipMaker} · " : "") +
                         (Version.Length > 0 ? $"Driver {Version}" + (Date is { } d ? $" ({d:yyyy-MM-dd})" : "") + (Provider.Length > 0 ? $" by {Provider}" : "") : "No driver installed");
}

/// <summary>
/// Drivers by hardware, for any PC: every real device (graphics, Wi-Fi, Ethernet, audio, Bluetooth, chipset, storage,
/// camera, touchpad, USB…) with the driver it uses now, who made the chip (from its PCI / USB vendor ID), and a link to that
/// maker's driver page. Flags devices with a problem or no driver, Windows' basic drivers, and very old drivers.
/// </summary>
public static class HardwareDrivers
{
    private sealed record Maker(string Name, string Url, string Site);

    /// <summary>PCI / USB vendor IDs → chip maker. Url = their driver page; otherwise a search limited to their site.</summary>
    private static readonly Dictionary<string, Maker> Vendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["10DE"] = new("NVIDIA", "https://www.nvidia.com/en-us/drivers/", "nvidia.com"),
        ["1002"] = new("AMD", "https://www.amd.com/en/support/download/drivers.html", "amd.com"),
        ["1022"] = new("AMD", "https://www.amd.com/en/support/download/drivers.html", "amd.com"),
        ["8086"] = new("Intel", "https://www.intel.com/content/www/us/en/support/detect.html", "intel.com"),
        ["8087"] = new("Intel", "https://www.intel.com/content/www/us/en/support/detect.html", "intel.com"),
        ["10EC"] = new("Realtek", "", "realtek.com"),
        ["0BDA"] = new("Realtek", "", "realtek.com"),
        ["14C3"] = new("MediaTek", "", "mediatek.com"),
        ["0E8D"] = new("MediaTek", "", "mediatek.com"),
        ["168C"] = new("Qualcomm Atheros", "", "qualcomm.com"),
        ["17CB"] = new("Qualcomm", "", "qualcomm.com"),
        ["0CF3"] = new("Qualcomm Atheros", "", "qualcomm.com"),
        ["14E4"] = new("Broadcom", "", "broadcom.com"),
        ["0A5C"] = new("Broadcom", "", "broadcom.com"),
        ["1B21"] = new("ASMedia", "", "asmedia.com.tw"),
        ["144D"] = new("Samsung", "https://semiconductor.samsung.com/consumer-storage/support/tools/", "samsung.com"),
        ["1C5C"] = new("SK hynix", "", "skhynix.com"),
        ["15B7"] = new("Western Digital / SanDisk", "", "westerndigital.com"),
        ["1987"] = new("Phison", "", "phison.com"),
        ["126F"] = new("Silicon Motion", "", "siliconmotion.com"),
        ["1E0F"] = new("KIOXIA", "", "kioxia.com"),
        ["1179"] = new("Toshiba / KIOXIA", "", "kioxia.com"),
        ["2646"] = new("Kingston", "", "kingston.com"),
        ["1CC1"] = new("ADATA", "", "adata.com"),
        ["1D79"] = new("Transcend", "", "transcend-info.com"),
        ["13D3"] = new("AzureWave", "", "azurewave.com"),
        ["04F2"] = new("Chicony", "", "chicony.com.tw"),
        ["0C45"] = new("Sonix", "", "sonix.com.tw"),
        ["06CB"] = new("Synaptics", "", "synaptics.com"),
        ["04F3"] = new("ELAN", "", "emc.com.tw"),
        ["046D"] = new("Logitech", "https://support.logi.com/", "logitech.com"),
        ["1532"] = new("Razer", "https://www.razer.com/synapse-4", "razer.com"),
        ["1038"] = new("SteelSeries", "https://steelseries.com/gg", "steelseries.com"),
        ["1B1C"] = new("Corsair", "https://www.corsair.com/us/en/s/icue", "corsair.com"),
        ["1106"] = new("VIA", "", "via.com.tw"),
        ["1912"] = new("Renesas", "", "renesas.com"),
        ["1217"] = new("O2 Micro", "", "o2micro.com"),
        ["1180"] = new("Ricoh", "", "ricoh.com"),
        ["17AA"] = new("Lenovo", "https://pcsupport.lenovo.com/", "lenovo.com"),
        ["1043"] = new("ASUS", "https://www.asus.com/support/", "asus.com"),
        ["0B05"] = new("ASUS", "https://www.asus.com/support/", "asus.com"),
        ["1462"] = new("MSI", "https://www.msi.com/support", "msi.com"),
        ["1028"] = new("Dell", "https://www.dell.com/support/home/", "dell.com"),
        ["103C"] = new("HP", "https://support.hp.com/drivers", "hp.com"),
    };

    /// <summary>ACPI device prefixes (touchpads, sensors…) → maker.</summary>
    private static readonly (string Prefix, string Vendor)[] AcpiMakers =
    {
        ("ELAN", "04F3"), ("SYNA", "06CB"), ("AMDI", "1022"), ("AMD", "1022"), ("INT", "8086"), ("INTC", "8086"),
        ("ASUS", "1043"), ("ATK", "1043"), ("MSFT", ""), ("PNP", ""), ("NVDA", "10DE"), ("DELL", "1028"), ("HPQ", "103C"), ("LEN", "17AA"),
    };

    private static readonly Dictionary<string, string> Groups = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DISPLAY"] = "Graphics", ["NET"] = "Network (Wi-Fi / Ethernet)", ["MEDIA"] = "Audio", ["AUDIOENDPOINT"] = "Audio",
        ["BLUETOOTH"] = "Bluetooth", ["SYSTEM"] = "Chipset & system", ["HDC"] = "Storage", ["SCSIADAPTER"] = "Storage",
        ["DISKDRIVE"] = "Storage", ["CAMERA"] = "Camera", ["IMAGE"] = "Camera", ["MOUSE"] = "Touchpad, mouse & keyboard",
        ["KEYBOARD"] = "Touchpad, mouse & keyboard", ["HIDCLASS"] = "Touchpad, mouse & keyboard", ["USB"] = "USB & Thunderbolt",
        ["FIRMWARE"] = "Firmware (BIOS / UEFI)", ["BIOMETRIC"] = "Fingerprint & face sign-in", ["SENSOR"] = "Sensors",
        ["SMARTCARDREADER"] = "Card readers", ["SDHOST"] = "Card readers", ["MONITOR"] = "Monitors", ["PRINTER"] = "Printers",
    };

    /// <summary>Classes always worth showing; others only when the driver isn't Microsoft's (i.e. something the maker supplied).</summary>
    private static readonly HashSet<string> KeyClasses = new(StringComparer.OrdinalIgnoreCase)
        { "DISPLAY", "NET", "MEDIA", "BLUETOOTH", "CAMERA", "IMAGE", "BIOMETRIC", "FIRMWARE", "SCSIADAPTER" };

    private static readonly Dictionary<int, string> Codes = new()
    {
        [1] = "not set up correctly (code 1)", [3] = "driver may be damaged or low on memory (code 3)", [10] = "can't start (code 10)",
        [12] = "not enough free resources (code 12)", [14] = "needs a restart (code 14)", [18] = "drivers need reinstalling (code 18)",
        [19] = "registry information is damaged (code 19)", [21] = "being removed (code 21)", [22] = "disabled (code 22)",
        [24] = "not present or not working (code 24)", [28] = "NO DRIVER INSTALLED (code 28)", [31] = "not working – Windows couldn't load its driver (code 31)",
        [32] = "driver service is disabled (code 32)", [37] = "driver failed to start (code 37)", [39] = "driver missing or damaged (code 39)",
        [43] = "stopped – the device reported a problem (code 43)", [45] = "not connected now (code 45)", [48] = "driver blocked as incompatible (code 48)",
        [52] = "driver signature can't be verified (code 52)",
    };

    private static Maker? MakerOf(string ids)
    {
        var m = Regex.Match(ids, @"(?:VEN|VID)_([0-9A-F]{4})", RegexOptions.IgnoreCase);
        if (m.Success && Vendors.TryGetValue(m.Groups[1].Value, out var v)) return v;
        var a = Regex.Match(ids, @"^ACPI\\([A-Z]{3,4})", RegexOptions.IgnoreCase);
        if (a.Success)
            foreach (var (prefix, ven) in AcpiMakers)
                if (a.Groups[1].Value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return ven.Length > 0 && Vendors.TryGetValue(ven, out var av) ? av : null;
        return null;
    }

    private static DateTime? CimDate(object? o)
    {
        var s = o?.ToString() ?? "";
        return s.Length >= 8 && DateTime.TryParseExact(s[..8], "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
    }

    private static bool IsMicrosoft(string provider) => provider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) || provider.Equals("(Standard system devices)", StringComparison.OrdinalIgnoreCase);

    public static List<HwDevice> Scan()
    {
        bool laptop = false;
        try { using var b = new ManagementObjectSearcher("SELECT Name FROM Win32_Battery"); laptop = b.Get().Count > 0; } catch { }

        // problems (including devices with no driver at all, which have no "signed driver" entry)
        var problems = new Dictionary<string, (string Name, int Code, string Class)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name, PNPDeviceID, ConfigManagerErrorCode, PNPClass, Present FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0");
            foreach (ManagementObject o in s.Get())
                using (o)
                {
                    int code = Convert.ToInt32(o["ConfigManagerErrorCode"] ?? 0);
                    if (code is 0 or 45 or 21) continue; // fine / unplugged / being removed
                    var id = o["PNPDeviceID"]?.ToString() ?? "";
                    if (id.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"SWD\", StringComparison.OrdinalIgnoreCase)) continue;
                    problems[id] = (o["Name"]?.ToString() ?? "Unknown device", code, o["PNPClass"]?.ToString() ?? "");
                }
        }
        catch { }

        var list = new List<HwDevice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var s = new ManagementObjectSearcher("SELECT DeviceName, DeviceClass, DriverProviderName, DriverVersion, DriverDate, DeviceID, HardWareID, Manufacturer FROM Win32_PnPSignedDriver"))
            foreach (ManagementObject o in s.Get())
                using (o)
                {
                    var id = o["DeviceID"]?.ToString() ?? "";
                    var cls = o["DeviceClass"]?.ToString() ?? "";
                    var name = o["DeviceName"]?.ToString() ?? "";
                    if (id.Length == 0 || name.Length == 0 || !seen.Add(id)) continue;
                    if (Regex.IsMatch(id, @"^(ROOT|SWD|STORAGE\\VOLUME|UMB|BTHENUM|BTHLEDEVICE|DISPLAY\\|MMDEVAPI|SW\\)", RegexOptions.IgnoreCase)) continue; // virtual / per-connection entries
                    var provider = o["DriverProviderName"]?.ToString() ?? "";
                    bool ms = IsMicrosoft(provider);
                    if (!KeyClasses.Contains(cls) && (ms || provider.Length == 0) && !problems.ContainsKey(id)) continue;
                    if (cls.Equals("NET", StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(id, @"^(PCI|USB)\\", RegexOptions.IgnoreCase)) continue; // VPN / virtual adapters
                    if (ms && id.StartsWith(@"BTH\", StringComparison.OrdinalIgnoreCase) && !problems.ContainsKey(id)) continue; // Windows' own Bluetooth parts (RFCOMM, LE enumerator…), not hardware
                    if (cls.Equals("MEDIA", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(id, @"^(HDAUDIO\\FUNC_01&VEN_10DE|HDAUDIO\\FUNC_01&VEN_1002)", RegexOptions.IgnoreCase) && ms) continue;
                    var hw = (o["HardWareID"]?.ToString() ?? "") + " " + id;
                    var maker = MakerOf(id) ?? MakerOf(hw);
                    var dev = Make(name, cls, provider, o["DriverVersion"]?.ToString() ?? "", CimDate(o["DriverDate"]), id, maker,
                                   problems.TryGetValue(id, out var p) ? p.Code : 0, laptop);
                    list.Add(dev);
                }
        foreach (var (id, p) in problems)
            if (!seen.Contains(id))
                list.Add(Make(p.Name, p.Class, "", "", null, id, MakerOf(id), p.Code, laptop));

        return list.OrderByDescending(d => d.HasProblem).ThenBy(d => GroupOrder(d.Group)).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static readonly string[] Order =
    {
        "Graphics", "Network (Wi-Fi / Ethernet)", "Bluetooth", "Audio", "Chipset & system", "Storage", "Camera", "Touchpad, mouse & keyboard",
        "Fingerprint & face sign-in", "USB & Thunderbolt", "Card readers", "Sensors", "Firmware (BIOS / UEFI)",
    };
    private static int GroupOrder(string g) { int i = Array.IndexOf(Order, g); return i < 0 ? 99 : i; }

    private static HwDevice Make(string name, string cls, string provider, string version, DateTime? date, string id, Maker? maker, int code, bool laptop)
    {
        var group = Groups.TryGetValue(cls, out var g) ? g : (cls.Length > 0 ? cls : "Other");
        string url = maker == null ? "https://www.bing.com/search?q=" + Uri.EscapeDataString(name + " driver")
                   : maker.Url.Length > 0 ? maker.Url
                   : "https://www.bing.com/search?q=" + Uri.EscapeDataString($"site:{maker.Site} {name} driver");
        var d = new HwDevice
        {
            Group = group, Name = name, ChipMaker = maker?.Name ?? "", Provider = provider, Version = version, Date = date, PnpId = id,
            Problem = code != 0 ? (Codes.TryGetValue(code, out var t) ? t : $"problem code {code}") : "", ChipUrl = url,
        };
        bool ms = IsMicrosoft(provider);
        bool laptopPart = laptop && (group is "Audio" or "Camera" or "Touchpad, mouse & keyboard" or "Chipset & system" or "Firmware (BIOS / UEFI)" or "Fingerprint & face sign-in");
        var notes = new List<string>();
        if (code == 28) notes.Add("No driver: try Windows Update (Check for driver updates above), then the chip maker's or your PC maker's page.");
        else if (version.Length > 0 && ms && group is "Graphics" or "Network (Wi-Fi / Ethernet)" or "Audio" or "Bluetooth"
                 && Regex.IsMatch(id, @"^(PCI|USB|HDAUDIO|INTELAUDIO)\\", RegexOptions.IgnoreCase)) // real chips only
            notes.Add("Basic driver from Windows – the maker's driver usually adds features and fixes (for graphics: performance).");
        if (date is { } dt && dt < DateTime.Today.AddYears(-3) && !ms && group != "Firmware (BIOS / UEFI)")
            notes.Add($"Old driver ({dt.Year}) – check for a newer one.");
        if (laptopPart && notes.Count > 0) notes.Add("On a laptop, get this one from your PC maker's support page – it may be customised for your model.");
        d.Note = string.Join(" ", notes);
        return d;
    }
}
