using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using PCOptimizer.Helpers;
namespace PCOptimizer.Services;

// Exactly one temporary profile. No permanent group policies or changes to other rules.
public static class FocusSession
{
    private const string Rule = "PCOptimizer-Focus-238";
    private static readonly DispatcherTimer Watch = new() { Interval = TimeSpan.FromSeconds(3) };
    private static readonly SemaphoreSlim Gate = new(1,1);
    private static string target = "", previous = "", applied = "";
    private static volatile bool capped, exiting;
    public static bool Running => target.Length > 0 || capped || previous.Length > 0;
    public static bool Busy => Gate.CurrentCount == 0;
    public static string Status {get; private set;} = "Choose a running app. Changes end when it closes or you press Stop.";
    static FocusSession()
    {
        Watch.Tick += async (_,_) => {
            if (Busy || target.Length == 0) return;
            if (!Alive(target)) await Stop();
        };
    }
    private static bool Alive(string app)
    {
        var list = Process.GetProcessesByName(app);
        foreach (var p in list) p.Dispose();
        return list.Length > 0;
    }
    public static string[] Apps()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p) try {
                if (p.SessionId != 0 && p.Id != Environment.ProcessId && Regex.IsMatch(p.ProcessName,@"\A[a-zA-Z0-9_][a-zA-Z0-9_. -]{0,78}\z"))
                    names.Add(p.ProcessName);
            } catch { }
        }
        return names.ToArray();
    }
    private static Task<CommandResult> Qos(string script) => Task.Run(() => ProcessRunner.RunAsync(
        System.IO.Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
        "-NoProfile -NonInteractive -Command \"$ErrorActionPreference='Stop'; "+script+"\"",15000));
    private static async Task<bool> Clear()
    {
        if (capped)
        {
            var result = await Qos($"if (Get-NetQosPolicy -PolicyStore ActiveStore | Where-Object Name -eq '{Rule}') {{ Remove-NetQosPolicy -Name '{Rule}' -PolicyStore ActiveStore -Confirm:$false }}").ConfigureAwait(false);
            if (result.ExitCode == 0) capped=false;
        }
        if (previous != "")
        {
            var mode = PerformanceService.GetPowerMode();
            if (mode != null && (mode != applied || PerformanceService.SetPowerMode(previous).ok)) previous="";
        }
        target="";
        return !Running;
    }
    public static async Task Start(string app, string rival, int mbps, string mode)
    {
        if (!Gate.Wait(0)) return;
        try {
            if (Running || exiting) return;
            if (app == "" || !Alive(app)) { Status = "Select a running app first."; return; }
            if (rival == "" && mode == "") { Status="Select a power mode or an upload limit."; return; }
            if (rival != "")
            {
                if (rival.Equals(app,StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(rival,@"\A[a-zA-Z0-9_][a-zA-Z0-9_. -]{0,78}\z") || mbps is < 1 or > 1000)
                { Status="Choose a different background app."; return; }
                Status="Applying Windows upload policy…";
                var r = await Qos($"New-NetQosPolicy -PolicyStore ActiveStore -Name '{Rule}' -AppPathNameMatchCondition '{rival}.exe' -ThrottleRateActionBitsPerSecond {mbps*1000000L} -NetworkProfile All -Confirm:$false | Out-Null").ConfigureAwait(false);
                if (r.ExitCode != 0) { Status="Windows could not create the upload policy. Check QoS support and permissions."; return; }
                capped=true;
            }
            if (exiting) { await Clear().ConfigureAwait(false); return; }
            string detail="";
            if (mode != "")
            {
                var before=PerformanceService.GetPowerMode();
                if (before == mode) detail=" · "+mode;
                else if (before is not (null or "Custom") && PerformanceService.SetPowerMode(mode).ok)
                { previous=before; applied=mode; detail=" · "+mode; }
                else { detail=" · Power mode unavailable"; if (!capped) { Status="Power mode unavailable with this plan."; return; } }
            }
            target=app;
            Status=app+detail+(capped ? $" · {rival} upload capped at {mbps} Mbps" : "");
            _ = Watch.Dispatcher.InvokeAsync(() => { if (Running && !exiting) Watch.Start(); });
        } finally { Gate.Release(); }
    }
    public static async Task Stop()
    {
        Watch.Stop();
        await Gate.WaitAsync().ConfigureAwait(false);
        try { Status = await Clear().ConfigureAwait(false) ? "Session ended." : "Restore incomplete. Retry Stop. Temporary QoS expires on restart."; }
        finally { Gate.Release(); }
    }
    public static async Task ExitAsync()
    {
        exiting=true;
        if (Running || Busy) await Stop().ConfigureAwait(false);
    }
}
