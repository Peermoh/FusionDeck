using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>The installed "ASUS System Control Interface" device and its driver.</summary>
public record SciDevice(string Name, string? Version, string? InfName, string DeviceId, string[] HardwareIds);

/// <summary>A driver package the user picked, after PC Optimizer checked it.</summary>
public record DriverPackage(string InfPath, string? Version, string? CatalogPath, string? Signer, bool SignatureValid,
                            bool MatchesDevice, List<string> Problems, List<string> Warnings)
{
    public bool CanInstall => Problems.Count == 0;
}

/// <summary>
/// Guided install of an older ASUS System Control Interface driver (3.1.38.0 is reported to let direct fan
/// control see the fans; 3.1.41.0 and later hide them).
///
/// PC Optimizer never downloads drivers. The user downloads the official package themselves and points the
/// helper at it. The helper then: checks it (right device, version, valid Microsoft/ASUS signature),
/// makes a restore point, saves a copy of the current driver, force-installs the chosen one, and re-checks.
/// Undo: "Put back my previous driver" (from the saved copy), Device Manager → Roll Back Driver, or System Restore.
/// </summary>
public static partial class AsusDriverHelper
{
    public const string ReportedGoodVersion = "3.1.38.0";
    public static readonly Version FirstBadVersion = new(3, 1, 41, 0);

    public static string WorkRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCOptimizer", "DriverHelper");
    public static string BackupRoot => Path.Combine(WorkRoot, "Backup");

    // ---------- the device ----------

    public static SciDevice? FindDevice()
    {
        try
        {
            using var s = new ManagementObjectSearcher(
                "SELECT DeviceName, DriverVersion, InfName, DeviceID FROM Win32_PnPSignedDriver WHERE DeviceName LIKE '%System Control Interface%'");
            foreach (ManagementObject mo in s.Get())
            using (mo)
            {
                var id = (string?)mo["DeviceID"];
                if (string.IsNullOrEmpty(id)) continue;
                var ids = new List<string>();
                try
                {
                    using var e = new ManagementObjectSearcher(
                        $"SELECT HardwareID, CompatibleID FROM Win32_PnPEntity WHERE DeviceID = '{id.Replace("\\", "\\\\").Replace("'", "\\'")}'");
                    foreach (ManagementObject p in e.Get())
                    using (p)
                    {
                        if (p["HardwareID"] is string[] h) ids.AddRange(h);
                        if (p["CompatibleID"] is string[] c) ids.AddRange(c);
                    }
                }
                catch { }
                return new SciDevice((string?)mo["DeviceName"] ?? "ASUS System Control Interface",
                    (string?)mo["DriverVersion"], (string?)mo["InfName"], id, ids.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
            }
        }
        catch { }
        return null;
    }

    // ---------- reading .inf files ----------

    [GeneratedRegex(@"^\s*DriverVer\s*=\s*[^,\r\n]*,\s*([0-9]+(?:\.[0-9]+){1,3})", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex DriverVerLine();

    [GeneratedRegex(@"^\s*CatalogFile(?:\.NTamd64|\.NT)?\s*=\s*([^\r\n;]+)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex CatalogLine();

    private static string ReadInf(string path)
    {
        // .inf files are either UTF-16 (with BOM) or plain ANSI/ASCII; ReadAllText handles both via BOM detection.
        try { return File.ReadAllText(path); } catch { return ""; }
    }

    public static string? InfVersion(string infPath)
    {
        var m = DriverVerLine().Match(ReadInf(infPath));
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    public static bool IsTooNew(string? v) => v != null && Version.TryParse(v, out var ver) && ver >= FirstBadVersion;

    // ---------- step 2: open the package the user picked and check it (changes nothing on the PC) ----------

    /// <summary>Turns a picked .inf / folder / .zip / .cab into a folder and finds the driver's .inf in it.</summary>
    public static async Task<(string? inf, string message)> LocateInfAsync(string picked, SciDevice? device)
    {
        string folder;
        try
        {
            if (Directory.Exists(picked)) folder = picked;
            else if (!File.Exists(picked)) return (null, "That file doesn't exist any more.");
            else
            {
                var ext = Path.GetExtension(picked).ToLowerInvariant();
                switch (ext)
                {
                    case ".inf":
                        folder = Path.GetDirectoryName(picked)!;
                        break;
                    case ".zip":
                        folder = NewWorkFolder("unzipped");
                        await Task.Run(() => ZipFile.ExtractToDirectory(picked, folder, overwriteFiles: true));
                        break;
                    case ".cab":
                        folder = NewWorkFolder("cab");
                        var r = await ProcessRunner.RunAsync("expand.exe", $"\"{picked}\" -F:* \"{folder}\"", 300_000);
                        if (r.ExitCode != 0) return (null, "Windows couldn't open that .cab file:\n" + r.Output);
                        break;
                    case ".exe":
                        return (null, "That's an installer (.exe), not a driver package. PC Optimizer won't run downloaded installers.\n\n" +
                                      "Instead: if it came from the ASUS site, open it with 7-Zip (right-click → 7-Zip → Extract) and choose the extracted folder; " +
                                      "or download the .cab for 3.1.38.0 from the Microsoft Update Catalog and choose that.");
                    default:
                        return (null, "Choose the driver's .inf file, the folder it's in, a .zip, or a .cab from the Microsoft Update Catalog.");
                }
            }
        }
        catch (Exception ex) { return (null, "Couldn't open the package: " + ex.Message); }

        List<string> infs;
        try { infs = Directory.EnumerateFiles(folder, "*.inf", SearchOption.AllDirectories).ToList(); }
        catch (Exception ex) { return (null, "Couldn't read the folder: " + ex.Message); }
        if (infs.Count == 0) return (null, "No driver (.inf file) was found in it. If it contains another .zip or .cab, extract that and choose it instead.");

        // Prefer an .inf that lists this laptop's device; then one named like ASUS's SCI driver.
        string? best = null;
        if (device != null)
            best = infs.FirstOrDefault(i => { var t = ReadInf(i); return device.HardwareIds.Any(h => t.Contains(h, StringComparison.OrdinalIgnoreCase)); });
        best ??= infs.FirstOrDefault(i => Path.GetFileName(i).StartsWith("asussci", StringComparison.OrdinalIgnoreCase));
        best ??= infs.FirstOrDefault(i => ReadInf(i).Contains("System Control Interface", StringComparison.OrdinalIgnoreCase));
        return best == null
            ? (null, $"Found {infs.Count} driver file(s), but none is the ASUS System Control Interface driver.")
            : (best, "Found " + Path.GetFileName(best));
    }

    /// <summary>Checks a package: version, that it's for this device, and a valid Microsoft/ASUS signature. Read-only.</summary>
    public static async Task<DriverPackage> CheckAsync(string infPath, SciDevice? device)
    {
        var problems = new List<string>();
        var warnings = new List<string>();
        var text = ReadInf(infPath);
        var version = InfVersion(infPath);

        if (version == null) problems.Add("The .inf has no version line (DriverVer).");
        else if (IsTooNew(version)) problems.Add($"It's version {version} – versions from 3.1.41 on hide the fans too. You need an older one ({ReportedGoodVersion}).");
        else if (version != ReportedGoodVersion) warnings.Add($"It's version {version}. Only {ReportedGoodVersion} has been reported to work; this one is untested.");

        bool matches = device != null && device.HardwareIds.Any(h => text.Contains(h, StringComparison.OrdinalIgnoreCase));
        if (device == null) problems.Add("The ASUS System Control Interface device wasn't found on this PC.");
        else if (!matches) problems.Add("This driver doesn't list your laptop's ASUS System Control Interface device, so Windows wouldn't use it.");

        // signature: the .inf names a catalog (.cat) that is signed; Windows checks every file against it at install.
        string? catPath = null, signer = null;
        bool sigOk = false;
        var cm = CatalogLine().Match(text);
        if (!cm.Success) problems.Add("The .inf names no signed catalog (.cat), so it isn't a signed driver.");
        else
        {
            catPath = Path.Combine(Path.GetDirectoryName(infPath)!, cm.Groups[1].Value.Trim().Trim('"'));
            if (!File.Exists(catPath)) problems.Add($"The signature file {Path.GetFileName(catPath)} is missing from the package.");
            else
            {
                var ps = "$ProgressPreference='SilentlyContinue'\n$s = Get-AuthenticodeSignature -LiteralPath $args[0]\n" +
                         "\"$($s.Status)|$($s.SignerCertificate.Subject)\"";
                var script = Path.Combine(NewWorkFolder("sigcheck"), "check.ps1");
                await File.WriteAllTextAsync(script, ps);
                var r = await ProcessRunner.RunAsync("powershell", $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" \"{catPath}\"", 60_000);
                var line = r.Output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Contains('|')) ?? "";
                var parts = line.Split('|', 2);
                var status = parts.ElementAtOrDefault(0) ?? "";
                signer = parts.ElementAtOrDefault(1);
                bool trustedSigner = signer != null &&
                    (signer.Contains("O=Microsoft Corporation", StringComparison.OrdinalIgnoreCase) ||
                     signer.Contains("ASUSTeK", StringComparison.OrdinalIgnoreCase));
                sigOk = status.Equals("Valid", StringComparison.OrdinalIgnoreCase) && trustedSigner;
                if (!status.Equals("Valid", StringComparison.OrdinalIgnoreCase))
                    problems.Add($"The signature isn't valid (Windows says: {(status.Length > 0 ? status : r.Output.Trim())}). Don't use this package.");
                else if (!trustedSigner)
                    problems.Add($"It's signed, but not by Microsoft or ASUS (signer: {signer}). Don't use this package.");
            }
        }
        return new DriverPackage(infPath, version, catPath, signer, sigOk, matches, problems, warnings);
    }

    // ---------- step 3: back up, install, re-check ----------

    /// <summary>Saves a copy of the driver now in use (pnputil /export-driver), so it can be put back later.</summary>
    public static async Task<(bool ok, string folderOrError)> BackupCurrentAsync(SciDevice device)
    {
        if (string.IsNullOrEmpty(device.InfName)) return (false, "Windows didn't say which driver file is in use.");
        var dest = Path.Combine(BackupRoot, $"SCI-{device.Version ?? "unknown"}");
        if (Directory.Exists(dest) && Directory.EnumerateFiles(dest, "*.inf", SearchOption.AllDirectories).Any())
            return (true, dest); // already saved this version earlier
        Directory.CreateDirectory(dest);
        var r = await ProcessRunner.RunAsync("pnputil", $"/export-driver {device.InfName} \"{dest}\"", 120_000);
        bool ok = r.ExitCode == 0 && Directory.EnumerateFiles(dest, "*.inf", SearchOption.AllDirectories).Any();
        ActivityLog.Add("Drivers", ok ? $"Saved a copy of SCI driver {device.Version} to {dest}" : "Driver backup failed: " + r.Output.Trim());
        return ok ? (true, dest) : (false, r.Output.Trim());
    }

    /// <summary>The saved copy of the previous driver, if there is one (newest first).</summary>
    public static (string inf, string version)? LatestBackup(string? notVersion = null)
    {
        try
        {
            if (!Directory.Exists(BackupRoot)) return null;
            foreach (var d in Directory.GetDirectories(BackupRoot).OrderByDescending(Directory.GetLastWriteTimeUtc))
            {
                var inf = Directory.EnumerateFiles(d, "*.inf", SearchOption.AllDirectories).FirstOrDefault();
                var v = inf == null ? null : InfVersion(inf);
                if (inf != null && v != null && v != notVersion) return (inf, v);
            }
        }
        catch { }
        return null;
    }

    private const uint INSTALLFLAG_FORCE = 0x1;

    [DllImport("newdev.dll", EntryPoint = "UpdateDriverForPlugAndPlayDevicesW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UpdateDriverForPlugAndPlayDevices(IntPtr hwnd, string hardwareId, string fullInfPath, uint flags, out bool rebootRequired);

    /// <summary>
    /// Installs the given .inf on the SCI device even though it's older than the current driver
    /// (INSTALLFLAG_FORCE – the same thing Device Manager's "Have Disk…" does). The newer driver stays in
    /// Windows' driver store, so Device Manager's Roll Back Driver can return to it.
    /// </summary>
    public static (bool ok, bool reboot, string message) ForceInstall(string infPath, SciDevice device)
    {
        var text = ReadInf(infPath);
        var ids = device.HardwareIds.Where(h => text.Contains(h, StringComparison.OrdinalIgnoreCase)).ToList();
        if (ids.Count == 0) return (false, false, "The driver doesn't list this device.");
        string last = "";
        foreach (var id in ids) // most specific hardware ID first (Windows lists them that way)
        {
            if (UpdateDriverForPlugAndPlayDevices(IntPtr.Zero, id, Path.GetFullPath(infPath), INSTALLFLAG_FORCE, out bool reboot))
            {
                ActivityLog.Add("Drivers", $"Installed {Path.GetFileName(infPath)} ({InfVersion(infPath)}) on {device.Name}" + (reboot ? " – restart needed" : ""));
                return (true, reboot, "Installed.");
            }
            int err = Marshal.GetLastWin32Error();
            last = $"{new Win32Exception(err).Message} (0x{err:X8})";
        }
        ActivityLog.Add("Drivers", "Driver install failed: " + last);
        return (false, false, last);
    }

    private static string NewWorkFolder(string kind)
    {
        var d = Path.Combine(WorkRoot, $"{kind}-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
        Directory.CreateDirectory(d);
        return d;
    }
}
