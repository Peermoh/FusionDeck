using System.Diagnostics;
using System.IO;

namespace PCOptimizer.Services;

/// <summary>
/// Starts programs and web links as the normal (not administrator) user.
/// PC Optimizer runs as administrator, and anything it starts directly would be too – a browser running as
/// administrator is a bad idea. Explorer (the taskbar/desktop) runs as the normal user, so the launch is
/// handed to it: explorer.exe passes the request to the running desktop, which starts the program.
/// </summary>
public static class UserLaunch
{
    /// <summary>Opens an http(s) link in the default browser, not elevated.</summary>
    public static bool Url(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http")) return false;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{u.AbsoluteUri}\"") { UseShellExecute = false }); return true; }
        catch { return false; }
    }

    /// <summary>Starts <paramref name="exe"/> with <paramref name="args"/> through a temporary shortcut opened by Explorer.</summary>
    public static void Program(string exe, string args)
    {
        var lnk = Path.Combine(Path.GetTempPath(), $"pcopt-{Guid.NewGuid():N}.lnk");
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host isn't available.");
        dynamic wsh = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic sc = wsh.CreateShortcut(lnk);
            sc.TargetPath = exe;
            sc.Arguments = args;
            sc.WorkingDirectory = Path.GetDirectoryName(exe);
            sc.Save();
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(wsh); }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{lnk}\"") { UseShellExecute = false });
        _ = Task.Delay(15_000).ContinueWith(_ => { try { File.Delete(lnk); } catch { } });
    }
}
