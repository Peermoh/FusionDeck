using System.IO;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using Microsoft.Win32;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

public record InfoItem(string Key, string Value);
public record InfoSection(string Title, List<InfoItem> Items);

/// <summary>
/// Collects a full system report: computer, BIOS, Windows, CPU, memory modules, graphics, displays, storage (with health),
/// battery health, network, audio, devices with problems, security, drivers and software counts. Read-only.
/// </summary>
public static class SystemInfoService
{
    private static List<ManagementObject> Q(string wql, string scope = @"root\CIMV2")
    {
        var list = new List<ManagementObject>();
        try { using var s = new ManagementObjectSearcher(scope, wql); foreach (ManagementObject o in s.Get()) list.Add(o); } catch { }
        return list;
    }

    private static string S(ManagementObject? o, string p) { try { return (o?[p]?.ToString() ?? "").Trim(); } catch { return ""; } }
    private static long L(ManagementObject? o, string p) { try { return o?[p] is { } v ? Convert.ToInt64(v) : 0; } catch { return 0; } }

    private static string WmiDate(string d) =>
        d.Length >= 8 && DateTime.TryParseExact(d[..8], "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var t) ? t.ToString("d MMM yyyy") : d;

    public static async Task<List<InfoSection>> CollectAsync(IProgress<string>? p = null) => await Task.Run(async () =>
    {
        var r = new List<InfoSection>();
        void Add(string title, List<InfoItem> items) { if (items.Count > 0) r.Add(new InfoSection(title, items)); }

        p?.Report("Computer and BIOS…");
        var cs = Q("SELECT * FROM Win32_ComputerSystem").FirstOrDefault();
        var prod = Q("SELECT * FROM Win32_ComputerSystemProduct").FirstOrDefault();
        var bios = Q("SELECT * FROM Win32_BIOS").FirstOrDefault();
        var board = Q("SELECT * FROM Win32_BaseBoard").FirstOrDefault();
        var encl = Q("SELECT ChassisTypes FROM Win32_SystemEnclosure").FirstOrDefault();
        Add("Computer", new()
        {
            new("Manufacturer", S(cs, "Manufacturer")),
            new("Model", S(cs, "Model")),
            new("Product name", S(prod, "Name")),
            new("Serial number", S(bios, "SerialNumber")),
            new("Type", encl?["ChassisTypes"] is ushort[] ct && ct.Any(c => c is 8 or 9 or 10 or 14 or 31 or 32) ? "Laptop" : "Desktop / other"),
            new("Computer name", Environment.MachineName),
            new("User", Environment.UserName),
        });
        Add("BIOS & motherboard", new()
        {
            new("BIOS", $"{S(bios, "Manufacturer")} {S(bios, "SMBIOSBIOSVersion")}".Trim()),
            new("BIOS date", WmiDate(S(bios, "ReleaseDate"))),
            new("Boot mode", (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control", "PEFirmwareType", 0) as int?) switch { 2 => "UEFI", 1 => "Legacy BIOS", _ => "unknown" }),
            new("Motherboard", $"{S(board, "Manufacturer")} {S(board, "Product")} {S(board, "Version")}".Trim()),
        });

        p?.Report("Windows…");
        var os = Q("SELECT * FROM Win32_OperatingSystem").FirstOrDefault();
        string display = "";
        try { using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"); display = $"{k?.GetValue("DisplayVersion")} (build {k?.GetValue("CurrentBuild")}.{k?.GetValue("UBR")})"; } catch { }
        Add("Windows", new()
        {
            new("Edition", S(os, "Caption")),
            new("Version", display),
            new("Architecture", S(os, "OSArchitecture")),
            new("Installed", WmiDate(S(os, "InstallDate"))),
            new("Last start", WmiDate(S(os, "LastBootUpTime")) + $" (up {Format.Duration(SystemMonitor.Uptime)})"),
            new("Language", System.Globalization.CultureInfo.InstalledUICulture.DisplayName),
            new("Time zone", TimeZoneInfo.Local.DisplayName),
        });

        p?.Report("Processor…");
        foreach (var c in Q("SELECT * FROM Win32_Processor"))
            Add("Processor", new()
            {
                new("Name", S(c, "Name")),
                new("Cores / threads", $"{L(c, "NumberOfCores")} cores / {L(c, "NumberOfLogicalProcessors")} threads"),
                new("Base clock", $"{L(c, "MaxClockSpeed") / 1000.0:0.00} GHz"),
                new("Cache", $"L2 {L(c, "L2CacheSize") / 1024.0:0.#} MB · L3 {L(c, "L3CacheSize") / 1024.0:0.#} MB"),
                new("Virtualization", S(c, "VirtualizationFirmwareEnabled") == "True" ? "Enabled in BIOS" : "Off / unknown"),
            });

        p?.Report("Memory…");
        var mods = Q("SELECT * FROM Win32_PhysicalMemory");
        var mem = new List<InfoItem> { new("Installed", Format.Bytes(L(cs, "TotalPhysicalMemory")) + $" usable · {mods.Count} module(s)") };
        int slot = 1;
        foreach (var m in mods)
            mem.Add(new($"Slot {slot++} ({S(m, "DeviceLocator")})", $"{Format.Bytes(L(m, "Capacity"))} · {L(m, "ConfiguredClockSpeed")} MT/s · {S(m, "Manufacturer")} {S(m, "PartNumber")}".Trim()));
        var arr = Q("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray").FirstOrDefault();
        if (arr != null) mem.Add(new("Slots in total", L(arr, "MemoryDevices").ToString()));
        Add("Memory", mem);

        p?.Report("Graphics and displays…");
        var gpus = new List<InfoItem>();
        foreach (var g in Q("SELECT * FROM Win32_VideoController"))
        {
            long vram = L(g, "AdapterRAM");
            try
            {
                // AdapterRAM stops at 4 GB – the driver's registry value is exact
                using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
                foreach (var sub in cls?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    using var k = cls!.OpenSubKey(sub);
                    if (k?.GetValue("DriverDesc") as string == S(g, "Name") && k.GetValue("HardwareInformation.qwMemorySize") is long q) vram = q;
                }
            }
            catch { }
            gpus.Add(new(S(g, "Name"), $"{Format.Bytes(vram)} · driver {S(g, "DriverVersion")} ({WmiDate(S(g, "DriverDate"))})" +
                (L(g, "CurrentHorizontalResolution") > 0 ? $" · {L(g, "CurrentHorizontalResolution")}×{L(g, "CurrentVerticalResolution")} @ {L(g, "CurrentRefreshRate")} Hz" : "")));
        }
        foreach (var mon in Q("SELECT * FROM WmiMonitorID", @"root\WMI"))
        {
            string Dec(string prop) => mon[prop] is ushort[] u ? new string(u.TakeWhile(x => x != 0).Select(x => (char)x).ToArray()).Trim() : "";
            gpus.Add(new("Display", $"{Dec("ManufacturerName")} {Dec("UserFriendlyName")}".Trim() is { Length: > 0 } n ? n : "Built-in display"));
        }
        Add("Graphics & displays", gpus);

        p?.Report("Storage…");
        var disks = new List<InfoItem>();
        var script = "Get-PhysicalDisk | % { \"$($_.FriendlyName)|$($_.MediaType)|$($_.BusType)|$($_.Size)|$($_.HealthStatus)|$($_.OperationalStatus)\" }";
        var ps = await ProcessRunner.RunAsync("powershell", "-NoProfile -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)), 30_000);
        foreach (var line in ps.Output.Split('\n'))
        {
            var f = line.Trim().Split('|');
            if (f.Length < 6 || !long.TryParse(f[3], out var size)) continue;
            disks.Add(new(f[0], $"{Format.Bytes(size)} · {f[1]} · {f[2]} · health: {f[4]} ({f[5]})"));
        }
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable))
            disks.Add(new($"Drive {d.Name.TrimEnd('\\')} {d.VolumeLabel}".Trim(),
                $"{Format.Bytes(d.TotalFreeSpace)} free of {Format.Bytes(d.TotalSize)} ({100.0 * d.TotalFreeSpace / Math.Max(1, d.TotalSize):0}% free) · {d.DriveFormat}"));
        Add("Storage", disks);

        p?.Report("Battery…");
        var bat = BatteryHealth.Read();
        if (bat.Present)
            Add("Battery", new()
            {
                new("Battery", $"{bat.Name} {bat.Maker} ({bat.Chemistry})".Trim()),
                new("Health", bat.HealthPercent is { } h ? $"{h:0}% – {bat.Verdict}" : bat.Verdict),
                new("Capacity", bat.DesignMWh > 0 ? $"{bat.FullMWh / 1000.0:0.0} Wh now · {bat.DesignMWh / 1000.0:0.0} Wh when new" : "not reported"),
                new("Charge cycles", bat.Cycles?.ToString() ?? "not reported"),
                new("Charge now", bat.ChargePercent is { } c ? $"{c:0}% · {(bat.OnAc ? "plugged in" : "on battery")}" : "–"),
            });

        p?.Report("Network…");
        var net = new List<InfoItem>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
        {
            var ips = n.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Select(a => a.Address.ToString());
            var mac = string.Join(":", n.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
            net.Add(new(n.Name, $"{n.Description} · {n.OperationalStatus}" + (n.OperationalStatus == OperationalStatus.Up && n.Speed > 0 ? $" · {n.Speed / 1_000_000} Mbit/s" : "") +
                (mac.Length > 0 ? $" · MAC {mac}" : "") + (ips.Any() ? " · " + string.Join(", ", ips) : "")));
        }
        Add("Network", net);

        p?.Report("Audio and devices…");
        Add("Audio", Q("SELECT Name, Status FROM Win32_SoundDevice").Select(a => new InfoItem(S(a, "Name"), S(a, "Status"))).ToList());
        var bad = Q("SELECT Name, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0")
            .Select(d => new InfoItem(S(d, "Name") is { Length: > 0 } n ? n : "Unknown device", $"problem code {L(d, "ConfigManagerErrorCode")} (Device Manager shows why)")).ToList();
        Add("Devices with problems", bad.Count > 0 ? bad : new() { new("All devices", "working – none reports a problem") });

        p?.Report("Security…");
        var av = Q("SELECT displayName, productState FROM AntiVirusProduct", @"root\SecurityCenter2")
            .Select(a => new InfoItem("Antivirus", $"{S(a, "displayName")} · {(((L(a, "productState") >> 12) & 0xF) == 1 ? "on" : "off")}")).ToList();
        var tpm = Q("SELECT IsEnabled_InitialValue, SpecVersion FROM Win32_Tpm", @"root\CIMV2\Security\MicrosoftTpm").FirstOrDefault();
        av.Add(new("TPM", tpm == null ? "not found / not readable" : $"present · version {S(tpm, "SpecVersion").Split(',').FirstOrDefault()}"));
        int sb = -1;
        try { using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"); sb = k?.GetValue("UEFISecureBootEnabled") is int v ? v : -1; } catch { }
        av.Add(new("Secure Boot", sb == 1 ? "on" : sb == 0 ? "off" : "unknown"));
        var bl = Q("SELECT DriveLetter, ProtectionStatus FROM Win32_EncryptableVolume", @"root\CIMV2\Security\MicrosoftVolumeEncryption");
        if (bl.Count > 0) av.Add(new("BitLocker / device encryption", string.Join(", ", bl.Select(v => $"{S(v, "DriveLetter")} {(L(v, "ProtectionStatus") == 1 ? "on" : "off")}"))));
        Add("Security", av);

        p?.Report("Software and drivers…");
        var apps = ToolsService.GetInstalledPrograms();
        int drivers = Q("SELECT DeviceName FROM Win32_PnPSignedDriver").Count;
        var startup = StartupManager.GetItems();
        Add("Software", new()
        {
            new("Installed programs", apps.Count.ToString()),
            new("Start with Windows", $"{startup.Count(s => s.IsEnabled)} on, {startup.Count(s => !s.IsEnabled)} off"),
            new("Device drivers", drivers.ToString()),
            new("ASUS System Control Interface", DirectFan.SciDriverVersion() ?? "not installed"),
            new("PC Optimizer", typeof(SystemInfoService).Assembly.GetName().Version?.ToString(3) ?? ""),
        });

        p?.Report("Temperatures…");
        var temps = new List<InfoItem>();
        if (AsusAcpi.Instance is { } a)
        {
            temps.Add(new("CPU", a.CpuTempC() is { } t ? $"{t} °C" : "–"));
            temps.Add(new("GPU", a.GpuTempC() is { } g ? $"{g} °C" : "asleep (not in use)"));
            temps.Add(new("CPU fan", a.FanRpm(AsusAcpi.CpuFan) is { } f1 ? $"{f1} rpm" : "–"));
            temps.Add(new("GPU fan", a.FanRpm(AsusAcpi.GpuFan) is { } f2 ? $"{f2} rpm" : "–"));
        }
        else if (TemperatureService.ReadCelsius() is { } c) temps.Add(new("System", $"{c:0} °C"));
        Add("Temperatures & fans (right now)", temps);
        return r;
    });

    public static string ToText(List<InfoSection> s)
    {
        var sb = new StringBuilder($"PC Optimizer – system report – {DateTime.Now:f}\r\n");
        foreach (var sec in s)
        {
            sb.Append("\r\n== ").Append(sec.Title).Append(" ==\r\n");
            foreach (var i in sec.Items) sb.Append("  ").Append(i.Key.PadRight(30)).Append(' ').Append(i.Value).Append("\r\n");
        }
        return sb.ToString();
    }

    public static string ToHtml(List<InfoSection> s)
    {
        string E(string x) => WebUtility.HtmlEncode(x);
        var sb = new StringBuilder("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>System report</title><style>" +
            "body{font-family:Segoe UI,Arial,sans-serif;margin:32px;color:#1f2937}h1{font-size:22px}h2{font-size:16px;margin:24px 0 6px;color:#2563eb}" +
            "table{border-collapse:collapse;width:100%}td{padding:5px 8px;border-bottom:1px solid #e5e7eb;vertical-align:top}td:first-child{width:260px;color:#6b7280}" +
            "</style></head><body>");
        sb.Append($"<h1>System report – {E(Environment.MachineName)}</h1><p>Made by PC Optimizer on {E(DateTime.Now.ToString("f"))}</p>");
        foreach (var sec in s)
        {
            sb.Append("<h2>").Append(E(sec.Title)).Append("</h2><table>");
            foreach (var i in sec.Items) sb.Append("<tr><td>").Append(E(i.Key)).Append("</td><td>").Append(E(i.Value)).Append("</td></tr>");
            sb.Append("</table>");
        }
        return sb.Append("</body></html>").ToString();
    }
}
