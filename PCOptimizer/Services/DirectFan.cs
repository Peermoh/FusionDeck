using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PCOptimizer.Services;

/// <summary>
/// Experimental "direct" ASUS fan control: PC Optimizer sets each fan's speed itself, once a second,
/// following your curve. Uses ASUS's own AsusWinIO64.dll (the one MyASUS uses for its fan test), loaded from
/// where ASUS installed it – it is not shipped with PC Optimizer.
///
/// Safety: speeds never go below the curve safety minimums; fans go back to automatic (BIOS) control when
/// the app exits, crashes, the PC sleeps, the temperature can't be read, or the control thread stops.
/// A small watchdog process does the same if PC Optimizer is killed outright.
/// </summary>
public static class DirectFan
{
    // ---------- the ASUS DLL (loaded at runtime) ----------
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void VoidFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int IntFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ByteFn(byte b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ShortFn(short s);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ulong ULongFn();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool SetDllDirectory(string? path);

    private static VoidFn? _init, _shutdown;
    private static IntFn? _fanCount, _fanRpm;
    private static ByteFn? _setIndex, _setTestMode;
    private static ShortFn? _setDuty;
    private static ULongFn? _cpuTemp;
    private static readonly object Io = new();

    public static string? DllPath { get; private set; }
    public static int FanCount { get; private set; }
    /// <summary>Why direct control isn't available (null when it is).</summary>
    public static string? Problem { get; private set; } = "Not checked yet";
    public static bool Available => Problem == null;

    /// <summary>Where ASUS System Control Interface / MyASUS put AsusWinIO64.dll.</summary>
    public static string? FindDll()
    {
        var roots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\DriverStore\FileRepository"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "ASUS"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ASUS"),
        };
        foreach (var root in roots.Where(Directory.Exists))
        {
            try
            {
                // Several driver versions can sit side by side in the driver store (e.g. after installing an older
                // one): use the folder of the version that's actually in use, then the newest.
                var inUse = SciDriverVersion();
                var dirs = root.EndsWith("FileRepository")
                    ? Directory.EnumerateDirectories(root, "asussci2*")
                        .OrderByDescending(d => inUse != null && Directory.EnumerateFiles(d, "*.inf").Any(i => AsusDriverHelper.InfVersion(i) == inUse))
                        .ThenByDescending(Directory.GetLastWriteTimeUtc)
                    : new[] { root }.AsEnumerable();
                foreach (var d in dirs)
                {
                    var hit = Directory.EnumerateFiles(d, "AsusWinIO64.dll", SearchOption.AllDirectories).FirstOrDefault();
                    if (hit != null) return hit;
                }
            }
            catch { }
        }
        return null;
    }

    private static bool Load()
    {
        if (_init != null) return true;
        DllPath = FindDll();
        if (DllPath == null) { Problem = "ASUS's AsusWinIO64.dll wasn't found. It comes with MyASUS / \"ASUS System Control Interface\" (ASUS support site → your model → Driver & Tools)."; return false; }
        try
        {
            SetDllDirectory(Path.GetDirectoryName(DllPath)); // its helper files live next to it
            var h = NativeLibrary.Load(DllPath);
            T F<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(h, name));
            _init = F<VoidFn>("InitializeWinIo");
            _shutdown = F<VoidFn>("ShutdownWinIo");
            _fanCount = F<IntFn>("HealthyTable_FanCounts");
            _setIndex = F<ByteFn>("HealthyTable_SetFanIndex");
            _setTestMode = F<ByteFn>("HealthyTable_SetFanTestMode");
            _setDuty = F<ShortFn>("HealthyTable_SetFanPwmDuty");
            _fanRpm = F<IntFn>("HealthyTable_FanRPM");
            _cpuTemp = F<ULongFn>("Thermal_Read_Cpu_Temperature");
            _init();
            return true;
        }
        catch (Exception ex) { _init = null; Problem = "ASUS's fan library couldn't be loaded: " + ex.Message; return false; }
        finally { SetDllDirectory(null); }
    }

    /// <summary>Read-only check (changes nothing): library loads, reports fans, fan RPM and CPU temperature look real.</summary>
    public static string Detect()
    {
        if (!DeviceInfo.IsAsus) { Problem = "Only for ASUS laptops."; return Problem; }
        lock (Io)
        {
            if (!Load()) return Problem!;
            try
            {
                FanCount = Math.Clamp(_fanCount!(), 0, 4);
                if (FanCount == 0) { Problem = "ASUS's fan library reports no fans on this laptop."; return Problem; }
                _setIndex!(0);
                int rpm = _fanRpm!();
                double? t = CpuTemp();
                if (t == null) { Problem = "ASUS's fan library can't read the CPU temperature here."; return Problem; }
                Problem = null;
                return $"Works: {FanCount} fan(s), fan 1 at {rpm} rpm, CPU {t:0} °C";
            }
            catch (Exception ex) { Problem = "ASUS's fan library failed its check: " + ex.Message; return Problem; }
        }
    }

    private static double? CpuTemp()
    {
        double? t = null;
        try { var v = _cpuTemp!(); if (v is > 15 and < 115) t = v; } catch { }
        // cross-check with the ACPI reading when it's there
        if (t == null && AsusAcpi.Instance?.CpuTempC() is int a) t = a;
        return t;
    }

    private static void SetFan(int index, int percent)
    {
        _setIndex!((byte)index);
        if (percent <= 0) { _setTestMode!(0); return; }       // 0 = automatic (BIOS)
        _setTestMode!(1);
        _setDuty!((short)Math.Round(Math.Clamp(percent, 0, 100) / 100.0 * 255));
    }

    /// <summary>Hands every fan back to the BIOS. Safe to call any time, from any thread.</summary>
    public static void ReleaseToBios(string why)
    {
        lock (Io)
        {
            if (_init == null) return;
            try { for (int i = 0; i < Math.Max(FanCount, 2); i++) SetFan(i, 0); } catch { }
        }
        try { File.Delete(ActiveFlag); } catch { }
        if (_running) ActivityLog.Add("Fans", "Direct control off – fans back to automatic: " + why);
    }

    // ---------- the control loop ----------
    private static Thread? _thread;
    private static volatile bool _running, _paused;
    private static Process? _watchdog;
    public static bool Running => _running;
    public static string LiveText { get; private set; } = "";
    public static event Action<string>? Stopped;
    private static readonly string ActiveFlag = Path.Combine(AppSettings.Folder, "direct-fan.active");

    public static bool Start(int[] cpuCurve, int[] gpuCurve)
    {
        if (_running) Stop("restarting");
        if (Detect() is var d && !Available) { ActivityLog.Add("Fans", "Direct control not started: " + d); return false; }
        var cpu = FanCurve.MakeSafe(cpuCurve).curve;
        var gpu = FanCurve.MakeSafe(gpuCurve).curve;
        _running = true; _paused = false;
        try { Directory.CreateDirectory(AppSettings.Folder); File.WriteAllText(ActiveFlag, Environment.ProcessId.ToString()); } catch { }
        StartWatchdog();
        _thread = new Thread(() => Loop(cpu, gpu)) { IsBackground = true, Name = "DirectFan", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        ActivityLog.Add("Fans", $"Direct control on ({FanCount} fan(s))");
        return true;
    }

    public static void Stop(string why)
    {
        if (!_running) return;
        ReleaseToBios(why);
        _running = false;
        try { _watchdog?.Kill(); } catch { }
        _watchdog = null;
        LiveText = "";
    }

    private static void Loop(int[] cpu, int[] gpu)
    {
        int failures = 0;
        var last = new int[4];
        try
        {
            while (_running)
            {
                if (_paused) { Thread.Sleep(500); continue; }
                double? t;
                lock (Io) t = CpuTemp();
                if (t == null)
                {
                    if (++failures >= 3) { Fail("temperature couldn't be read for 3 seconds"); return; }
                }
                else
                {
                    failures = 0;
                    double gpuT = AsusAcpi.Instance?.GpuTempC() is int g ? Math.Max(g, t.Value - 10) : t.Value;
                    var text = new List<string>();
                    lock (Io)
                    {
                        for (int i = 0; i < FanCount && _running; i++)
                        {
                            int target = i == 0 ? FanCurve.SpeedAt(cpu, t.Value) : FanCurve.SpeedAt(gpu, gpuT);
                            // speed up at once, slow down gently (max 5 % a second) so it isn't jumpy
                            int pct = target >= last[i] ? target : Math.Max(target, last[i] - 5);
                            if (t >= 95) pct = 100;
                            SetFan(i, Math.Max(pct, 1));
                            last[i] = pct;
                            text.Add($"{(i == 0 ? "CPU" : i == 1 ? "GPU" : "Fan " + (i + 1))} fan {pct} %");
                        }
                    }
                    LiveText = $"Direct control: {string.Join(", ", text)} at {t:0} °C";
                }
                Thread.Sleep(1000);
            }
        }
        catch (Exception ex) { Fail("control error: " + ex.Message); }
    }

    private static void Fail(string why)
    {
        ReleaseToBios(why);
        _running = false;
        LiveText = "";
        try { _watchdog?.Kill(); } catch { }
        Stopped?.Invoke("Direct fan control stopped – " + why + ". The fans are back on automatic (BIOS).");
    }

    // ---------- sleep / exit / crash ----------

    /// <summary>Called once at app start: release fans if the last run ended without doing so, and hook exit/sleep.</summary>
    public static void Init()
    {
        if (File.Exists(ActiveFlag)) { Detect(); ReleaseToBios("previous session ended unexpectedly"); }
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop("PC Optimizer closed");
        AppDomain.CurrentDomain.UnhandledException += (_, _) => Stop("PC Optimizer crashed");
        SystemEvents.SessionEnding += (_, _) => Stop("Windows signing out / shutting down");
        SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (!_running) return;
            if (e.Mode == PowerModes.Suspend) { _paused = true; lock (Io) { try { for (int i = 0; i < FanCount; i++) SetFan(i, 0); } catch { } } }
            else if (e.Mode == PowerModes.Resume) _ = Task.Delay(10_000).ContinueWith(_ => _paused = false); // let the hardware settle first
        };
    }

    private static void StartWatchdog()
    {
        try
        {
            _watchdog = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--fan-watchdog {Environment.ProcessId}")
            { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (Exception ex) { ActivityLog.Add("Fans", "Watchdog couldn't start: " + ex.Message); }
    }

    /// <summary>Runs in the separate watchdog process: waits for PC Optimizer to end, then hands the fans back.</summary>
    public static void RunWatchdog(int parentPid)
    {
        try { using var p = Process.GetProcessById(parentPid); p.WaitForExit(); } catch { }
        if (!File.Exists(ActiveFlag)) return; // it exited cleanly and already released
        Detect();
        ReleaseToBios("watchdog: PC Optimizer stopped unexpectedly");
    }

    // ---------- diagnostics ----------

    /// <summary>True for driver versions reported to hide the fans from this method (3.1.41.0 and newer).</summary>
    public static bool SciTooNew(string? v) => v != null && Version.TryParse(v, out var ver) && ver >= new Version(3, 1, 41, 0);

    /// <summary>Version of the "ASUS System Control Interface" driver (V3.1.41.0 is reported to break direct control; V3.1.38.0 works).</summary>
    public static string? SciDriverVersion()
    {
        try
        {
            using var s = new ManagementObjectSearcher("SELECT DeviceName, DriverVersion FROM Win32_PnPSignedDriver WHERE DeviceName LIKE '%System Control Interface%'");
            foreach (ManagementObject mo in s.Get()) using (mo) return (string?)mo["DriverVersion"];
        }
        catch { }
        return null;
    }
}
