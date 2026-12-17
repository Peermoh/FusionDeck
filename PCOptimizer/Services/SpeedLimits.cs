using System.Management;
using System.Text.RegularExpressions;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>
/// CPU top-speed cap and turbo on/off through Windows' own (hidden) power-plan settings:
/// PROCFREQMAX = "Maximum processor frequency" in MHz (0 = no limit; PROCFREQMAX1 is the second core class
/// on hybrid Intel CPUs), PERFBOOSTMODE = "Processor performance boost mode" (0 = turbo off).
/// They belong to the active power plan, for plugged in (AC) and battery (DC) separately.
/// </summary>
public static class CpuLimits
{
    public static readonly int[] SpeedChoicesMhz = { 1500, 2000, 2500, 3000, 3500, 4000, 4500, 5000 };

    /// <summary>(plugged in, on battery) or null if Windows doesn't know the setting.</summary>
    public static async Task<(int ac, int dc)?> ReadAsync(string alias)
    {
        var v = await ReadOnceAsync(alias);
        if (v != null) return v;
        // Windows hides some of these settings and then won't list them: un-hide it (it also appears in
        // Control Panel → Power Options → Processor power management) and ask again.
        await ProcessRunner.RunAsync("powercfg", $"/attributes SUB_PROCESSOR {alias} -ATTRIB_HIDE", 8000);
        v = await ReadOnceAsync(alias);
        if (v == null) ActivityLog.Add("Thermals", $"Couldn't read the power setting {alias}");
        return v;
    }

    private static async Task<(int ac, int dc)?> ReadOnceAsync(string alias)
    {
        var r = await ProcessRunner.RunAsync("powercfg", $"/query SCHEME_CURRENT SUB_PROCESSOR {alias}", 8000);
        if (r.ExitCode != 0) return null;
        // The labels are translated on non-English Windows; the last two hex values are always AC then DC.
        var m = Regex.Matches(r.Output, @":\s*0x([0-9a-fA-F]+)\s*$", RegexOptions.Multiline);
        if (m.Count < 2) return null;
        int ac = Convert.ToInt32(m[^2].Groups[1].Value, 16), dc = Convert.ToInt32(m[^1].Groups[1].Value, 16);
        return (ac, dc);
    }

    public static Task ActivateAsync() => ProcessRunner.RunAsync("powercfg", "/setactive SCHEME_CURRENT", 8000);

    public static async Task<bool> WriteAsync(string alias, int ac, int dc)
    {
        var a = await ProcessRunner.RunAsync("powercfg", $"/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR {alias} {ac}", 8000);
        var d = await ProcessRunner.RunAsync("powercfg", $"/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR {alias} {dc}", 8000);
        return a.ExitCode == 0 && d.ExitCode == 0;
    }

    /// <summary>The CPU's base (non-turbo) speed in MHz from WMI, or null.</summary>
    public static readonly Lazy<int?> BaseMhz = new(() =>
    {
        try
        {
            using var s = new ManagementObjectSearcher("SELECT MaxClockSpeed FROM Win32_Processor");
            foreach (ManagementObject o in s.Get())
                using (o) if (o["MaxClockSpeed"] is uint v && v > 0) return (int)v;
        }
        catch { }
        return null;
    });

    public static readonly Lazy<bool> IsAmd = new(() =>
    {
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Manufacturer FROM Win32_Processor");
            foreach (ManagementObject o in s.Get())
                using (o) return (o["Manufacturer"] as string ?? "").Contains("AMD", StringComparison.OrdinalIgnoreCase);
        }
        catch { }
        return false;
    });

    /// <summary>Remember the plan's own values once, so "Undo" can put them back exactly.</summary>
    private static async Task SaveOriginalAsync()
    {
        var s = AppSettings.Current;
        if (!string.IsNullOrEmpty(s.CpuLimitOriginal)) return;
        var f = await ReadAsync("PROCFREQMAX");
        var f1 = await ReadAsync("PROCFREQMAX1");
        var b = await ReadAsync("PERFBOOSTMODE");
        s.CpuLimitOriginal = string.Join(",", new[]
        {
            f?.ac ?? 0, f?.dc ?? 0, f1?.ac ?? -1, f1?.dc ?? -1, b?.ac ?? -1, b?.dc ?? -1,
        });
        s.Save();
    }

    public static async Task<(int maxMhz, bool? boostOn)> CurrentAsync()
    {
        var f = await ReadAsync("PROCFREQMAX");
        var b = await ReadAsync("PERFBOOSTMODE");
        return (f?.ac ?? 0, b is { } v ? v.ac != 0 : null);
    }

    /// <summary>Apply a top speed (0 = no limit) and turbo on/off to the active plan, plugged in and on battery.</summary>
    public static async Task<(bool ok, string message)> ApplyAsync(int maxMhz, bool boostOff)
    {
        await SaveOriginalAsync();
        var s = AppSettings.Current;
        bool ok = await WriteAsync("PROCFREQMAX", maxMhz, maxMhz);
        await WriteAsync("PROCFREQMAX1", maxMhz, maxMhz); // only exists on hybrid CPUs; failure is fine

        var orig = Original();
        int boostAc = boostOff ? 0 : (orig is { } o && o[4] > 0 ? o[4] : 2);
        int boostDc = boostOff ? 0 : (orig is { } o2 && o2[5] > 0 ? o2[5] : 2);
        bool boostOk = await WriteAsync("PERFBOOSTMODE", boostAc, boostDc);
        await ProcessRunner.RunAsync("powercfg", "/setactive SCHEME_CURRENT", 8000); // makes Windows re-read the plan

        s.CpuMaxMhz = maxMhz; s.CpuBoostOff = boostOff; s.Save();
        string what = (maxMhz > 0 ? $"top speed {maxMhz / 1000.0:0.0} GHz" : "no speed limit") + ", turbo " + (boostOff ? "off" : "on");
        ActivityLog.Add("Thermals", "CPU limits → " + what);
        if (!ok && !boostOk) return (false, "Windows refused the change (see Activity Log). Is PC Optimizer running as administrator?");
        if (!ok) return (false, "Turbo was changed, but Windows refused the speed limit.");
        if (!boostOk) return (false, "The speed limit was set, but Windows refused the turbo setting.");
        return (true, "Applied: " + what + ". It belongs to the current power plan.");
    }

    private static int[]? Original()
    {
        var parts = AppSettings.Current.CpuLimitOriginal.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 6) return null;
        var v = new int[6];
        for (int i = 0; i < 6; i++) if (!int.TryParse(parts[i], out v[i])) return null;
        return v;
    }

    /// <summary>Put the plan's values back as they were before PC Optimizer changed them.</summary>
    public static async Task<string> UndoAsync()
    {
        var s = AppSettings.Current;
        var o = Original();
        await WriteAsync("PROCFREQMAX", o?[0] ?? 0, o?[1] ?? 0);
        if (o != null && o[2] >= 0) await WriteAsync("PROCFREQMAX1", o[2], o[3]);
        else await WriteAsync("PROCFREQMAX1", 0, 0);
        if (o != null && o[4] >= 0) await WriteAsync("PERFBOOSTMODE", o[4], o[5]);
        await ProcessRunner.RunAsync("powercfg", "/setactive SCHEME_CURRENT", 8000);
        s.CpuMaxMhz = 0; s.CpuBoostOff = false; s.CpuLimitOriginal = ""; s.Save();
        ActivityLog.Add("Thermals", "CPU limits removed (power plan values restored)");
        return "CPU speed limit and turbo are back to the power plan's own values.";
    }

    /// <summary>At start-up: the user may have switched power plans; put our limits on the active one too.</summary>
    public static async Task ReapplyAsync()
    {
        var s = AppSettings.Current;
        if (s.CpuMaxMhz <= 0 && !s.CpuBoostOff) return;
        var now = await CurrentAsync();
        if (now.maxMhz == s.CpuMaxMhz && now.boostOn == !s.CpuBoostOff) return;
        await ApplyAsync(s.CpuMaxMhz, s.CpuBoostOff);
    }
}

/// <summary>
/// GPU limits: on ASUS laptops the NVIDIA temperature target and dynamic boost (firmware settings, the same ones
/// Armoury Crate offers), and on any NVIDIA GPU a top graphics clock through nvidia-smi.
/// </summary>
public static class GpuLimits
{
    public const uint NvDynamicBoost = 0x00120098, NvTempTarget = 0x00120099;
    public static readonly int[] TempChoices = { 87, 85, 83, 80, 78, 75 };
    public static readonly int[] BoostChoices = { 25, 20, 15, 10, 5 };
    public static readonly int[] ClockChoices = { 1800, 1600, 1400, 1200, 1000, 800 };

    public static bool AsusTempSupported => AsusAcpi.Instance is { } a && a.Get(NvTempTarget) >= 0;
    public static bool AsusBoostSupported => AsusAcpi.Instance is { } a && a.Get(NvDynamicBoost) >= 0;
    public static bool NvidiaPresent => NvidiaGpu.SmiPath != null;

    /// <summary>Re-send the ASUS values; the firmware puts its own back whenever the fan mode changes.</summary>
    public static void ApplyAsus(AsusAcpi a)
    {
        var s = AppSettings.Current;
        if (s.GpuTempTarget > 0) a.Set(NvTempTarget, s.GpuTempTarget);
        if (s.GpuDynamicBoost > 0) a.Set(NvDynamicBoost, s.GpuDynamicBoost);
    }

    public static async Task<(bool ok, string message)> ApplyAsync(int tempTarget, int dynBoost, int maxClock)
    {
        var s = AppSettings.Current;
        var parts = new List<string>();
        bool ok = true;
        bool asusChanged = tempTarget != s.GpuTempTarget || dynBoost != s.GpuDynamicBoost;
        s.GpuTempTarget = tempTarget; s.GpuDynamicBoost = dynBoost;
        if (AsusAcpi.Instance is { } a && asusChanged)
        {
            await Task.Run(() =>
            {
                if (tempTarget == 0 || dynBoost == 0)
                    a.SetMode(s.AsusFanMode >= 0 ? s.AsusFanMode : Math.Max(0, a.Get(AsusAcpi.PerformanceMode))); // reload the mode's defaults
                FanSettings.ApplyAsus(a); // mode + curves + our GPU values
            });
            parts.Add("temperature target " + (tempTarget > 0 ? $"{tempTarget} °C" : "laptop default"));
            parts.Add("dynamic boost " + (dynBoost > 0 ? $"{dynBoost} W" : "laptop default"));
        }
        if (maxClock != s.GpuMaxClock && NvidiaGpu.SmiPath is { } smi)
        {
            var r = maxClock > 0
                ? await ProcessRunner.RunAsync(smi, $"--lock-gpu-clocks=0,{maxClock}", 15000)
                : await ProcessRunner.RunAsync(smi, "--reset-gpu-clocks", 15000);
            if (r.ExitCode == 0) { s.GpuMaxClock = maxClock; parts.Add("top clock " + (maxClock > 0 ? $"{maxClock} MHz" : "no limit")); }
            else
            {
                ok = false;
                parts.Add("the clock limit was refused by the NVIDIA driver (" + r.Output.Split('\n')[0].Trim() + ")");
            }
        }
        s.Save();
        if (parts.Count == 0) return (true, "Nothing changed.");
        ActivityLog.Add("Thermals", "GPU limits → " + string.Join(", ", parts));
        return (ok, (ok ? "Applied: " : "Partly applied: ") + string.Join(", ", parts) + ".");
    }

    /// <summary>At start-up: clock locks don't survive a restart, and the firmware may have reset its values.</summary>
    public static async Task ReapplyAsync()
    {
        var s = AppSettings.Current;
        if (s.GpuMaxClock > 0 && NvidiaGpu.SmiPath is { } smi)
            await ProcessRunner.RunAsync(smi, $"--lock-gpu-clocks=0,{s.GpuMaxClock}", 15000);
    }

    public static async Task<string> UndoAsync()
    {
        var r = await ApplyAsync(0, 0, 0);
        return r.ok ? "GPU temperature target, dynamic boost and clock are back to the laptop's defaults." : r.message;
    }
}
