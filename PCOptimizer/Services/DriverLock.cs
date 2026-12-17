using System.Text;
using Microsoft.Win32;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>
/// "Keep this ASUS driver": stops Windows (Update, or anything else) from replacing the ASUS System Control Interface
/// driver, so direct fan control keeps working. Two layers:
///  1. Windows' own device-installation policy "Prevent installation of devices that match these device IDs"
///     for the SCI device's hardware ID (not retroactive: the driver you have now stays installed and working).
///  2. Any SCI driver update Windows Update already offers is hidden.
/// Only our own entries are added and removed – other policy entries are left alone.
/// </summary>
public static class DriverLock
{
    private const string PolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\DeviceInstall\Restrictions";
    private const string ListKey = PolicyKey + @"\DenyDeviceIDs";
    private const string Prefix = "PCOptimizer";
    private static AppSettings S => AppSettings.Current;

    /// <summary>The hardware IDs PC Optimizer has blocked (empty = off).</summary>
    public static List<string> LockedIds()
    {
        var list = new List<string>();
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(ListKey);
            foreach (var n in k?.GetValueNames() ?? Array.Empty<string>())
                if (n.StartsWith(Prefix, StringComparison.Ordinal) && k!.GetValue(n) is string v) list.Add(v);
        }
        catch { }
        return list;
    }

    public static bool IsOn => LockedIds().Count > 0;

    public static async Task<string> TurnOnAsync()
    {
        var dev = await Task.Run(AsusDriverHelper.FindDevice);
        if (dev == null || dev.HardwareIds.Length == 0) return "The ASUS System Control Interface device wasn't found, so there's nothing to keep.";
        var ids = dev.HardwareIds.Take(2).ToList(); // the most specific IDs – never broad compatible IDs
        using (var p = Registry.LocalMachine.CreateSubKey(PolicyKey))
        {
            if (!S.DriverLockPolicyWasOn.HasValue) { S.DriverLockPolicyWasOn = p.GetValue("DenyDeviceIDs") is int on && on == 1; S.Save(); }
            p.SetValue("DenyDeviceIDs", 1, RegistryValueKind.DWord);
            if (p.GetValue("DenyDeviceIDsRetroactive") == null) p.SetValue("DenyDeviceIDsRetroactive", 0, RegistryValueKind.DWord); // never touch the installed driver
        }
        using (var l = Registry.LocalMachine.CreateSubKey(ListKey))
        {
            foreach (var n in l.GetValueNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))) l.DeleteValue(n, false);
            for (int i = 0; i < ids.Count; i++) l.SetValue($"{Prefix}{i + 1}", ids[i], RegistryValueKind.String);
        }
        S.DriverLockVersion = dev.Version ?? ""; S.Save();
        int hidden = await HideOfferedAsync(true);
        ActivityLog.Add("Drivers", $"Keep ASUS driver ON ({dev.Version}): blocked {string.Join(", ", ids)}; {hidden} offered update(s) hidden");
        return $"Kept: ASUS System Control Interface {dev.Version} can't be replaced by Windows Update now" + (hidden > 0 ? $" ({hidden} waiting update hidden)." : ".");
    }

    public static async Task<string> TurnOffAsync()
    {
        RemoveEntries();
        int shown = await HideOfferedAsync(false);
        ActivityLog.Add("Drivers", $"Keep ASUS driver OFF; {shown} update(s) un-hidden");
        return "Off – Windows Update may update the ASUS driver again" + (shown > 0 ? $" ({shown} hidden update shown again)." : ".");
    }

    private static void RemoveEntries()
    {
        try
        {
            using (var l = Registry.LocalMachine.OpenSubKey(ListKey, true))
                if (l != null) foreach (var n in l.GetValueNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))) l.DeleteValue(n, false);
            using var p = Registry.LocalMachine.OpenSubKey(PolicyKey, true);
            using var rest = Registry.LocalMachine.OpenSubKey(ListKey);
            bool othersLeft = rest != null && rest.ValueCount > 0;
            if (p != null && S.DriverLockPolicyWasOn != true && !othersLeft)
            {
                p.DeleteValue("DenyDeviceIDs", false);
                p.DeleteValue("DenyDeviceIDsRetroactive", false);
            }
            S.DriverLockPolicyWasOn = null; S.Save();
        }
        catch (Exception ex) { ActivityLog.Add("Drivers", "Keep driver off: " + ex.Message); }
    }

    /// <summary>For the guided installer: lift the block for the duration of an install PC Optimizer does itself, then put it back.</summary>
    public static async Task<T> WithoutLockAsync<T>(Func<Task<T>> install)
    {
        var ids = LockedIds();
        if (ids.Count == 0) return await install();
        bool was = S.DriverLockPolicyWasOn == true;
        RemoveEntries();
        try { return await install(); }
        finally
        {
            S.DriverLockPolicyWasOn = was;
            using (var p = Registry.LocalMachine.CreateSubKey(PolicyKey)) p.SetValue("DenyDeviceIDs", 1, RegistryValueKind.DWord);
            using (var l = Registry.LocalMachine.CreateSubKey(ListKey)) for (int i = 0; i < ids.Count; i++) l.SetValue($"{Prefix}{i + 1}", ids[i], RegistryValueKind.String);
            S.DriverLockVersion = AsusDriverHelper.FindDevice()?.Version ?? S.DriverLockVersion; S.Save();
        }
    }

    /// <summary>Hides (or shows again) ASUS SCI driver updates that Windows Update offers. Returns how many.</summary>
    private static async Task<int> HideOfferedAsync(bool hide)
    {
        var script = $@"$ProgressPreference='SilentlyContinue'
$s = New-Object -ComObject Microsoft.Update.Session
$q = $s.CreateUpdateSearcher(); $q.IncludePotentiallySupersededUpdates = $true
$r = $q.Search(""IsInstalled=0 and Type='Driver' and IsHidden={(hide ? 0 : 1)}"")
$n = 0
foreach ($u in $r.Updates) {{ if ($u.Title -match 'System Control Interface') {{ $u.IsHidden = ${(hide ? "true" : "false")}; $n++ }} }}
""N|$n""";
        var r = await ProcessRunner.RunAsync("powershell", "-NoProfile -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)), 300_000);
        var line = r.Output.Split('\n').Select(x => x.Trim()).LastOrDefault(x => x.StartsWith("N|"));
        return line != null && int.TryParse(line[2..], out var n) ? n : 0;
    }
}
