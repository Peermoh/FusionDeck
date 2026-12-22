using System.Diagnostics;

namespace PCOptimizer.Services;

/// <summary>One shared list of processes FusionDeck never ends (Performance "End task" and USB "Stop process").</summary>
public static class ProcessSafety
{
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Secure System", "Memory Compression", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "lsaiso", "svchost", "dwm", "fontdrvhost", "MsMpEng", "sihost", "ctfmon", "audiodg",
        "spoolsv", "explorer",
    };

    private static readonly string Self = SafeSelfName();
    private static string SafeSelfName() { try { using var p = Process.GetCurrentProcess(); return p.ProcessName; } catch { return ""; } }

    /// <summary>True for Windows core processes and FusionDeck itself. Pass the real process name (no ".exe").</summary>
    public static bool IsProtected(string processName)
    {
        var n = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName[..^4] : processName;
        return Protected.Contains(n) || (Self.Length > 0 && n.Equals(Self, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Start time of a process, or null when Windows won't say (protected or already closed).</summary>
    public static DateTime? StartTime(Process p) { try { return p.StartTime; } catch { return null; } }
}
