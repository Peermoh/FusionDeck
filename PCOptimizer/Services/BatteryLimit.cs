using System.Management;
using Microsoft.Win32;

namespace PCOptimizer.Services;

/// <summary>
/// ASUS battery charge limit ("Battery Health Charging" in MyASUS): the laptop stops charging at the chosen %.
/// Set through ASUS's ATKACPI driver (setting 0x00120057, as G-Helper does), with ASUS's WMI class
/// AsusAtkWmi_WMNB as a fallback – the same setting MyASUS changes. Some ASUS laptops forget it after a restart or sleep, so PC Optimizer sets it again
/// when it starts and when the PC wakes up.
/// </summary>
public static class BatteryLimit
{
    private const uint ChargeLimitId = 0x00120057;

    private static ManagementObject? Atk()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM AsusAtkWmi_WMNB");
            foreach (ManagementObject o in s.Get()) return o;
        }
        catch { }
        return null;
    }

    private static uint Call(ManagementObject atk, string method, uint id, uint? value)
    {
        var inp = atk.GetMethodParameters(method);
        // ASUS names these Device_ID / Control_status; match loosely in case a model spells them differently
        var names = inp.Properties.Cast<PropertyData>().Select(p => p.Name).ToList();
        foreach (var n in names)
        {
            if (n.Contains("ID", StringComparison.OrdinalIgnoreCase)) inp[n] = id;
            else if (value != null) inp[n] = value.Value;
        }
        using var outp = atk.InvokeMethod(method, inp, null);
        if (outp == null) return 0;
        foreach (PropertyData p in outp.Properties)
            if (p.Value != null) try { return Convert.ToUInt32(p.Value); } catch { }
        return 0;
    }

    /// <summary>Null when this laptop supports a charge limit; otherwise why not.</summary>
    public static string? Problem()
    {
        if (!DeviceInfo.IsAsus) return "Charge limit is available on ASUS laptops (other makers use their own app, e.g. Lenovo Vantage, Dell Power Manager, HP's BIOS setting).";

        // 1st choice: the ATKACPI driver directly (like G-Helper) – it works even when ASUS's WMI layer fails
        if (AsusAcpi.Instance is { } acpi)
        {
            uint raw = unchecked((uint)(acpi.Get(ChargeLimitId) + 65536));
            // 0xFFFFFFFE = "no such setting". Many models can set the limit but don't report it, so anything else counts as supported.
            return raw == 0xFFFFFFFE ? "This ASUS model's firmware doesn't offer a charge limit." : null;
        }

        using var atk = Atk();
        if (atk == null) return "ASUS's firmware interface wasn't found. It comes with \"ASUS System Control Interface\" (installed with MyASUS, or from ASUS support / Windows Update).";
        try
        {
            var status = Call(atk, "DSTS", ChargeLimitId, null);
            return status == 0xFFFFFFFE ? "This ASUS model's firmware doesn't offer a charge limit." : null;
        }
        catch (Exception ex) { return "Couldn't read the charge limit setting: " + ex.Message + " (repair or update \"ASUS System Control Interface\" from ASUS support)."; }
    }

    /// <summary>Sets the limit now (40–100 %). 100 = charge fully.</summary>
    public static (bool ok, string message) Set(int percent)
    {
        percent = Math.Clamp(percent, 40, 100);
        string done = percent >= 100 ? "Charging to 100%." : $"Charging stops at {percent}%.";
        string? acpiError = null;
        if (AsusAcpi.Instance is { } acpi)
        {
            try
            {
                int r = acpi.Set(ChargeLimitId, percent);
                // 1 = done on most models; G-Helper doesn't check the answer, so only "no such setting" (-2) counts as failure
                if (r != -2) return (true, done);
                acpiError = "the firmware has no charge-limit setting";
            }
            catch (Exception ex) { acpiError = ex.Message; }
        }
        using var atk = Atk();
        if (atk == null) return (false, "Couldn't set the charge limit" + (acpiError != null ? $" ({acpiError})" : ": ASUS's firmware interface wasn't found") + ".");
        try
        {
            Call(atk, "DEVS", ChargeLimitId, (uint)percent);
            return (true, done);
        }
        catch (Exception ex) { return (false, "Couldn't set the charge limit: " + (acpiError ?? ex.Message)); }
    }

    /// <summary>Sets the saved limit again at start-up and after the PC wakes (some ASUS models reset it).</summary>
    public static void Install()
    {
        void Apply(string why)
        {
            var pct = AppSettings.Current.BatteryChargeLimit;
            if (pct is < 40 or >= 100) return;
            Task.Run(async () =>
            {
                await Task.Delay(why == "start" ? 3000 : 8000);
                var (ok, msg) = Set(pct);
                if (!ok) ActivityLog.Add("Battery", "Charge limit not applied: " + msg);
            });
        }
        Apply("start");
        SystemEvents.PowerModeChanged += (_, e) => { if (e.Mode == PowerModes.Resume) Apply("wake"); };
    }
}
