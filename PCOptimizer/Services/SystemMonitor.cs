using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PCOptimizer.Services;

/// <summary>Live CPU / RAM / disk readings via Win32 calls (no WMI dependency).</summary>
public class SystemMonitor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME { public uint Low; public uint High; public ulong Value => ((ulong)High << 32) | Low; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>();
        public uint dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX buffer);

    private ulong _lastIdle, _lastTotal;

    /// <summary>CPU usage % since the previous call.</summary>
    public double GetCpuUsage()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return 0;
        ulong total = kernel.Value + user.Value; // kernel time includes idle time
        ulong dIdle = idle.Value - _lastIdle, dTotal = total - _lastTotal;
        bool first = _lastTotal == 0;
        _lastIdle = idle.Value; _lastTotal = total;
        if (first || dTotal == 0) return 0;
        return Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
    }

    public (ulong total, ulong available, uint loadPercent) GetMemory()
    {
        var m = new MEMORYSTATUSEX();
        return GlobalMemoryStatusEx(m) ? (m.ullTotalPhys, m.ullAvailPhys, m.dwMemoryLoad) : (0, 0, 0);
    }

    public static DriveInfo? SystemDrive()
    {
        try { return new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!); } catch { return null; }
    }

    public static TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);

    public static string CpuName() =>
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "")?.ToString()?.Trim()
        ?? "Unknown CPU";

    public static string OsName()
    {
        const string key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var name = Registry.GetValue(key, "ProductName", "Windows")?.ToString() ?? "Windows";
        var build = Registry.GetValue(key, "CurrentBuild", "")?.ToString() ?? "";
        var ver = Registry.GetValue(key, "DisplayVersion", "")?.ToString() ?? "";
        // Windows 11 still reports "Windows 10" in ProductName; build 22000+ is Windows 11.
        if (int.TryParse(build, out var b) && b >= 22000) name = name.Replace("Windows 10", "Windows 11");
        return $"{name} {ver} (build {build})".Trim();
    }
}
