using System.Diagnostics;

namespace PCOptimizer.Services;

internal static class ArmouryApp
{
    internal const string Name = "ArmouryCrate";
    internal sealed record Target(int Id, DateTime Started);
    internal sealed record Snapshot(bool Clear, Target? App, string Hint);

    internal static bool IsPresent()
    {
        try
        {
            var processes = Process.GetProcessesByName(Name);
            foreach (var p in processes) p.Dispose();
            return processes.Length != 0;
        }
        catch { return true; }
    }

    internal static string Helpers()
    {
        var names=new List<string>();
        try
        {
            foreach(var name in new[]{"ArmouryCrate.Service","ArmouryCrate.UserSessionHelper","ArmourySocketServer"})
            {
                var found=Process.GetProcessesByName(name);
                if(found.Length>0)names.Add(name);
                foreach(var process in found)process.Dispose();
            }
            return names.Count==0?"No known Armoury Crate helpers detected":"Background processes detected  ·  "+string.Join(", ",names);
        }
        catch{return "Background process check unavailable";}
    }

    internal static Snapshot Inspect()
    {
        try
        {
            var processes = Process.GetProcessesByName(Name);
            try
            {
                if (processes.Length == 0)
                    return new(true, null, "The desktop app is closed. Background processes are checked separately. Keep other tuning tools closed.");
                using var self = Process.GetCurrentProcess();
                foreach (var p in processes)
                    if (p.SessionId != 0 && p.SessionId == self.SessionId && !p.HasExited)
                        return new(false, new(p.Id, p.StartTime), "Close the app before testing. ASUS services and startup settings stay unchanged.");
                return new(false, null, "Detected outside this desktop session. Testing is blocked.");
            }
            finally { foreach (var p in processes) p.Dispose(); }
        }
        catch { return new(false, null, "Unable to verify Armoury Crate. Testing is blocked."); }
    }

    internal static bool Matches(Target expected, int id, DateTime started, string name, int session, int current) =>
        session != 0 && session == current && expected.Id == id && expected.Started == started &&
        string.Equals(name, Name, StringComparison.OrdinalIgnoreCase);

    internal static void Close(Target expected, bool force)
    {
        using var self = Process.GetCurrentProcess();
        using var p = Process.GetProcessById(expected.Id);
        _ = p.Handle; // Keep this process pinned through identity checks and exit.
        if (p.HasExited || !Matches(expected, p.Id, p.StartTime, p.ProcessName, p.SessionId, self.SessionId))
            throw new InvalidOperationException("The app changed. Check its status and try again.");
        if (force) p.Kill(entireProcessTree: false);
        else if (!p.CloseMainWindow()) return;
        p.WaitForExit(3500);
    }
}
