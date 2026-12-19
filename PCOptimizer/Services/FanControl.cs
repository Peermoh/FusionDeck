using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

public static class DeviceInfo
{
    public static readonly Lazy<(string Maker, string Model)> Current = new(() =>
    {
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem");
            foreach (ManagementObject o in s.Get())
                return ((o["Manufacturer"]?.ToString() ?? "").Trim(), (o["Model"]?.ToString() ?? "").Trim());
        }
        catch { }
        try
        {
            using var bios=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            return (bios?.GetValue("SystemManufacturer") as string ?? "",bios?.GetValue("SystemProductName") as string ?? "");
        }
        catch { return ("", ""); }
    });

    public static bool IsAsus => Current.Value.Maker.Contains("ASUS", StringComparison.OrdinalIgnoreCase);
    public static bool IsDell => Current.Value.Maker.Contains("Dell", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// ASUS laptops: talks to the ATKACPI device exposed by ASUS's "System Control Interface" driver
/// (the same no-extra-driver approach as the open-source G-Helper).
/// </summary>
public sealed class AsusAcpi
{
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, uint inSize, byte[] outBuf, uint outSize, out uint returned, IntPtr overlapped);

    private const uint ControlCode = 0x0022240C;
    private const uint DSTS = 0x53545344, DEVS = 0x53564544;
    public const uint PerformanceMode = 0x00120075;
    public const uint CpuFan = 0x00110013, GpuFan = 0x00110014;
    public const uint CpuFanCurve = 0x00110024, GpuFanCurve = 0x00110025;
    public const uint CpuTemp = 0x00120094, GpuTemp = 0x00120097;

    public const int ModeBalanced = 0, ModeTurbo = 1, ModeSilent = 2;

    private readonly SafeFileHandle _h;
    private readonly object _gate = new();

    private AsusAcpi(SafeFileHandle h) => _h = h;

    private static readonly Lazy<AsusAcpi?> _instance = new(() =>
    {
        if (!DeviceInfo.IsAsus) return null;
        var h = CreateFile(@"\\.\ATKACPI", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
        return h.IsInvalid ? null : new AsusAcpi(h);
    });
    public static AsusAcpi? Instance => _instance.Value;

    private byte[] Call(uint method, byte[] args)
    {
        var inBuf = new byte[8 + args.Length];
        BitConverter.GetBytes(method).CopyTo(inBuf, 0);
        BitConverter.GetBytes((uint)args.Length).CopyTo(inBuf, 4);
        args.CopyTo(inBuf, 8);
        var outBuf = new byte[16];
        lock (_gate) DeviceIoControl(_h, ControlCode, inBuf, (uint)inBuf.Length, outBuf, (uint)outBuf.Length, out _, IntPtr.Zero);
        return outBuf;
    }

    private static byte[] Args(uint device, byte[] payload) => BitConverter.GetBytes(device).Concat(payload).ToArray();

    /// <summary>Value of a device, or negative if this laptop doesn't support it.</summary>
    public int Get(uint device)
    {
        int raw=BitConverter.ToInt32(Call(DSTS,Args(device,new byte[4])),0);
        return device==PerformanceMode ? DecodeMode(raw) : raw-65536;
    }
    internal static int DecodeMode(int raw)
    {
        // Keep the firmware presence bit requirement. Ignore extra status bits above the mode byte.
        if(raw<0 || (raw & 0x10000)==0)return -1;
        int mode=raw & 0xff;
        return mode<=2 ? mode : -1;
    }

    public int Set(uint device, int value) => BitConverter.ToInt32(Call(DEVS, Args(device, BitConverter.GetBytes(value))), 0);

    public const uint TufRgb=0x00100056;
    public static bool SupportsRgb => DeviceInfo.IsAsus && DeviceInfo.Current.Value.Model.Contains("TUF",StringComparison.OrdinalIgnoreCase) && AsusControl.Has(TufRgb);
    internal static byte[] LightingPacket(int mode,byte[] rgb,int speed){
        if(mode is <0 or >3 || speed is <0 or >2 || rgb.Length!=3)throw new ArgumentException("Invalid lighting preset.");
        return [0xb4,(byte)mode,rgb[0],rgb[1],rgb[2],(byte)(225+10*speed),0,0];
    }
    public bool SetLighting(int mode,byte[] rgb,int speed){
        if(!SupportsRgb)return false;
        return BitConverter.ToInt32(Call(DEVS,Args(TufRgb,LightingPacket(mode,rgb,speed))),0)==1;
    }
    public int? CpuTempC() => Get(CpuTemp) is var t and > 0 and < 120 ? t : null;
    public int? GpuTempC() => Get(GpuTemp) is var t and > 0 and < 120 ? t : null;
    public int? FanRpm(uint fan) => Get(fan) is var f and >= 0 and < 200 ? f * 100 : null;

    public bool SetMode(int mode)
    {
        if (mode is < 0 or > 2 || (mode == ModeTurbo && !AsusControl.OnCharger))return false;
        if (Get(PerformanceMode)<0)return false;
        Set(PerformanceMode, mode);
        if (Get(PerformanceMode)!=mode)return false;
        ActivityLog.Add("Fans", "Fan mode → " + ModeName(mode));
        return true;
    }

    public static string ModeName(int m) => m switch { ModeBalanced => "Balanced", ModeSilent => "Silent", ModeTurbo => "Turbo", _ => $"Unknown ({m})" };

    /// <summary>The BIOS default curve for a mode: 8 temperatures then 8 fan percentages. Null if unsupported.</summary>
    public int[]? ReadCurve(uint fanCurveDevice, int mode)
    {
        int fanMode = mode switch { ModeTurbo => 2, ModeSilent => 1, _ => 0 }; // ASUS swaps these here
        var b = Call(DSTS, Args(fanCurveDevice, BitConverter.GetBytes(fanMode)));
        var curve = b.Select(x => (int)x).ToArray();
        return FanCurve.LooksValid(curve) ? curve : null;
    }

    public void WriteCurve(uint fanCurveDevice, int[] safeCurve)
    {
        var payload = safeCurve.Select(v => (byte)v).ToArray();
        Call(DEVS, Args(fanCurveDevice, payload));
    }
}

/// <summary>Dell: BIOS thermal modes through Dell Command | Configure (manual fan RPM is not offered on Latitude).</summary>
public static class DellThermal
{
    public static readonly string[] Modes = { "Optimized", "Cool", "Quiet", "UltraPerformance" };

    public static string? CctkPath =>
        new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Dell\Command Configure\X86_64\cctk.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Dell\Command Configure\X86_64\cctk.exe"),
        }.FirstOrDefault(File.Exists);

    public static async Task<string?> GetModeAsync()
    {
        if (CctkPath is not { } cctk) return null;
        var r = await ProcessRunner.RunAsync(cctk, "--ThermalManagement");
        var line = r.Output.Split('\n').FirstOrDefault(l => l.Contains("ThermalManagement=", StringComparison.OrdinalIgnoreCase));
        return line?.Split('=').Last().Trim();
    }

    public static async Task<(bool ok, string message)> SetModeAsync(string mode, string? biosPassword)
    {
        if (CctkPath is not { } cctk) return (false, "Dell Command | Configure is not installed.");
        if (!Modes.Contains(mode)) return (false, "Unknown mode.");
        var args = $"--ThermalManagement={mode}" + (string.IsNullOrEmpty(biosPassword) ? "" : $" --ValSetupPwd=\"{biosPassword.Replace("\"", "")}\"");
        var r = await ProcessRunner.RunAsync(cctk, args);
        bool ok = r.ExitCode == 0;
        ActivityLog.Add("Fans", ok ? $"Dell thermal mode → {mode}" : "Dell thermal mode change failed");
        return (ok, ok ? $"Thermal mode set to {mode}." :
            (r.Output.Contains("password", StringComparison.OrdinalIgnoreCase) ? "A BIOS admin password is set – enter it and try again. " : "") + r.Output);
    }
}

/// <summary>Switches to a cooling mode while the CPU stays above a threshold, then switches back.</summary>
public static class ThermalGuard
{
    // Levels: 1 = fans to maximum + CPU turbo off; 2.. = Windows' "maximum processor state" 90 → 50 %.
    private static readonly int[] StatePct = { 99, 90, 80, 70, 60, 50 };
    private static System.Windows.Threading.DispatcherTimer? _timer;
    private static int _level, _hotTicks, _coolTicks;
    private static bool _busy;
    private static string? _dellBefore;
    public static event Action<string>? Notify;
    public static int Level => _level;
    public static string Describe => _level <= 0 ? "not limiting"
        : _level == 1 ? "CPU turbo off"
        : $"CPU turbo off, limited to {StatePct[Math.Min(_level, StatePct.Length) - 1]} %";

    public static void Start()
    {
        _ = RestoreAfterCrashAsync();
        _timer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) }; // Ryzen laptops heat up in seconds
        _timer.Tick += async (_, _) => { if (_busy) return; _busy = true; try { await Tick(); } finally { _busy = false; } };
        _timer.Start();
    }

    /// <summary>The app was closed (or crashed) while the CPU was limited: put the power plan back.</summary>
    private static async Task RestoreAfterCrashAsync()
    {
        if (AppSettings.Current.GuardCpuOriginal.Length == 0) return;
        try { await RestoreCpuAsync(); ActivityLog.Add("Fans", "Restored the CPU settings the temperature guard had limited before FusionDeck closed"); }
        catch (Exception ex) { ActivityLog.Add("Fans", ex.Message); }
    }

    private static async Task Tick()
    {
        var s = AppSettings.Current;
        if (!s.ThermalGuardEnabled) { if (_level > 0) await StepTo(0, null); return; }
        var t = await Task.Run(TemperatureService.ReadCelsius);
        if (t is not { } temp) return;
        int limit = s.ThermalThreshold;

        if (temp >= limit)
        {
            _coolTicks = 0;
            _hotTicks++;
            bool emergency = temp >= limit + 5;                    // well over: act on every reading (every 2 s)
            if (_level < StatePct.Length && (emergency || _hotTicks >= 3)) // otherwise every 6 s above the limit
            {
                _hotTicks = 0;
                await StepTo(_level + 1, (int)Math.Round(temp));
            }
        }
        else if (temp <= limit - 10 && _level > 0)
        {
            _hotTicks = 0;
            if (++_coolTicks >= 15) { _coolTicks = 0; await StepTo(_level - 1, (int)Math.Round(temp)); } // one step back every 30 s cool
        }
        else { _hotTicks = 0; _coolTicks = 0; }
    }

    private static async Task StepTo(int level, int? temp)
    {
        level = Math.Clamp(level, 0, StatePct.Length);
        if (level == _level) return;
        var s = AppSettings.Current;
        int old = _level;
        _level = level;

        if (old == 0 && level > 0)
        {
            // fans: on Dell, the BIOS "Cool" mode. Not on ASUS: its Turbo mode also raises the CPU's power limit,
            // which makes more heat – the fans already run near full speed at these temperatures in any mode.
            if (DellThermal.CctkPath != null && AsusAcpi.Instance == null) { _dellBefore = await DellThermal.GetModeAsync(); await DellThermal.SetModeAsync("Cool", null); }
            // remember the plan's CPU values before touching them (kept in settings in case the app closes)
            var st = await CpuLimits.ReadAsync("PROCTHROTTLEMAX");
            var bo = await CpuLimits.ReadAsync("PERFBOOSTMODE");
            s.GuardCpuOriginal = $"{st?.ac ?? 100},{st?.dc ?? 100},{bo?.ac ?? -1},{bo?.dc ?? -1}";
            s.Save();
        }

        if (level > 0)
        {
            int pct = StatePct[level - 1];
            await CpuLimits.WriteAsync("PERFBOOSTMODE", 0, 0);       // turbo off
            var saved = s.GuardCpuOriginal.Split(',');
            int GuardLimit(int index) => saved.Length > index && int.TryParse(saved[index], out int limit) && limit >= 0 ? Math.Min(limit, pct) : pct;
            await CpuLimits.WriteAsync("PROCTHROTTLEMAX", GuardLimit(0), GuardLimit(1));  // 99 % also stops turbo on most CPUs
            await CpuLimits.ActivateAsync();
            string what = Describe;
            ActivityLog.Add("Fans", (temp is { } tt ? $"CPU at {tt} °C – " : "") + what);
            if (level > old) Notify?.Invoke((temp is { } t2 ? $"CPU reached {t2} °C – " : "") + what + ".");
            return;
        }

        // level 0: everything back
        await RestoreCpuAsync();
        if (DellThermal.CctkPath != null && AsusAcpi.Instance == null)
            await DellThermal.SetModeAsync(DellThermal.Modes.FirstOrDefault(m => m.Equals(_dellBefore, StringComparison.OrdinalIgnoreCase)) ?? s.DellThermalMode, null);
        ActivityLog.Add("Fans", "Temperature back to normal – CPU speed restored");
    }

    private static async Task RestoreCpuAsync()
    {
        var s = AppSettings.Current;
        var p = s.GuardCpuOriginal.Split(',');
        if (p.Length == 4 && p.All(x => int.TryParse(x, out _)))
        {
            var v = p.Select(int.Parse).ToArray();
            await CpuLimits.WriteAsync("PROCTHROTTLEMAX", v[0], v[1]);
            if (v[2] >= 0) await CpuLimits.WriteAsync("PERFBOOSTMODE", v[2], v[3]);
            await CpuLimits.ActivateAsync();
        }
        s.GuardCpuOriginal = ""; s.Save();
    }
}

public static class FanSettings
{
    /// <summary>ASUS models where the BIOS is known to ignore custom curves (user report: FA506QM) – "modes only" by default.</summary>
    private static readonly string[] CurvesIgnored = { "FA506Q" };

    public static bool BiosIgnoresCurves =>
        CurvesIgnored.Any(m => DeviceInfo.Current.Value.Model.Contains(m, StringComparison.OrdinalIgnoreCase));

    /// <summary>The fan method in use: the saved choice, or the per-model default.</summary>
    public static string Method
    {
        get
        {
            var m = AppSettings.Current.AsusFanMethod;
            if (m is "modes" or "bios" or "direct") return m;
            return BiosIgnoresCurves ? "modes" : (AppSettings.Current.AsusCustomCurves ? "bios" : "modes");
        }
    }

    public static string MethodName(string m) => m switch
    {
        "bios" => "BIOS fan curve",
        "direct" => "Direct control (FusionDeck drives the fans)",
        _ => "Fan modes only (Silent / Balanced / Turbo)",
    };

    /// <summary>Re-applies the saved ASUS mode, plus the curve the chosen method needs
    /// (the BIOS forgets curves on reboot / mode change).</summary>
    public static void ApplyAsus(AsusAcpi a)
    {
        var s = AppSettings.Current;
        if (s.AsusFanMode >= 0 && a.Get(AsusAcpi.PerformanceMode)!=s.AsusFanMode) a.SetMode(s.AsusFanMode);
        bool curves = s.AsusCpuCurve.Length == 16 && s.AsusGpuCurve.Length == 16;
        switch (Method)
        {
            case "bios" when s.AsusCustomCurves && curves:
                Thread.Sleep(300); // give the BIOS a moment after a mode change
                a.WriteCurve(AsusAcpi.CpuFanCurve, FanCurve.MakeSafe(s.AsusCpuCurve).curve);
                a.WriteCurve(AsusAcpi.GpuFanCurve, FanCurve.MakeSafe(s.AsusGpuCurve).curve);
                ActivityLog.Add("Fans", "Custom fan curves applied (BIOS)");
                break;
            case "direct" when curves:
                if (!DirectFan.Running) DirectFan.Start(s.AsusCpuCurve, s.AsusGpuCurve);
                break;
        }
        if (s.GpuTempTarget > 0 || s.GpuDynamicBoost > 0 || s.AsusSpl > 0)
        {
            Thread.Sleep(200);
            GpuLimits.ApplyAsus(a);            // the firmware resets the GPU values
            AsusControl.ApplyPowerLimits(a);   // and the CPU power limits on every mode change
        }
    }
}

