using System.IO;
using System.Management;

namespace PCOptimizer.Services;

public record BatteryInfo(bool Present, string Name, string Maker, string Chemistry, long DesignMWh, long FullMWh, long RemainingMWh,
                          int? Cycles, double? VoltageV, long ChargeRateMW, long DischargeRateMW, bool OnAc)
{
    /// <summary>Full-charge capacity as a share of what it had when new.</summary>
    public double? HealthPercent => DesignMWh > 0 && FullMWh > 0 ? Math.Min(100, 100.0 * FullMWh / DesignMWh) : null;
    public double? WearPercent => HealthPercent is { } h ? 100 - h : null;
    public double? ChargePercent => FullMWh > 0 ? Math.Min(100, 100.0 * RemainingMWh / FullMWh) : null;

    public string Verdict => HealthPercent switch
    {
        null => "Windows doesn't report the battery's capacity on this PC.",
        >= 80 => "Good – normal for its age.",
        >= 60 => "Worn – it holds noticeably less charge than new, but it's fine to keep using.",
        _ => "Weak – it holds less than 60% of its original charge. Consider a replacement if the runtime is too short.",
    };

    public string Summary => !Present ? "No battery (desktop PC)" :
        HealthPercent is { } h ? $"{h:0}% health ({FullMWh / 1000.0:0.0} of {DesignMWh / 1000.0:0.0} Wh when new)" + (Cycles is > 0 ? $", {Cycles} charge cycles" : "")
                               : "Health not reported";
}

/// <summary>Battery health from the battery's own firmware (Windows' root\WMI battery classes – the same numbers as "powercfg /batteryreport").</summary>
public static class BatteryHealth
{
    private static IEnumerable<ManagementObject> Q(string scope, string wql)
    {
        var list = new List<ManagementObject>();
        try
        {
            using var s = new ManagementObjectSearcher(scope, wql);
            foreach (ManagementObject o in s.Get()) list.Add(o);
        }
        catch { }
        return list;
    }

    private static long L(ManagementObject? o, string p) { try { return o?[p] is { } v ? Convert.ToInt64(v) : 0; } catch { return 0; } }

    public static BatteryInfo Read()
    {
        var b = Q(@"root\CIMV2", "SELECT Name, Chemistry FROM Win32_Battery").FirstOrDefault();
        var stat = Q(@"root\WMI", "SELECT * FROM BatteryStaticData").FirstOrDefault();
        var full = Q(@"root\WMI", "SELECT * FROM BatteryFullChargedCapacity").FirstOrDefault();
        var cyc = Q(@"root\WMI", "SELECT * FROM BatteryCycleCount").FirstOrDefault();
        var st = Q(@"root\WMI", "SELECT * FROM BatteryStatus").FirstOrDefault();
        bool present = b != null || stat != null;
        string chem = (b?["Chemistry"] is { } c ? Convert.ToInt32(c) : 0) switch { 1 => "Other", 3 => "Lead acid", 4 => "NiCd", 5 => "NiMH", 6 => "Li-ion", 7 => "Zinc air", 8 => "Li-polymer", _ => "Li-ion" };
        int? cycles = cyc != null && L(cyc, "CycleCount") > 0 ? (int)L(cyc, "CycleCount") : null;
        double? volts = st != null && L(st, "Voltage") > 0 ? L(st, "Voltage") / 1000.0 : null;
        bool onAc = st?["PowerOnline"] is bool p ? p : System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        return new BatteryInfo(present,
            (stat?["DeviceName"] as string ?? b?["Name"] as string ?? "Battery").Trim(),
            (stat?["ManufactureName"] as string ?? "").Trim(), chem,
            L(stat, "DesignedCapacity"), L(full, "FullChargedCapacity"), L(st, "RemainingCapacity"),
            cycles, volts, L(st, "ChargeRate"), L(st, "DischargeRate"), onAc);
    }

    /// <summary>Windows' own detailed battery report (history, usage, capacity over time) as an HTML file.</summary>
    public static async Task<string?> WindowsReportAsync(string file)
    {
        var r = await Helpers.ProcessRunner.RunAsync("powercfg", $"/batteryreport /output \"{file}\"", 60_000);
        return File.Exists(file) ? file : null;
    }
}
