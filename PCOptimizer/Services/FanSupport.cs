namespace PCOptimizer.Services;

public record FanFeature(string Feature, string State, string Advice)
{
    public bool Ok => State.StartsWith("Works") || State.StartsWith("Yes");
}

/// <summary>"What your laptop supports" for Fans &amp; Thermals: tested on this PC where possible, otherwise known model notes.</summary>
public static class FanSupport
{
    public static (string headline, List<FanFeature> list) Check()
    {
        var (maker, model) = DeviceInfo.Current.Value;
        var list = new List<FanFeature>();
        if (DeviceInfo.IsAsus && AsusAcpi.Instance is { } a)
        {
            int mode = a.Get(AsusAcpi.PerformanceMode);
            list.Add(new("Fan modes (Silent / Balanced / Turbo)", "Works", "The safest control – the BIOS keeps its own tested curves. Same as Fn+F5 / Armoury Crate."));
            list.Add(new("Fan speed reading", a.FanRpm(AsusAcpi.CpuFan) != null ? "Works (CPU and GPU fan)" : "Not reported", "Shown in rpm. Each fan is read separately: \"CPU 3100 · GPU 3200 rpm\"."));
            bool cpuCurve = a.ReadCurve(AsusAcpi.CpuFanCurve, mode < 0 ? 0 : mode) != null;
            bool gpuCurve = a.ReadCurve(AsusAcpi.GpuFanCurve, mode < 0 ? 0 : mode) != null;
            string curveAdvice = FanSettings.BiosIgnoresCurves
                ? $"Your model ({model}) reports curves but its BIOS is known to ignore custom ones – use Modes, or Direct control below."
                : "Custom curves are written to the BIOS and survive until the next mode change or restart (PC Optimizer re-applies them at start).";
            list.Add(new("CPU fan curve (BIOS)", cpuCurve ? (FanSettings.BiosIgnoresCurves ? "Readable, but ignored by this BIOS" : "Works") : "Not supported", cpuCurve ? curveAdvice : "This BIOS has no curve table – use the modes."));
            list.Add(new("GPU fan curve (BIOS)", gpuCurve ? (FanSettings.BiosIgnoresCurves ? "Readable, but ignored by this BIOS" : "Works") : "Not supported",
                gpuCurve ? curveAdvice + " Keep the GPU curve at least as high as the CPU one – the RTX GPU heats faster under games." : "No separate GPU curve on this model: the GPU fan follows the mode."));
            var sci = DirectFan.SciDriverVersion();
            string direct = DirectFan.Available ? $"Works ({DirectFan.FanCount} fans)" : DirectFan.SciTooNew(sci) ? "Blocked by driver " + sci : "Not available";
            list.Add(new("Direct fan control (CPU + GPU)", direct, DirectFan.Available
                ? $"Your ASUS driver {sci} allows it – PC Optimizer drives both fans from your curves and hands back to the BIOS if it stops. Don't let Windows Update install System Control Interface 3.1.41+."
                : DirectFan.SciTooNew(sci) ? "Use \"Install older ASUS driver (guided)\" on this page to get 3.1.38." : DirectFan.Problem ?? ""));
            list.Add(new("GPU temperature", "Works (ASUS sensor)", "Shows \"asleep\" while the RTX GPU is off to save battery – that's normal, not a fault."));
            return ($"{maker} {model}: fan modes, fan speeds and temperatures are supported" + (DirectFan.Available ? "; direct CPU + GPU fan control works." : "."), list);
        }
        if (DeviceInfo.IsDell)
        {
            list.Add(new("Thermal modes (Optimized / Cool / Quiet / Ultra)", DellThermal.CctkPath != null ? "Works" : "Needs Dell Command | Configure", "Dell sets the fan curves itself – there are no per-fan curves."));
            list.Add(new("Custom fan curves (CPU / GPU)", "Not supported", "Dell laptops don't allow custom curves. Pick Cool for lower temperatures, Quiet for less noise."));
            return ($"{maker} {model}: thermal modes only (Dell doesn't offer fan curves).", list);
        }
        list.Add(new("Fan control", "Not supported here", maker.Contains("Lenovo", StringComparison.OrdinalIgnoreCase) ? "Use Lenovo Vantage / Legion Toolkit (Fn+Q switches modes)."
            : maker.Contains("HP", StringComparison.OrdinalIgnoreCase) ? "Use OMEN Gaming Hub (OMEN/Victus) – Performance / Balanced / Quiet."
            : maker.Contains("MSI", StringComparison.OrdinalIgnoreCase) ? "Use MSI Center → Features → User Scenario (Cooler Boost for max fans)."
            : maker.Contains("Acer", StringComparison.OrdinalIgnoreCase) ? "Use NitroSense / PredatorSense." : "Your maker's own app controls the fans on this model."));
        list.Add(new("GPU fan curve", "Not available", "NVIDIA/AMD laptop GPUs share the laptop's fans – the maker's app or BIOS sets them, not the GPU driver."));
        return ($"{maker} {model}: PC Optimizer can show temperatures, but fan control on this brand is done by the maker's app.", list);
    }
}
