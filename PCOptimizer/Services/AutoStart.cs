using System.IO;
using System.Security.Principal;
using System.Text;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>
/// Start with Windows via a Task Scheduler logon task with highest privileges.
/// (A Run-key entry would show a UAC prompt at every logon because the app needs admin.)
/// </summary>
public static class AutoStart
{
    private const string TaskName = "PCOptimizer";

    public static async Task<(bool ok, string message)> EnableAsync()
    {
        var exe = Environment.ProcessPath!;
        var user = WindowsIdentity.GetCurrent().Name;
        // Built as XML so we can turn off Task Scheduler's defaults that would break us on a laptop:
        // "don't start on battery" and the 72-hour execution time limit.
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Starts PC Optimizer in the tray at sign-in.</Description></RegistrationInfo>
              <Triggers>
                <LogonTrigger><Enabled>true</Enabled><UserId>{System.Security.SecurityElement.Escape(user)}</UserId><Delay>PT10S</Delay></LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{System.Security.SecurityElement.Escape(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <Enabled>true</Enabled>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{System.Security.SecurityElement.Escape(exe)}</Command>
                  <Arguments>--tray</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
        var file = Path.Combine(Path.GetTempPath(), "pcoptimizer-task.xml");
        await File.WriteAllTextAsync(file, xml, Encoding.Unicode);
        var r = await ProcessRunner.RunAsync("schtasks", $"/create /tn \"{TaskName}\" /xml \"{file}\" /f");
        try { File.Delete(file); } catch { }
        bool ok = r.ExitCode == 0;
        ActivityLog.Add("Settings", ok ? "Start with Windows: on" : "Start with Windows failed: " + r.Output);
        return (ok, ok ? "PC Optimizer will start in the tray when you sign in." : r.Output);
    }

    public static async Task<bool> DisableAsync()
    {
        var r = await ProcessRunner.RunAsync("schtasks", $"/delete /tn \"{TaskName}\" /f");
        ActivityLog.Add("Settings", "Start with Windows: off");
        return r.ExitCode == 0;
    }

    public static async Task<bool> IsEnabledAsync() =>
        (await ProcessRunner.RunAsync("schtasks", $"/query /tn \"{TaskName}\"")).ExitCode == 0;
}
