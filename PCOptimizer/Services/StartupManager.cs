using System.IO;
using Microsoft.Win32;

namespace PCOptimizer.Services;

public class StartupItem : System.ComponentModel.INotifyPropertyChanged
{
    public required string Name { get; init; }
    public required string Command { get; init; }
    public required string Location { get; init; }       // shown to the user
    public RegistryHive ApprovedHive { get; init; }
    public string ApprovedKey { get; init; } = "";       // StartupApproved sub-key
    public string ApprovedValueName { get; init; } = "";
    /// <summary>Set for Task Scheduler entries (e.g. "\Open Hardware Monitor"): turned on/off with schtasks.</summary>
    public string TaskName { get; init; } = "";
    public bool IsTask => TaskName.Length > 0;

    private bool _enabled;
    public bool IsEnabled
    {
        get => _enabled;
        set { if (_enabled == value) return; _enabled = value; PropertyChanged?.Invoke(this, new(nameof(IsEnabled))); PropertyChanged?.Invoke(this, new(nameof(StatusText))); }
    }
    public string StatusText => IsEnabled ? "Enabled" : "Disabled";

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    internal void SetEnabledSilently(bool v) => _enabled = v;
}

/// <summary>
/// Lists startup programs and enables/disables them the same way Task Manager does:
/// via the Explorer\StartupApproved registry keys. Nothing is deleted, so it is fully reversible.
/// </summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Key = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static List<StartupItem> GetItems()
    {
        var list = new List<StartupItem>();
        AddRegistry(list, RegistryHive.CurrentUser, RunKey, "Run", "Registry (current user)");
        AddRegistry(list, RegistryHive.LocalMachine, RunKey, "Run", "Registry (all users)");
        AddRegistry(list, RegistryHive.LocalMachine, Run32Key, "Run32", "Registry (all users, 32-bit)");
        AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), RegistryHive.CurrentUser, "Startup folder (current user)");
        AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), RegistryHive.LocalMachine, "Startup folder (all users)");
        AddTasks(list);
        return list.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void AddRegistry(List<StartupItem> list, RegistryHive hive, string keyPath, string approvedSub, string label)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = root.OpenSubKey(keyPath);
            if (key == null) return;
            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrEmpty(name)) continue;
                var item = new StartupItem
                {
                    Name = name, Command = key.GetValue(name)?.ToString() ?? "", Location = label,
                    ApprovedHive = hive, ApprovedKey = Approved + approvedSub, ApprovedValueName = name,
                };
                item.SetEnabledSilently(ReadApproved(hive, item.ApprovedKey, name));
                list.Add(item);
            }
        }
        catch { }
    }

    private static void AddFolder(List<StartupItem> list, string folder, RegistryHive hive, string label)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.GetFiles(folder))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            var item = new StartupItem
            {
                Name = Path.GetFileNameWithoutExtension(file), Command = file, Location = label,
                ApprovedHive = hive, ApprovedKey = Approved + "StartupFolder", ApprovedValueName = fileName,
            };
            item.SetEnabledSilently(ReadApproved(hive, item.ApprovedKey, fileName));
            list.Add(item);
        }
    }

    /// <summary>
    /// Scheduled tasks that run at sign-in or at boot. Apps that need admin rights (Open Hardware Monitor, LibreHardwareMonitor,
    /// fan and RGB tools, PC Optimizer itself) start this way because a Run entry would show a UAC prompt – so Task Manager's
    /// Startup tab doesn't list them. Read from the task files in System32\Tasks (Windows' own \Microsoft tasks are left out).
    /// </summary>
    private static void AddTasks(List<StartupItem> list)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Tasks");
        if (!Directory.Exists(root)) return;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToList(); } catch { return; }
        System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        foreach (var f in files)
        {
            var rel = f[root.Length..]; // "\Folder\Name"
            if (rel.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
            if (rel.Equals(@"\PCOptimizer", StringComparison.OrdinalIgnoreCase)) continue; // ours: Settings → Start with Windows
            try
            {
                var x = System.Xml.Linq.XDocument.Load(f);
                var triggers = x.Root?.Element(ns + "Triggers");
                if (triggers == null) continue;
                var start = triggers.Elements().Where(t => t.Name == ns + "LogonTrigger" || t.Name == ns + "BootTrigger")
                                    .Where(t => !string.Equals(t.Element(ns + "Enabled")?.Value, "false", StringComparison.OrdinalIgnoreCase)).ToList();
                if (start.Count == 0) continue;
                var exec = x.Root!.Element(ns + "Actions")?.Element(ns + "Exec");
                var cmd = (exec?.Element(ns + "Command")?.Value ?? "").Trim('"');
                if (cmd.Length == 0) continue; // COM-handler tasks: not a program you'd recognise
                var args = exec?.Element(ns + "Arguments")?.Value ?? "";
                bool enabled = !string.Equals(x.Root.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value, "false", StringComparison.OrdinalIgnoreCase);
                bool boot = start.Any(t => t.Name == ns + "BootTrigger");
                var item = new StartupItem
                {
                    Name = Path.GetFileName(rel), Command = Environment.ExpandEnvironmentVariables(cmd) + (args.Length > 0 ? " " + args : ""),
                    Location = boot ? "Scheduled task (at boot)" : "Scheduled task (at sign-in)", TaskName = rel,
                };
                item.SetEnabledSilently(enabled);
                list.Add(item);
            }
            catch { }
        }
    }

    /// <summary>First byte of the 12-byte value: even = enabled (02/06), odd = disabled (03/07). Missing = enabled.</summary>
    private static bool ReadApproved(RegistryHive hive, string key, string valueName)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var k = root.OpenSubKey(key);
            return k?.GetValue(valueName) is not byte[] { Length: > 0 } data || (data[0] & 1) == 0;
        }
        catch { return true; }
    }

    public static string Id(StartupItem i) => i.IsTask ? "task|" + i.TaskName : $"{i.ApprovedHive}|{i.ApprovedKey}|{i.ApprovedValueName}";

    public static void SetEnabled(StartupItem item, bool enabled)
    {
        if (item.IsTask) { SetTask(item, enabled); return; }
        using var root = RegistryKey.OpenBaseKey(item.ApprovedHive, RegistryView.Registry64);
        using var k = root.CreateSubKey(item.ApprovedKey, writable: true);
        var data = new byte[12];
        data[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4); // timestamp, as Task Manager writes it
        k.SetValue(item.ApprovedValueName, data, RegistryValueKind.Binary);
        item.IsEnabled = enabled;
        var id = Id(item);
        var list = AppSettings.Current.StartupDisabledByUs;
        list.RemoveAll(x => x == id);
        if (!enabled) list.Add(id);
        AppSettings.Current.Save();
        ActivityLog.Add("Startup", $"{(enabled ? "Enabled" : "Disabled")} \"{item.Name}\"");
    }

    private static void SetTask(StartupItem item, bool enabled)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("schtasks.exe", $"/Change /TN \"{item.TaskName}\" /{(enabled ? "ENABLE" : "DISABLE")}")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd() + p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(30_000) || p.ExitCode != 0) throw new InvalidOperationException(err.Trim().Length > 0 ? err.Trim() : "Task Scheduler refused the change.");
        item.IsEnabled = enabled;
        var id = Id(item);
        var list = AppSettings.Current.StartupDisabledByUs;
        list.RemoveAll(x => x == id);
        if (!enabled) list.Add(id);
        AppSettings.Current.Save();
        ActivityLog.Add("Startup", $"{(enabled ? "Enabled" : "Disabled")} scheduled task \"{item.TaskName}\"");
    }
}
