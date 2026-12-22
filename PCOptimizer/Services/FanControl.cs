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

    /// <summary>A short, readable name such as "ASUS TUF Gaming A15 (FA506QM)" instead of the raw firmware strings.</summary>
    public static string Friendly => Tidy(Current.Value.Maker, Current.Value.Model);

    internal static string Tidy(string maker, string model)
    {
        string m = maker.Trim();
        string lower = m.ToLowerInvariant();
        m = lower.Contains("asustek") || lower.StartsWith("asus") ? "ASUS"
          : lower.StartsWith("lenovo") ? "Lenovo"
          : lower.Contains("hewlett") || lower == "hp" ? "HP"
          : lower.StartsWith("dell") ? "Dell"
          : lower.Contains("micro-star") ? "MSI"
          : lower.StartsWith("acer") ? "Acer"
          : System.Text.RegularExpressions.Regex.Replace(m, @"[,\.]?\s+(inc|corp|corporation|co|ltd|limited|gmbh)\.?$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        string d = model.Trim();
        // Firmware often repeats the code: "… FA506QM_FA506QM".
        int us = d.LastIndexOf('_');
        if (us > 0)
        {
            string tail = d[(us + 1)..], head = d[..us];
            if (tail.Length > 0 && head.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) d = head;
        }
        // Put a trailing model code in brackets when there is a readable name before it.
        var words = d.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 3)
        {
            string last = words[^1];
            if (last.Length >= 5 && last.Any(char.IsDigit) && last.Any(char.IsLetter) && last.All(char.IsLetterOrDigit))
                d = string.Join(' ', words[..^1]) + $" ({last})";
        }
        if (m.Length == 0) return d.Length > 0 ? d : "this PC";
        return d.StartsWith(m, StringComparison.OrdinalIgnoreCase) ? d : $"{m} {d}".Trim();
    }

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

    private byte[] Call(uint method,byte[] args)=>Call(method,args,out _);
    private byte[] Call(uint method, byte[] args,out string issue)
    {
        var inBuf = new byte[8 + args.Length];
        BitConverter.GetBytes(method).CopyTo(inBuf, 0);
        BitConverter.GetBytes((uint)args.Length).CopyTo(inBuf, 4);
        args.CopyTo(inBuf, 8);
        var outBuf = new byte[16];
        lock (_gate){
            bool ok=DeviceIoControl(_h, ControlCode, inBuf, (uint)inBuf.Length, outBuf, (uint)outBuf.Length, out uint received, IntPtr.Zero);
            issue=!ok?$"ASUS driver read failed (Windows error {Marshal.GetLastWin32Error()}).":
                received<4?"The driver returned an incomplete reply.":"";
        }
        return outBuf;
    }

    private static byte[] Args(uint device, byte[] payload) => BitConverter.GetBytes(device).Concat(payload).ToArray();

    /// <summary>Value of a device, or negative if this laptop doesn't support it.</summary>
    public int Get(uint device)
    {
        int raw=BitConverter.ToInt32(Call(DSTS,Args(device,new byte[4])),0);
        return device==PerformanceMode ? DecodeMode(raw) : raw-65536;
    }
    internal (int Mode,string Reason) ProbePreset(){
        var bytes=Call(DSTS,Args(PerformanceMode,new byte[4]),out var error);
        if(error.Length>0)return (-1,error);
        int raw=BitConverter.ToInt32(bytes);
        int mode=DecodeMode(raw);
        return (mode,mode>=0?"":(raw&0x10000)==0?$"ASUS did not flag the preset as available (0x{raw:X8}).":$"This laptop's BIOS doesn't report the active preset (it answers 0x{raw:X8}: “supported”, not which one). Windows can't see it either, so FusionDeck remembers the one you pick.");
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

    /// <summary>
    /// The fan mode to show and use: what the BIOS reports, or – on laptops whose BIOS never reports it (e.g. FA506QM) –
    /// the one FusionDeck last set. Remembered = true in the second case. Mode -1 when neither is known.
    /// </summary>
    public (int Mode,bool Remembered) EffectiveMode()
    {
        int back=-1;
        try{back=Get(PerformanceMode);}catch{}
        if(back is >=0 and <=2)return (back,false);
        int saved=AppSettings.Current.AsusFanMode;
        return saved is >=0 and <=2 ? (saved,true) : (-1,false);
    }
    public static string ModeLabel(int mode,bool remembered)=>mode<0?"Not set yet":ModeName(mode)+(remembered?" (set by FusionDeck)":"");

    /// <summary>False when the last mode change was accepted but the BIOS can't report which preset is active.</summary>
    public bool ModeReadBack { get; private set; } = true;
    public bool SetMode(int mode)
    {
        if (mode is < 0 or > 2 || (mode == ModeTurbo && !AsusControl.OnCharger))return false;
        // Presence bit only: some BIOSes (e.g. FA506QM reporting mode 3) never read back a Silent/Balanced/Turbo value,
        // so "Get<0" would wrongly block every mode change.
        int raw=BitConverter.ToInt32(Call(DSTS,Args(PerformanceMode,new byte[4])),0);
        if (raw<0 || (raw & 0x10000)==0)return false;
        int status=Set(PerformanceMode, mode);
        int back=Get(PerformanceMode);
        if (back!=mode && !(back<0 && status!=unchecked((int)0xFFFFFFFE)))return false;   // 0xFFFFFFFE = ASUS "unsupported"   // accepted by the firmware even if it can't report it back
        ModeReadBack = back==mode;
        ActivityLog.Add("Fans", "Fan mode → " + ModeName(mode)+(ModeReadBack?"":" (firmware accepted; it does not report the active preset)"));
        return true;
    }

    public static string ModeName(int m) => m switch { ModeBalanced => "Balanced", ModeSilent => "Silent", ModeTurbo => "Turbo", _ => "not set" };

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
    private static System.Windows.Threading.DispatcherTimer? _timer;
    private static int _level, _coolTicks;
    private static bool _busy, _retry;
    private static string? _dellBefore;
    public static event Action<string>? Notify;
    public static int Level => _level;
    public static string Describe { get; private set; } = "Monitoring";
    internal static bool Active => _level>0 || _retry || AppSettings.Current.GuardCpuOriginal.Length!=0;

    public static async void Start()
    {
        if (_timer!=null) return;
        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += async (_, _) =>
        {
            if (_busy) return;
            _busy=true;
            try { await Tick(); }
            catch(Exception ex){ Describe="Guard check failed: "+ex.Message; }
            finally { _busy=false; }
        };
        if (AppSettings.Current.GuardCpuOriginal.Length!=0) await StepTo(0,null);
        _timer.Start();
    }

    /// <summary>On exit / Windows shutdown: stop watching and give the power plan its own CPU limits back,
    /// so the PC is never left slowed down while FusionDeck isn't running.</summary>
    public static async Task StopForExit()
    {
        _timer?.Stop(); _timer=null;
        if(!Active)return;
        _coolTicks=0;
        await StepTo(0,null);
    }

    internal static int NextLevel(int level,double temp,int threshold,int coolTicks)
    {
        if(temp>=threshold)return Math.Min(5,level+1);
        return temp<=threshold-10 && coolTicks>=15 ? Math.Max(0,level-1) : level;
    }

    private static async Task Tick()
    {
        var s=AppSettings.Current;
        if(!s.ThermalGuardEnabled)
        {
            _coolTicks=0;
            if(Active)await StepTo(0,null);
            return;
        }
        var t=await Task.Run(TemperatureService.ReadCelsius);
        if(!s.ThermalGuardEnabled)return;
        if(t is not double temp || !double.IsFinite(temp) || temp<=0)
        {
            _coolTicks=0;
            Describe="Temperature unavailable. Existing limits retained.";
            return;
        }
        int limit=s.ThermalThreshold;
        if(temp>=limit)StressTest.StopForHeat(temp,limit);
        _coolTicks=temp<=limit-10 && _level>0 ? _coolTicks+1 : 0;
        int target=NextLevel(_level,temp,limit,_coolTicks);
        if(target!=_level || _retry)
        {
            _coolTicks=0;
            await StepTo(target,(int)Math.Round(temp));
        }
        else Describe=_verified;
    }

    /// <summary>Gives the CPU its plan's own limits (boost, maximum speed) back right away. If it's still at the trigger
    /// temperature the guard steps in again on its next check, so this is safe to offer as a button.</summary>
    public static async Task<string> ReleaseNow()
    {
        _coolTicks=0;
        await StepTo(0,null);
        return _retry?Describe:"Temperature guard released its limits – CPU boost and full speed are back.";
    }
    static string _verified="Monitoring";
    private static async Task StepTo(int level,int? temp)
    {
        int old=_level;
        Describe=level==0?"Restoring CPU limits...":"Requesting lower CPU power...";
        try
        {
            string result=await CpuLimits.SetGuardAsync(level);
            _level=level;
            _retry=false;
            _verified=Describe=level==0?"Monitoring":result;
            string message=level==0?"Original CPU plan settings restored":$"CPU at {temp} °C - {result}";
            ActivityLog.Add("Fans",message);
            if(level>old && old==0) Notify?.Invoke(message);
        }
        catch(Exception ex)
        {
            Describe="Limit unverified. "+ex.Message;
            if(!_retry){ActivityLog.Add("Fans",Describe);Notify?.Invoke(Describe);}
            _retry=true;
            return;
        }
        if(DellThermal.CctkPath!=null && AsusAcpi.Instance==null)
        {
            if(old==0 && level>0){_dellBefore=await DellThermal.GetModeAsync();await DellThermal.SetModeAsync("Cool",null);}
            else if(old>0 && level==0)await DellThermal.SetModeAsync(
                DellThermal.Modes.FirstOrDefault(m=>m.Equals(_dellBefore,StringComparison.OrdinalIgnoreCase))??AppSettings.Current.DellThermalMode,null);
        }
    }
}

public static class FanSettings
{
    /// <summary>ASUS models where the BIOS is known to ignore custom curves (user report: FA506QM) – "modes only" by default.</summary>
    // Models whose BIOS is known to ignore custom curves. (FA506Q was listed before 1.4.44, but its curves do take effect.)
    private static readonly string[] CurvesIgnored = Array.Empty<string>();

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

