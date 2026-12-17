using System.Text;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

public class DriverUpdate
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Maker { get; init; } = "";
    public string Class { get; init; } = "";
    public string Date { get; init; } = "";
    public long Size { get; init; }
    public string Warning { get; set; } = "";
    public string HardwareId { get; init; } = "";
    /// <summary>Short status for the list's status column.</summary>
    public string Status => Warning.StartsWith("Older version") || Warning.StartsWith("Windows offers it, but no device") ? "Not needed"
        : Warning.StartsWith("The device already has") ? "Up to date"
        : Warning.Length > 0 ? "Check note" : "Update";
    public string Device { get; init; } = "";          // the installed device it's for, e.g. "Intel(R) Wi-Fi 6 AX200 160MHz"
    public string CurrentVersion { get; init; } = "";  // driver version that device has now
    public Version? OfferedVersion { get; init; }
    public bool IsSelected { get; set; }
    public string Sub => (Device.Length > 0 ? $"For: {Device}" + (CurrentVersion.Length > 0 ? $" (now {CurrentVersion})" : "") + " · " : "") +
                         $"{Maker} · {Class} · {Date}" + (Size > 0 ? $" · {Format.Bytes(Size)}" : "");
    public bool HasWarning => Warning.Length > 0;
}

/// <summary>
/// Driver updates from Windows Update – the same Microsoft-signed drivers Windows offers under
/// Settings → Windows Update → Advanced options → Optional updates, listed and installed from here.
/// </summary>
public static class DriverUpdateService
{
    private static async Task<CommandResult> Ps(string script, int timeoutMs) =>
        await ProcessRunner.RunAsync("powershell", "-NoProfile -ExecutionPolicy Bypass -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes("$ProgressPreference='SilentlyContinue'\n" + script)), timeoutMs);

    public static async Task<(List<DriverUpdate> list, string? error)> SearchAsync()
    {
        // Each update names the hardware ID it's for; that's matched to the devices in this PC, so the list can say
        // which device each driver is for (and what version it has now).
        const string script = @"
$ErrorActionPreference='Stop'
$dev = @{}
foreach ($e in Get-CimInstance Win32_PnPEntity) {
  foreach ($h in @($e.HardwareID) + @($e.CompatibleID)) { if ($h -and -not $dev.ContainsKey($h.ToUpper())) { $dev[$h.ToUpper()] = $e } }
}
$ver = @{}
foreach ($d in Get-CimInstance Win32_PnPSignedDriver) { if ($d.DeviceID) { $ver[$d.DeviceID.ToUpper()] = $d.DriverVersion } }
$s = New-Object -ComObject Microsoft.Update.Session
$s.ClientApplicationID = 'PC Optimizer'
$r = $s.CreateUpdateSearcher().Search(""IsInstalled=0 and Type='Driver'"")
if ($r.ResultCode -ne 2) { throw 'Windows Update search incomplete. Please retry.' }
foreach ($u in $r.Updates) {
  $d = ''; try { $d = $u.DriverVerDate.ToString('yyyy-MM-dd') } catch {}
  $hw = [string]$u.DriverHardwareID; $name = ''; $cur = ''
  if ($hw -and $dev.ContainsKey($hw.ToUpper())) { $e = $dev[$hw.ToUpper()]; $name = $e.Name; if ($e.PNPDeviceID) { $cur = $ver[$e.PNPDeviceID.ToUpper()] } }
  ""U|$($u.Identity.UpdateID)|$($u.Title -replace '\|','/')|$($u.DriverManufacturer)|$($u.DriverClass)|$d|$($u.MaxDownloadSize)|$($hw -replace '\|','/')|$($name -replace '\|','/')|$cur""
}";
        var r = await Ps(script, 300_000);
        var list = new List<DriverUpdate>();
        bool sciWorks = AsusAcpi.Instance != null && !DirectFan.SciTooNew(DirectFan.SciDriverVersion());
        foreach (var line in r.Output.Split('\n'))
        {
            var f = line.Trim().Split('|');
            if (f.Length < 7 || f[0] != "U") continue;
            long.TryParse(f[6], out var size);
            string warn = "";
            if (f[2].Contains("System Control Interface", StringComparison.OrdinalIgnoreCase) || (f[3].Contains("ASUS", StringComparison.OrdinalIgnoreCase) && f[2].Contains("SCI", StringComparison.OrdinalIgnoreCase)))
                warn = DriverLock.IsOn ? "Blocked by \"Keep this ASUS driver\" (Fans & Thermals) – it won't install while that's on." : sciWorks ? "Skip this one: newer ASUS System Control Interface drivers (3.1.41+) stop direct fan control, which works on your PC now." : "ASUS System Control Interface: versions 3.1.41+ stop direct fan control.";
            else if (f[4].Contains("Display", StringComparison.OrdinalIgnoreCase))
                warn = "Graphics driver from Windows Update is often older than the one from NVIDIA/AMD – prefer the NVIDIA app / AMD Adrenalin if you game.";
            var m = System.Text.RegularExpressions.Regex.Match(f[2], @"(\d+(?:\.\d+){1,3})\)?\s*$");
            var hw = f.ElementAtOrDefault(7) ?? "";
            var device = f.ElementAtOrDefault(8) ?? "";
            var cur = f.ElementAtOrDefault(9) ?? "";
            Version? offered = m.Success && Version.TryParse(m.Groups[1].Value, out var ov) ? ov : null;
            bool isExtension = f[4].Equals("Extension", StringComparison.OrdinalIgnoreCase);
            if (isExtension && device.Length > 0 && warn.Length == 0)
                warn = "Add-on for this device (extra settings or software parts), not a newer driver – the driver itself stays as it is. Only needed if a feature of the device is missing.";
            else if (warn.Length == 0 && hw.Length > 0 && device.Length == 0)
                warn = "Windows offers it, but no device in this PC matches it right now – not needed unless that device is plugged in.";
            else if (!isExtension && offered != null && Version.TryParse(cur, out var now) && now >= offered)
                warn = $"The device already has a same or newer driver ({cur}) – not needed.";
            list.Add(new DriverUpdate { Id = f[1], Title = f[2], Maker = f[3], Class = f[4], Date = f[5], Size = size, Warning = warn,
                HardwareId = hw, Device = device, CurrentVersion = isExtension ? "" : cur, OfferedVersion = offered });
        }
        // Windows Update often offers several versions of the same driver/extension for one device:
        // only the newest is needed (installing older ones just adds clutter to the driver store).
        foreach (var g in list.GroupBy(d => (Key: d.HardwareId.Length > 0 ? d.HardwareId.ToUpperInvariant() : d.Title, d.Class, Base: StripVersion(d.Title))).Where(g => g.Count() > 1))
        {
            var newest = g.OrderByDescending(d => d.OfferedVersion ?? new Version(0, 0)).ThenByDescending(d => d.Date).First();
            foreach (var d in g.Where(d => d != newest && d.Warning.Length == 0))
                d.Warning = $"Older version of the same {(d.Class.Equals("Extension", StringComparison.OrdinalIgnoreCase) ? "extension" : "driver")} – only the newest ({newest.OfferedVersion}) is needed.";
        }
        foreach (var d in list) d.IsSelected = d.Warning.Length == 0;
        list = list.OrderBy(d => d.HasWarning).ThenBy(d => d.Device.Length == 0 ? d.Title : d.Device).ToList();
        string? err = r.ExitCode != 0 ? (r.Output.Trim() is { Length: > 0 } o ? o : "Windows Update didn't answer") : null;
        return (list, err);
    }

    private static string StripVersion(string title) => System.Text.RegularExpressions.Regex.Replace(title, @"\(?\d+(?:\.\d+){1,3}\)?\s*$", "").Trim(' ', '-');

    public static async Task<string> InstallAsync(IEnumerable<DriverUpdate> picks,bool quiet=true)
    {
        var ids = picks.Select(p => p.Id).Where(i => System.Text.RegularExpressions.Regex.IsMatch(i, "^[0-9a-fA-F-]{36}$")).ToList();
        if (ids.Count == 0) return "Nothing selected.";
        var idList = string.Join(",", ids.Select(i => $"'{i}'"));
        var script = $@"
$ErrorActionPreference='Stop'
$want = @({idList})
$s = New-Object -ComObject Microsoft.Update.Session
$s.ClientApplicationID = 'PC Optimizer'
$r = $s.CreateUpdateSearcher().Search(""IsInstalled=0 and Type='Driver'"")
$c = New-Object -ComObject Microsoft.Update.UpdateColl
foreach ($u in $r.Updates) {{ if ($want -contains $u.Identity.UpdateID) {{ if (-not $u.EulaAccepted) {{ $u.AcceptEula() }}; [void]$c.Add($u) }} }}
if ($c.Count -eq 0) {{ 'R|0|0|nothing found'; exit }}
$d = $s.CreateUpdateDownloader(); $d.Updates = $c; [void]$d.Download()
if (@($c | Where-Object {{ -not $_.IsDownloaded }}).Count -gt 0) {{ throw 'Driver download incomplete. Please retry.' }}
$i = $s.CreateUpdateInstaller(); $i.Updates = $c; $i.ForceQuiet = {(quiet?"$true":"$false")}; $res = $i.Install()
$ok = 0; for ($k=0; $k -lt $c.Count; $k++) {{ if ($res.GetUpdateResult($k).ResultCode -eq 2) {{ $ok++ }} }}
""R|$ok|$($c.Count)|$($res.RebootRequired)""";
        var r = await Ps(script, 3_600_000);
        var line = r.Output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("R|"));
        ActivityLog.Add("Drivers", $"Install {ids.Count}: {line ?? r.Output.Trim()}");
        if (line == null) return "Windows Update reported an error: " + r.Output.Trim();
        var f = line.Split('|');
        if(f[2]=="0")return "Selected packages no longer offered. Check again.";
        return $"Installed {f[1]} of {f[2]} driver update(s)." + (f.Length > 3 && f[3] == "True" ? " Restart Windows to finish." : "");
    }
}
