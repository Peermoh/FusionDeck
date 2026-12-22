using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

public record PowerPlan(Guid Id, string Name, bool IsActive)
{
    public string Display => IsActive ? $"{Name}  (active)" : Name;
}

public record RestorePoint(uint Sequence, string Description, DateTime Created, string Type)
{
    public string Display => $"{Created:yyyy-MM-dd HH:mm}   {Description}";
}

public record ProcessRow(int Pid, string Name, long WorkingSet, string Path = "", string About = "", DateTime? Started = null)
{
    public string MemoryText => Format.Bytes(WorkingSet);
    public bool HasAbout => About.Length > 0;
    public string Tip => $"{Name}  (PID {Pid})\n{Path}" + (HasAbout ? "\n\n" + About : "");
}

public static partial class PerformanceService
{
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid UltimatePerformanceTemplate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    [GeneratedRegex(@"([0-9a-fA-F\-]{36})[ \t]+\(([^\r\n]+)\)[ \t]*(\*)?")]
    private static partial Regex PlanLine();

    public static async Task<List<PowerPlan>> GetPowerPlansAsync()
    {
        var r = await ProcessRunner.RunAsync("powercfg", "/list");
        var plans = new List<PowerPlan>();
        foreach (Match m in PlanLine().Matches(r.Output))
            // Plans made by the previous release keep their Windows name; show and treat them as ours.
            plans.Add(new PowerPlan(Guid.Parse(m.Groups[1].Value), m.Groups[2].Value == LegacyPlanName ? OurPlanName : m.Groups[2].Value, m.Groups[3].Success));
        return plans;
    }

    public static async Task<bool> SetActiveAsync(PowerPlan plan)
    {
        var r = await ProcessRunner.RunAsync("powercfg", $"/setactive {plan.Id}");
        ActivityLog.Add("Performance", r.ExitCode == 0 ? $"Power plan set to \"{plan.Name}\"" : $"Could not set power plan: {r.Output}");
        return r.ExitCode == 0;
    }

    public const string OurPlanName = "High performance (FusionDeck)";
    public const string LegacyPlanName = "High performance (PC Optimizer)";
    private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");

    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidText();

    // ---------- Modern Standby detection ----------

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(int level, IntPtr inBuf, uint inLen, byte[] outBuf, uint outLen);

    /// <summary>True on "Modern Standby" (S0 low-power idle) PCs. Windows only offers the Balanced plan on these
    /// and refuses or hides High / Ultimate Performance.</summary>
    public static bool IsModernStandby()
    {
        try
        {
            var buf = new byte[76]; // SYSTEM_POWER_CAPABILITIES
            return CallNtPowerInformation(4 /* SystemPowerCapabilities */, IntPtr.Zero, 0, buf, (uint)buf.Length) == 0 && buf[20] != 0; // AoAc
        }
        catch { return false; }
    }

    // ---------- Windows "power mode" (Settings → Power → Power mode) ----------

    public static readonly (string Name, Guid Id)[] PowerModes =
    {
        ("Best power efficiency", new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a")),
        ("Balanced", Guid.Empty),
        ("Best performance", new Guid("ded574b5-45a0-4f42-8737-46345c09c238")),
    };

    [DllImport("powrprof.dll")] private static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveOverlayScheme(Guid overlay);

    /// <summary>Current power mode name, or null if this Windows doesn't support power modes.</summary>
    public static string? GetPowerMode()
    {
        try
        {
            if (PowerGetEffectiveOverlayScheme(out var g) != 0) return null;
            return PowerModes.FirstOrDefault(m => m.Id == g).Name ?? "Custom";
        }
        catch { return null; }
    }

    public static (bool ok, string message) SetPowerMode(string name)
    {
        var mode = PowerModes.FirstOrDefault(m => m.Name == name);
        if (mode.Name == null) return (false, "Unknown power mode.");
        try
        {
            uint rc = PowerSetActiveOverlayScheme(mode.Id);
            ActivityLog.Add("Performance", rc == 0 ? $"Windows power mode → {name}" : $"Power mode change failed (code {rc})");
            return rc == 0 ? (true, $"Windows power mode set to {name}.")
                           : (false, $"Windows refused the power mode change (code {rc}). Power modes only work while the Balanced plan is active.");
        }
        catch (Exception ex) { return (false, "Power modes aren't supported on this Windows version: " + ex.Message); }
    }

    // ---------- High / Ultimate plans ----------

    /// <summary>Tries to make High / Ultimate Performance available. If Windows refuses (typical on Modern Standby
    /// laptops), creates "High performance (PC Optimizer)" – a copy of Balanced tuned for speed.
    /// Returns a plain-language report with the real powercfg errors.</summary>
    public static async Task<(bool added, string report)> UnlockHighPerformancePlansAsync()
    {
        var report = new List<string>();
        var before = await GetPowerPlansAsync();
        bool hasHigh = before.Any(p => p.Id == HighPerformance || p.Name.Contains("High perf", StringComparison.OrdinalIgnoreCase));
        bool hasUltimate = before.Any(p => p.Name.Contains("Ultimate", StringComparison.OrdinalIgnoreCase));
        bool modernStandby = IsModernStandby();
        if (modernStandby)
            report.Add("This PC uses Modern Standby. On these laptops Windows only offers the Balanced plan and usually refuses High / Ultimate Performance.");

        if (hasHigh && hasUltimate) return (false, "High and Ultimate Performance are already in the list.");

        if (!hasHigh)
        {
            var r = await ProcessRunner.RunAsync("powercfg", $"-duplicatescheme {HighPerformance}");
            report.Add(r.ExitCode == 0 ? "High Performance: added." : $"High Performance: Windows refused – {OneLine(r.Output)}");
        }
        if (!hasUltimate)
        {
            var r = await ProcessRunner.RunAsync("powercfg", $"-duplicatescheme {UltimatePerformanceTemplate}");
            report.Add(r.ExitCode == 0 ? "Ultimate Performance: added." : $"Ultimate Performance: Windows refused – {OneLine(r.Output)}");
        }

        // powercfg can "succeed" and the plan still not appear – check the real list
        var after = await GetPowerPlansAsync();
        var added = after.Where(p => before.All(b => b.Id != p.Id)).ToList();
        bool nowHigh = after.Any(p => p.Id == HighPerformance || p.Name.Contains("High perf", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Ultimate", StringComparison.OrdinalIgnoreCase));

        if (!nowHigh && !after.Any(p => p.Name == OurPlanName))
        {
            var (ok, msg) = await CreateOwnHighPlanAsync();
            report.Add(msg);
            if (ok) added.Add(new PowerPlan(Guid.Empty, OurPlanName, false));
        }
        else if (added.Count == 0 && !nowHigh)
            report.Add($"\"{OurPlanName}\" already exists – select it and press Activate.");

        if (modernStandby)
            report.Add("Tip: on this laptop the biggest speed-up comes from Windows power mode \"Best performance\" (below) together with the ASUS Turbo fan mode.");
        ActivityLog.Add("Performance", "Unlock plans: " + string.Join(" | ", report));
        return (added.Count > 0, string.Join("\n", report));
    }

    /// <summary>Copy of Balanced with the CPU kept at full speed on mains power (battery settings untouched).</summary>
    private static async Task<(bool ok, string message)> CreateOwnHighPlanAsync()
    {
        var dup = await ProcessRunner.RunAsync("powercfg", $"-duplicatescheme {Balanced}");
        var m = GuidText().Match(dup.Output);
        if (dup.ExitCode != 0 || !m.Success)
            return (false, $"Could not create a high-performance copy of Balanced either – {OneLine(dup.Output)}");
        var id = m.Value;
        await ProcessRunner.RunAsync("powercfg", $"-changename {id} \"{OurPlanName}\" \"Balanced with the CPU at full speed on mains power. Made by FusionDeck.\"");
        // plugged in: minimum CPU state 100 %, aggressive boost, no core parking
        await ProcessRunner.RunAsync("powercfg", $"-setacvalueindex {id} SUB_PROCESSOR PROCTHROTTLEMIN 100");
        await ProcessRunner.RunAsync("powercfg", $"-setacvalueindex {id} SUB_PROCESSOR PROCTHROTTLEMAX 100");
        await ProcessRunner.RunAsync("powercfg", $"-setacvalueindex {id} SUB_PROCESSOR PERFBOOSTMODE 2");
        await ProcessRunner.RunAsync("powercfg", $"-setacvalueindex {id} SUB_PROCESSOR CPMINCORES 100");
        return (true, $"Created \"{OurPlanName}\" instead (a copy of Balanced that keeps the CPU at full speed when plugged in; battery settings unchanged). Select it and press Activate.");
    }

    /// <summary>Only plans FusionDeck made can be removed, and not while active.</summary>
    internal static string[] PlanSteps(Guid id,Guid basis,string label,int min,int max,int battery,int screen,int sleep)
    {
        if(!Regex.IsMatch(label,@"\A[\p{L}\p{N} _-]{1,32}\z")||string.IsNullOrWhiteSpace(label))
            throw new ArgumentException("Use 1 to 32 letters, digits, spaces, underscores or hyphens.");
        if(min<1||max>100||min>max||battery is <1 or >100||screen is <1 or >240||sleep is <1 or >720||sleep<screen)
            throw new ArgumentException("Use 1–100% CPU limits, display 1–240 minutes and sleep 1–720 minutes after or at display timeout.");
        return new[]{
            $"/duplicatescheme {basis} {id}",$"/changename {id} \"FusionDeck - {label}\"",
            $"/setacvalueindex {id} SUB_PROCESSOR PROCTHROTTLEMIN {min}",
            $"/setacvalueindex {id} SUB_PROCESSOR PROCTHROTTLEMAX {max}",
            $"/setdcvalueindex {id} SUB_PROCESSOR PROCTHROTTLEMIN 1",
            $"/setdcvalueindex {id} SUB_PROCESSOR PROCTHROTTLEMAX {battery}",
            $"/setacvalueindex {id} SUB_VIDEO VIDEOIDLE {screen*60}",
            $"/setacvalueindex {id} SUB_SLEEP STANDBYIDLE {sleep*60}"};
    }
    internal static bool Owned(PowerPlan p)=>AppSettings.Current.CreatedPlans?.Contains(p.Id)==true;
    internal static async Task<string> CreatePlan(string label,int min,int max,int battery,int screen,int sleep)
    {
        var list=await GetPowerPlansAsync();
        if(list.Any(x=>x.Name.Equals("FusionDeck - "+label,StringComparison.OrdinalIgnoreCase)))return "Choose a different name. This plan already exists.";
        var id=Guid.NewGuid();
        var steps=PlanSteps(id,Balanced,label,min,max,battery,screen,sleep);
        bool created=false;
        try{
            foreach(var step in steps){
                var result=await ProcessRunner.RunAsync("powercfg",step);
                if(result.ExitCode!=0)throw new InvalidOperationException(OneLine(result.Output));
                if(!created){created=true;(AppSettings.Current.CreatedPlans??=new()).Add(id);AppSettings.Current.Save();}
            }
            if(!(await GetPowerPlansAsync()).Any(p=>p.Id==id))throw new InvalidOperationException("Windows did not list the new plan.");
            return "Created FusionDeck - "+label+". Select it and press Activate selected.";
        }catch(Exception ex){
            if(created){
                var rollback=await ProcessRunner.RunAsync("powercfg",$"/delete {id}");
                if(rollback.ExitCode!=0)return "Incomplete plan. Remove it manually. "+ex.Message;
                AppSettings.Current.CreatedPlans.Remove(id);AppSettings.Current.Save();
            }
            return "Could not create plan. "+ex.Message;
        }
    }

    public static async Task<(bool ok, string message)> RemoveOurPlanAsync(PowerPlan plan)
    {
        if (!Owned(plan) && plan.Name != OurPlanName) return (false, "Only the plan FusionDeck created can be removed here.");
        if (plan.IsActive) return (false, "Activate another plan first.");
        var r = await ProcessRunner.RunAsync("powercfg", $"-delete {plan.Id}");
        ActivityLog.Add("Performance", r.ExitCode == 0 ? $"Removed power plan \"{plan.Name}\"" : $"Could not remove plan: {OneLine(r.Output)}");
        if(r.ExitCode==0 && AppSettings.Current.CreatedPlans?.Remove(plan.Id)==true)AppSettings.Current.Save();
        return (r.ExitCode == 0, r.ExitCode == 0 ? "Plan removed." : OneLine(r.Output));
    }

    private static string OneLine(string s)
    {
        var t = string.Join(" ", s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return t.Length == 0 ? "no details given" : t;
    }

    public static List<ProcessRow> TopProcesses(int count = 20)
    {
        var rows = new List<ProcessRow>();
        foreach (var p in Process.GetProcesses())
        {
            try { rows.Add(new ProcessRow(p.Id, p.ProcessName, p.WorkingSet64, Started: ProcessSafety.StartTime(p))); } catch { }
            finally { p.Dispose(); }
        }
        return rows.OrderByDescending(r => r.WorkingSet).Take(count)
            .Select(r =>
            {
                var about = Explain(r.Name);
                var path = NetworkGuard.ExeOf(r.Pid)
                    ?? (r.Pid <= 4 ? "Windows kernel (no program file)"
                        : about.Length > 0 ? "Part of Windows – protected, so Windows doesn't show its file"
                        : "(path hidden by Windows – protected process)");
                return r with { Path = path, About = about };
            })
            .ToList();
    }

    /// <summary>Plain-language notes for Windows' own processes, which often have no visible path.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Memory Compression"] = "Windows' compressed-memory store. Instead of writing rarely-used memory to the disk, Windows squeezes it and keeps it here – this SAVES RAM and makes the PC faster. A big number is normal; it can't (and shouldn't) be ended.",
        ["System"] = "The Windows kernel and drivers. Always running; can't be ended.",
        ["Idle"] = "Not a real program – it stands for the free CPU time.",
        ["Registry"] = "Windows' settings database (the registry) held in memory for speed. Normal.",
        ["Secure System"] = "Windows' isolated security area (Core isolation / Memory integrity). Normal and protected.",
        ["LsaIso"] = "Protects sign-in secrets inside Windows' isolated security area. Normal.",
        ["vmmem"] = "Memory used by a virtual machine – WSL (Linux on Windows), Windows Sandbox, Docker or Hyper-V. Shut that down to free it (e.g. 'wsl --shutdown').",
        ["vmmemWSL"] = "Memory used by WSL (Linux on Windows). Run 'wsl --shutdown' to free it when you're done.",
        ["MsMpEng"] = "Microsoft Defender antivirus. Keeps you protected; uses more while scanning.",
        ["dwm"] = "Desktop Window Manager – draws every window, animation and transparency on screen.",
        ["svchost"] = "Service host – runs Windows' background services in groups. Many copies are normal.",
        ["csrss"] = "Client/Server Runtime – a core part of Windows. Ending it crashes the PC.",
        ["lsass"] = "Handles sign-in and security checks. Core part of Windows.",
        ["smss"] = "Session Manager – starts Windows sessions at boot.",
        ["wininit"] = "Starts Windows' core services at boot.",
        ["winlogon"] = "Handles sign-in, lock screen and Ctrl+Alt+Del.",
        ["services"] = "Service Control Manager – starts and stops Windows services.",
        ["fontdrvhost"] = "Draws fonts safely in a sandbox.",
        ["explorer"] = "File Explorer, the taskbar and the desktop.",
        ["audiodg"] = "Windows audio engine (sound effects and mixing).",
        ["SearchHost"] = "Windows Search box on the taskbar.",
        ["SearchIndexer"] = "Indexes files so Windows Search is fast.",
        ["StartMenuExperienceHost"] = "The Start menu.",
        ["ShellExperienceHost"] = "Taskbar pop-ups: clock, Action Center, notifications.",
        ["TextInputHost"] = "Touch keyboard, emoji panel and typing suggestions.",
        ["RuntimeBroker"] = "Checks permissions for Store apps. Several copies are normal.",
        ["ctfmon"] = "Keyboard language and text input support.",
        ["spoolsv"] = "Print spooler (printing).",
        ["msedgewebview2"] = "Microsoft Edge WebView – shows web content inside apps (Widgets, Teams, Outlook…).",
        ["Widgets"] = "Windows Widgets panel.",
        ["SecurityHealthService"] = "Windows Security app's background service.",
        ["NVDisplay.Container"] = "NVIDIA display driver helper (NVIDIA Control Panel).",
        ["nvcontainer"] = "NVIDIA helper (NVIDIA app / GeForce Experience).",
        ["WmiPrvSE"] = "WMI provider – answers system information requests from apps (including this one).",
        ["dllhost"] = "COM Surrogate – runs small Windows add-ons such as thumbnail makers.",
        ["sihost"] = "Shell Infrastructure Host – part of the desktop and Start menu.",
        ["taskhostw"] = "Runs Windows scheduled tasks.",
        ["conhost"] = "Console window host for command-line programs.",
        ["GHelper"] = "G-Helper – your ASUS control app.",
        ["PCOptimizer"] = "PC Optimizer (previous release).",
        ["FusionDeck"] = "This app.",
    };

    public static string Explain(string name) => Known.TryGetValue(name, out var a) ? a : "";

    public static (bool ok, string message) EndTask(ProcessRow row)
    {
        if (row.Pid == Environment.ProcessId) return (false, "That is FusionDeck itself.");
        if (ProcessSafety.IsProtected(row.Name)) return (false, $"\"{row.Name}\" is a Windows system process and is protected.");
        try
        {
            using var p = Process.GetProcessById(row.Pid);
            string live;
            try { live = p.ProcessName; } catch { return (false, $"{row.Name} has already closed."); }
            if (ProcessSafety.IsProtected(live)) return (false, $"\"{live}\" is a Windows system process and is protected.");
            if (!live.Equals(row.Name, StringComparison.OrdinalIgnoreCase))
                return (false, "That process ID now belongs to a different program. Refresh the list and try again.");
            var now = ProcessSafety.StartTime(p);
            if (row.Started is not { } was || now is null)
                return (false, $"Not ended: Windows did not report when {row.Name} started, so FusionDeck can't confirm it is the same process. Use Task Manager if you're sure.");
            if (now.Value != was)
                return (false, $"Not ended: {row.Name} (PID {row.Pid}) has restarted or closed since the list was made. Refresh and try again.");
            p.Kill(entireProcessTree: false);
            ActivityLog.Add("Performance", $"Ended task {row.Name} (PID {row.Pid})");
            return (true, $"Ended {row.Name}.");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public static async Task<(bool ok, string message)> CreateRestorePointAsync()
    {
        // Windows allows one restore point per 24h by default; this registry value lifts that limit for our call.
        const string ps = "Enable-ComputerRestore -Drive \"$env:SystemDrive\\\" -ErrorAction SilentlyContinue\n" +
                          "New-ItemProperty -Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\SystemRestore' -Name SystemRestorePointCreationFrequency -Value 0 -PropertyType DWord -Force | Out-Null\n" +
                          "Checkpoint-Computer -Description 'FusionDeck' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop\n'OK'";
        // -EncodedCommand (Base64 of UTF-16LE) avoids all command-line quoting problems.
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(ps));
        var r = await ProcessRunner.RunAsync("powershell", $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}", 300_000);
        bool ok = r.ExitCode == 0 && r.Output.Contains("OK");
        ActivityLog.Add("Performance", ok ? "Created system restore point" : $"Restore point failed: {r.Output}");
        return (ok, ok ? "Restore point created." : r.Output);
    }

    // ---------- restore points: list + roll back ----------

    public static List<RestorePoint> GetRestorePoints()
    {
        var list = new List<RestorePoint>();
        using var searcher = new ManagementObjectSearcher(@"root\default", "SELECT * FROM SystemRestore");
        foreach (ManagementObject mo in searcher.Get())
        {
            using (mo)
            {
                var created = DateTime.MinValue;
                try { created = ManagementDateTimeConverter.ToDateTime((string)mo["CreationTime"]); } catch { }
                uint type = Convert.ToUInt32(mo["RestorePointType"] ?? 0u);
                list.Add(new RestorePoint(Convert.ToUInt32(mo["SequenceNumber"]), (string?)mo["Description"] ?? "", created, type switch
                {
                    0 => "App install", 1 => "App uninstall", 10 => "Driver install", 12 => "Settings change", _ => "Other",
                }));
            }
        }
        return list.OrderByDescending(r => r.Created).ToList();
    }

    /// <summary>Starts a System Restore to the point and restarts the PC (Windows finishes the restore during restart).</summary>
    public static async Task<(bool ok, string message)> RestoreToAsync(RestorePoint point)
    {
        uint rc;
        try
        {
            using var cls = new ManagementClass(@"root\default", "SystemRestore", null);
            rc = Convert.ToUInt32(cls.InvokeMethod("Restore", new object[] { point.Sequence }));
        }
        catch (Exception ex) { return (false, ex.Message); }
        if (rc != 0)
        {
            ActivityLog.Add("Performance", $"System Restore to \"{point.Description}\" refused (code {rc})");
            return (false, $"Windows refused the restore (code {rc}).");
        }
        ActivityLog.Add("Performance", $"System Restore to \"{point.Description}\" ({point.Created:g}) – restarting");
        await ProcessRunner.RunAsync("shutdown", "/r /t 15 /c \"FusionDeck: restarting to finish System Restore\"");
        return (true, "Restore started. The PC restarts in 15 seconds and Windows finishes the restore during restart.");
    }

    public static void OpenWindowsSystemRestore()
    {
        try { Process.Start(new ProcessStartInfo("rstrui.exe") { UseShellExecute = true }); } catch { }
    }
}
