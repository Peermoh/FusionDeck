using System.Runtime.InteropServices;
using Microsoft.Win32;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>
/// ASUS laptop controls in the style of G-Helper / Armoury Crate, written for FusionDeck.
/// They use ASUS's ATKACPI firmware interface with the public setting IDs also used by the Linux kernel's asus-wmi
/// driver. Every setting reports a "present" bit, so each control is only shown when this laptop has it.
/// </summary>
public static class AsusControl
{
    public const uint GpuEco = 0x00090020, GpuMux = 0x00090016, PanelOverdrive = 0x00050019,
                      KbdBacklight = 0x00050021, BootSound = 0x00130022,
                      PptSpl = 0x001200A3, PptSppt = 0x001200A0, PptFppt = 0x001200C1;
    private const uint Present = 0x10000;

    private static AsusAcpi? A => AsusAcpi.Instance;
    private static uint Raw(uint dev) => A is { } a ? unchecked((uint)(a.Get(dev) + 65536)) : 0;

    /// <summary>True when this laptop's firmware has the setting.</summary>
    public static bool Has(uint dev)
    {
        if (A == null) return false;
        uint r = Raw(dev);
        return r != 0xFFFFFFFE && r != 0xFFFFFFFF && (r & Present) != 0;
    }

    public static bool Bit(uint dev) => (Raw(dev) & 1) != 0;

    // ------------------------------------------------------------------ GPU mode

    public enum GpuMode { Eco, Standard, Ultimate, Unknown }

    public static bool HasEco => Has(GpuEco);
    public static bool HasMux => Has(GpuMux);

    public static GpuMode CurrentGpuMode()
    {
        if (A == null || !HasEco) return GpuMode.Unknown;
        if (HasMux && !Bit(GpuMux)) return GpuMode.Ultimate; // MUX 0 = screen wired straight to the NVIDIA GPU
        return Bit(GpuEco) ? GpuMode.Eco : GpuMode.Standard;
    }

    /// <summary>Switch GPU mode. Ultimate (or leaving it) only takes effect after a restart.</summary>
    public static (bool ok, bool restart, string message) SetGpuMode(GpuMode mode)
    {
        if (A is not { } a) return (false, false, "Not an ASUS laptop.");
        var now = CurrentGpuMode();
        if (now == mode) return (true, false, "Already in that mode.");
        switch (mode)
        {
            case GpuMode.Eco:
                if (now == GpuMode.Ultimate) return (false, false, "Switch to Standard and restart first – Eco isn't possible in Ultimate mode.");
                a.Set(GpuEco, 1);
                break;
            case GpuMode.Standard:
                if (now == GpuMode.Ultimate) { a.Set(GpuMux, 1); Log("GPU mode → Standard (after restart)"); return (true, true, "Standard mode is set – restart Windows to finish."); }
                a.Set(GpuEco, 0);
                break;
            case GpuMode.Ultimate:
                if (!HasMux) return (false, false, "This laptop has no MUX switch, so Ultimate mode isn't available.");
                if (now == GpuMode.Eco) a.Set(GpuEco, 0);
                a.Set(GpuMux, 0);
                Log("GPU mode → Ultimate (after restart)");
                return (true, true, "Ultimate mode is set – restart Windows to finish.");
        }
        Thread.Sleep(500);
        bool ok = CurrentGpuMode() == mode;
        Log($"GPU mode → {mode}" + (ok ? "" : " (the firmware didn't confirm it)"));
        return (ok, false, ok ? $"GPU mode: {mode}." : "The laptop didn't switch. Close games and apps that use the NVIDIA GPU, then try again.");
    }

    // ------------------------------------------------------------------ CPU power limits (watts)

    public static bool HasPowerLimits => Has(PptSpl) || Has(PptSppt) || Has(PptFppt);

    /// <summary>Re-send the saved power limits; the firmware puts its own back on every fan-mode change.</summary>
    public static void ApplyPowerLimits(AsusAcpi a)
    {
        var s = AppSettings.Current;
        if (s.AsusSpl <= 0) return;
        if (Has(PptSpl)) a.Set(PptSpl, s.AsusSpl);
        if (Has(PptSppt)) a.Set(PptSppt, Math.Max(s.AsusSpl, s.AsusSppt));
        if (Has(PptFppt)) a.Set(PptFppt, Math.Max(Math.Max(s.AsusSpl, s.AsusSppt), s.AsusFppt));
    }

    public static string SetPowerLimits(int spl, int sppt, int fppt)
    {
        if (A is not { } a || !HasPowerLimits) return "Unsupported - ASUS power controls unavailable.";
        if (CurveTrial.Pending || StressTest.Running) return "Stop the CPU test before changing limits.";
        var s = AppSettings.Current;
        if (spl == 0 && sppt == 0 && fppt == 0)
        {
            int mode = s.AsusFanMode >= 0 ? s.AsusFanMode : a.Get(AsusAcpi.PerformanceMode);
            if (mode is <0 or >2 || (mode==AsusAcpi.ModeTurbo && !OnCharger) ||
                a.Set(AsusAcpi.PerformanceMode,mode)!=1 || a.Get(AsusAcpi.PerformanceMode)!=mode)
                return "Reset unconfirmed. Saved limits retained. Check the fan profile and AC power.";
            s.AsusSpl = s.AsusSppt = s.AsusFppt = 0;
            s.Save();
            FanSettings.ApplyAsus(a);
            Log("CPU power limits reset to the fan profile");
            return "Reset requested - fan profile confirmed. Default wattage is unverified.";
        }
        if (spl is <10 or >80 || sppt<spl || sppt>80 || fppt<sppt || fppt>100)
            return "Invalid power limits. No changes sent.";
        var requests = new[]{(PptSpl,spl),(PptSppt,sppt),(PptFppt,fppt)}.Where(x=>Has(x.Item1)).ToArray();
        if(requests.Length==0)return "Unsupported - no power limits found.";
        foreach(var (device,watts) in requests)
        {
            if(a.Set(device,watts)==1)continue;
            if(s.AsusSpl>0)ApplyPowerLimits(a);
            return "Unconfirmed - firmware rejected a request. Some limits may have changed. New values were not saved. Restore defaults before testing.";
        }
        s.AsusSpl = spl; s.AsusSppt = sppt; s.AsusFppt = fppt; s.Save();
        bool verified=requests.All(x=>a.Get(x.Item1)==x.Item2);
        string status=verified?"Verified - firmware settings match.":"Applied - firmware accepted the request. Readback unavailable or different.";
        Log($"CPU power requests {spl}/{sppt}/{fppt} W. "+status);
        return status+" Saved supported limits. Actual usage varies with load.";
    }

    // ------------------------------------------------------------------ screen, keyboard, boot sound

    public static bool HasOverdrive => Has(PanelOverdrive);
    public static bool Overdrive => Bit(PanelOverdrive);
    public static void SetOverdrive(bool on) { A?.Set(PanelOverdrive, on ? 1 : 0); Log("Screen overdrive → " + (on ? "on" : "off")); }

    public static bool HasKeyboard => Has(KbdBacklight);
    public static int KeyboardLevel => (int)(Raw(KbdBacklight) & 0x7F) is var v and <= 3 ? v : 0;
    /// <summary>Keyboard light level 0–3, or null when the firmware read failed or gave an out-of-range value.</summary>
    public static int? KeyboardLevelRead { get { try { return A == null ? null : (int)(Raw(KbdBacklight) & 0x7F) is var v and >= 0 and <= 3 ? v : null; } catch { return null; } } }
    public static void SetKeyboard(int level)
    {
        level = Math.Clamp(level, 0, 3);
        A?.Set(KbdBacklight, 0x80 | level);
        AppSettings.Current.AsusKbdLevel = level; AppSettings.Current.Save();
    }

    public static bool HasBootSound => Has(BootSound);
    public static bool BootSoundOn => Bit(BootSound);
    public static void SetBootSound(bool on) { A?.Set(BootSound, on ? 1 : 0); Log("Boot sound → " + (on ? "on" : "off")); }

    // ------------------------------------------------------------------ automatic switching on charger / battery

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);

    public static bool OnCharger => !GetSystemPowerStatus(out var p) || p.ACLineStatus != 0;

    private static bool _started;

    public static void Start()
    {
        if (_started) return;
        _started = true;
        var s = AppSettings.Current;
        if (s.AsusKbdLevel >= 0 && HasKeyboard) A?.Set(KbdBacklight, 0x80 | s.AsusKbdLevel);
        SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode is PowerModes.StatusChange or PowerModes.Resume) _ = Task.Run(async () => { await Task.Delay(1500); await ApplyAutoAsync(); });
        };
        _ = Task.Run(ApplyAutoAsync);
    }

    /// <summary>"Optimized" GPU (Eco on battery, Standard on the charger) and automatic screen refresh rate.</summary>
    public static async Task ApplyAutoAsync()
    {
        var s = AppSettings.Current;
        bool ac = OnCharger;
        try
        {
            if (s.AsusGpuAuto && HasEco)
            {
                var now = CurrentGpuMode();
                if (ac && now == GpuMode.Eco) SetGpuMode(GpuMode.Standard);
                else if (!ac && now == GpuMode.Standard)
                {
                    if (await NvidiaBusyAsync()) Log("Optimized GPU: stayed in Standard – the NVIDIA GPU is busy (a game or app is using it)");
                    else SetGpuMode(GpuMode.Eco);
                }
            }
            if (s.AsusRefreshAuto)
            {
                var rates = DisplayRate.Rates();
                if (rates.Count > 1)
                {
                    int want = ac ? rates.Max() : rates.Where(r => r >= 60).DefaultIfEmpty(rates.Min()).Min();
                    if (DisplayRate.Current() != want && DisplayRate.Set(want)) Log($"Screen → {want} Hz ({(ac ? "charger" : "battery")})");
                }
            }
        }
        catch (Exception ex) { Log(ex.Message); }
    }

    /// <summary>Is a game or app using the NVIDIA GPU right now? Only asks when the GPU is already awake.</summary>
    private static async Task<bool> NvidiaBusyAsync()
    {
        if (NvidiaGpu.SmiPath is not { } smi) return false;
        var r = await ProcessRunner.RunAsync(smi, "--query-gpu=utilization.gpu --format=csv,noheader,nounits", 8000);
        return r.ExitCode == 0 && int.TryParse(r.Output.Split('\n')[0].Trim(), out int u) && u > 3;
    }

    private static void Log(string msg) => ActivityLog.Add("ASUS", msg);
}

/// <summary>Refresh rate of the main display (e.g. 60 Hz / 144 Hz).</summary>
public static class DisplayRate
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency,
                    dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string? device, int mode, ref DEVMODE dm);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsExW(string? device, ref DEVMODE dm, IntPtr hwnd, uint flags, IntPtr param);
    private const int CurrentSettings = -1;
    private const uint DmDisplayFrequency = 0x400000, CdsUpdateRegistry = 1;

    private static DEVMODE New() => new() { dmDeviceName = "", dmFormName = "", dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };

    public static int Current(string? device = null)
    {
        var dm = New();
        return EnumDisplaySettingsW(device, CurrentSettings, ref dm) ? (int)dm.dmDisplayFrequency : 0;
    }

    public static string Resolution(string? device = null)
    {
        var dm = New();
        return EnumDisplaySettingsW(device, CurrentSettings, ref dm) ? $"{dm.dmPelsWidth}×{dm.dmPelsHeight}" : "";
    }

    /// <summary>Refresh rates the main display offers at its current resolution.</summary>
    public static List<int> Rates(string? device = null)
    {
        var cur = New();
        if (!EnumDisplaySettingsW(device, CurrentSettings, ref cur)) return new();
        var rates = new SortedSet<int>();
        for (int i = 0; ; i++)
        {
            var dm = New();
            if (!EnumDisplaySettingsW(device, i, ref dm)) break;
            if (dm.dmPelsWidth == cur.dmPelsWidth && dm.dmPelsHeight == cur.dmPelsHeight && dm.dmBitsPerPel == cur.dmBitsPerPel && dm.dmDisplayFrequency > 1)
                rates.Add((int)dm.dmDisplayFrequency);
        }
        return rates.ToList();
    }

    public static bool Set(int hz, string? device = null,bool temporary=false)
    {
        var dm = New();
        if (!EnumDisplaySettingsW(device, CurrentSettings, ref dm)) return false;
        dm.dmDisplayFrequency = (uint)hz;
        dm.dmFields = DmDisplayFrequency;
        return Rates(device).Contains(hz) && ChangeDisplaySettingsExW(device, ref dm, IntPtr.Zero, 2, IntPtr.Zero) == 0 && ChangeDisplaySettingsExW(device, ref dm, IntPtr.Zero, temporary?0:CdsUpdateRegistry, IntPtr.Zero) == 0;
    }
}
