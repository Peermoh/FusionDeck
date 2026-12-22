namespace PCOptimizer.Services;

/// <summary>
/// One answer to "does this PC have it?", used by the menu tiles, the search, the tool lists, the Simple panel
/// and the gadget, so a feature that can't work here is not offered anywhere.
/// With Settings → "Hide features this PC doesn't support" off, ASUS/fan tools come back (greyed out on their page);
/// the undervolt stays hidden on other models either way, because it can never run there.
/// </summary>
public static class DeviceCaps
{
    static readonly Lazy<bool> _undervolt = new(() =>
    {
        try
        {
            var why = CurveTrial.BlockReason();
            // Only a missing PawnIO runtime still counts as "this model": the page then explains what's missing.
            return why == null || why.StartsWith("The supported PawnIO", StringComparison.Ordinal);
        }
        catch { return false; }
    });
    static readonly Lazy<bool> _temperature = new(() => { try { return TemperatureService.ReadCelsius() is > 0; } catch { return false; } });
    static readonly Lazy<bool> _gpuFan = new(() => { try { return AsusAcpi.Instance?.FanRpm(AsusAcpi.GpuFan) is > 0; } catch { return false; } });

    /// <summary>The undervolt (curve trials) only runs on ASUS FA506QM + Ryzen 9 5900HX.</summary>
    public static bool Undervolt => _undervolt.Value;
    public static bool AsusFirmware => AsusAcpi.Instance != null;
    public static bool DellCctk => DeviceInfo.IsDell && DellThermal.CctkPath != null;
    /// <summary>Fan speeds can be read (ASUS firmware).</summary>
    public static bool FanReadings => AsusFirmware;
    /// <summary>The firmware reports a second (GPU) fan with a non-zero speed.</summary>
    public static bool GpuFanReading => _gpuFan.Value;
    public static bool Temperature => _temperature.Value;
    /// <summary>The temperature guard can act (ASUS, or Dell with Command | Configure) and has a temperature to watch.</summary>
    public static bool TemperatureGuard => (AsusFirmware || DellCctk) && Temperature;

    static bool Hide => AppSettings.Current.HideUnsupported;

    /// <summary>Whether a tool (by its name in the menus, tabs or search) should be offered on this PC.</summary>
    public static bool ToolVisible(string? name)
    {
        if (string.IsNullOrEmpty(name)) return true;
        if (name is "CPU efficiency tuning" or "CPU undervolt" or "Undervolt") return Undervolt;
        if (!Hide) return true;
        return name switch
        {
            "Fan mode" => AsusFirmware || DeviceInfo.IsDell,
            "Fan control method" or "Fan control" or "Fan curve" => AsusFirmware,
            "Temperature threshold" or "Temperature limit" or "Temperature threshold (overheat guard)" => TemperatureGuard,
            "GPU mode" or "ASUS GPU mode (Eco / Standard / Ultimate / Optimized)" => AsusFirmware && (AsusControl.HasEco || AsusControl.HasMux),
            "CPU power limits" or "ASUS CPU power limits (SPL / PPT)" => AsusFirmware,
            "Keyboard backlight" or "Keyboard light" => AsusFirmware && AsusControl.HasKeyboard,
            "Performance mode" => AsusFirmware,
            "Background services" or "ASUS background services" => DeviceInfo.IsAsus,
            _ => true
        };
    }
}
