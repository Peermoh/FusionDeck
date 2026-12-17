using System.IO;
using System.Management;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>One driver from the laptop maker (ASUS) or NVIDIA, matched to a device in this PC.</summary>
public sealed class VendorDriver
{
    public string Source { get; init; } = "";          // "ASUS" or "NVIDIA"
    public string Category { get; init; } = "";
    public string Title { get; init; } = "";
    public string Version { get; init; } = "";         // as the maker writes it
    public string Date { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string Url { get; init; } = "";
    public string Sha256 { get; init; } = "";          // ASUS publishes it; checked after download
    public string SilentArgs { get; init; } = "";      // ASUS publishes the silent switches for each package
    public string Signer { get; init; } = "";          // the download must be validly signed by this company
    public string Device { get; init; } = "";          // the device in this PC it's for
    public string Installed { get; init; } = "";       // driver version that device has now
    public string State { get; set; } = "";            // "Update", "Up to date", "Yours is newer", "Can't compare", "App"
    public string Warning { get; set; } = "";
    public bool CanInstall { get; init; }
    public bool IsSelected { get; set; }
    public bool NeedsReboot { get; init; }
    public bool HasWarning => Warning.Length > 0;
    /// <summary>Short status for the list's status column.</summary>
    public string Status => State switch
    {
        "Update" => "Update",
        "Up to date" => "Up to date",
        "Yours is newer" => "Yours is newer",
        "Not installed" => "Not installed",
        "Microsoft Store app" => "Store app",
        "App / utility" => "App",
        _ => "Can't compare",
    };
    public string Sub =>
        (Device.Length > 0 ? $"For: {Device} · " : "") +
        (Installed.Length > 0 ? $"You have {Installed} · " : "") +
        $"{Source} {Version} · {Date}" + (SizeText.Length > 0 ? $" · {SizeText}" : "");
}

/// <summary>
/// Driver lists straight from ASUS (the support site's own driver list for your model, which names the hardware IDs
/// each package is for and its SHA-256) and NVIDIA (the lookup NVIDIA's own app uses, by graphics chip ID).
/// Downloads are checked (SHA-256 where published, and a valid signature from ASUS / NVIDIA) before they run.
/// </summary>
public static class VendorDrivers
{
    public static string DownloadFolder => Path.Combine(AppSettings.Folder, "Downloads");

    // ---------- what's in this PC ----------

    public sealed record Dev(string Name, string Version, string PnpId);

    /// <summary>Every hardware ID in the PC → the device and its current driver version.</summary>
    public static Dictionary<string, Dev> Devices()
    {
        var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var s = new ManagementObjectSearcher("SELECT DeviceID, DriverVersion FROM Win32_PnPSignedDriver");
            foreach (ManagementObject o in s.Get())
                using (o) if (o["DeviceID"] is string id && o["DriverVersion"] is string v) versions[id] = v;
        }
        catch { }
        var map = new Dictionary<string, Dev>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name, PNPDeviceID, HardwareID FROM Win32_PnPEntity");
            foreach (ManagementObject o in s.Get())
                using (o)
                {
                    var pnp = o["PNPDeviceID"]?.ToString() ?? "";
                    var dev = new Dev(o["Name"]?.ToString() ?? "", versions.GetValueOrDefault(pnp) ?? "", pnp);
                    if (o["HardwareID"] is string[] ids)
                        foreach (var id in ids) map.TryAdd(id, dev);
                }
        }
        catch { }
        return map;
    }

    /// <summary>The ASUS model code, e.g. "FA506QM" (from the motherboard name, or the model name).</summary>
    public static string AsusModel()
    {
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Product FROM Win32_BaseBoard");
            foreach (ManagementObject o in s.Get())
                using (o)
                {
                    var p = (o["Product"]?.ToString() ?? "").Trim();
                    if (Regex.IsMatch(p, @"^[A-Z]{1,3}\d{3,4}[A-Z0-9]{0,4}$")) return p;
                }
        }
        catch { }
        var m = Regex.Match(DeviceInfo.Current.Value.Model, @"\b([A-Z]{1,3}\d{3,4}[A-Z]{1,4})\b");
        return m.Success ? m.Groups[1].Value : "";
    }

    private static Version? V(string s)
    {
        var m = Regex.Match(s, @"\d+(\.\d+){1,3}");
        return m.Success && System.Version.TryParse(m.Value, out var v) ? v : null;
    }

    private static string Compare(string offered, string installed, out bool newer)
    {
        newer = false;
        var a = V(offered); var b = V(installed);
        // only compare when both use the same numbering (same first number) – ASUS packages sometimes have their own
        if (a == null || b == null) return "Can't compare (different numbering)";
        // a lower first number means an older driver generation; a higher one is often just ASUS's own package numbering
        if (a.Major < b.Major) return "Yours is newer";
        if (a.Major > b.Major) return "Can't compare (different numbering)";
        if (a > b) { newer = true; return "Update"; }
        return a == b ? "Up to date" : "Yours is newer";
    }

    // ---------- ASUS ----------

    public static async Task<List<VendorDriver>> AsusAsync(string model, CancellationToken ct = default)
    {
        int osid = Environment.OSVersion.Version.Build >= 22000 ? 52 : 45; // ASUS: 52 = Windows 11 64-bit, 45 = Windows 10 64-bit
        var url = $"https://www.asus.com/support/api/product.asmx/GetPDDrivers?website=global&model={Uri.EscapeDataString(model)}&osid={osid}&pdhashedid=";
        var json = await OAuth.Http.GetStringAsync(url, ct);
        var devices = await Task.Run(Devices, ct);
        return ParseAsus(json, devices, model);
    }

    /// <summary>ASUS's driver list → the drivers that fit the devices in this PC (newest per package).</summary>
    public static List<VendorDriver> ParseAsus(string json, IReadOnlyDictionary<string, Dev> devices, string model)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Result", out var res) || res.ValueKind != JsonValueKind.Object || !res.TryGetProperty("Obj", out var cats))
            throw new InvalidOperationException($"ASUS has no driver list for \"{model}\". Check the model name (it's on the sticker under the laptop).");
        var all = new List<VendorDriver>();
        foreach (var cat in cats.EnumerateArray())
        {
            var catName = cat.GetProperty("Name").GetString() ?? "";
            if (!cat.TryGetProperty("Files", out var files)) continue;
            // the list has several versions of each package, newest first: keep the newest one per title that fits this PC
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files.EnumerateArray())
            {
                string S(string p) => f.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                var title = S("Title");
                var dl = f.TryGetProperty("DownloadUrl", out var d) && d.TryGetProperty("Global", out var g) ? g.GetString() ?? "" : "";
                var exe = S("ExeModule");
                var args = exe.Contains("%%") ? exe[(exe.IndexOf("%%") + 2)..].Trim() : "";
                var ids = f.TryGetProperty("HardwareInfoList", out var hl) && hl.ValueKind == JsonValueKind.Array
                    ? hl.EnumerateArray().Select(h => h.TryGetProperty("hardwareid", out var x) ? x.GetString() ?? "" : "").Where(x => x.Length > 0).ToList()
                    : new List<string>();
                Dev? dev = null;
                foreach (var id in ids) if (devices.TryGetValue(id, out var hit)) { dev = hit; break; }
                if (ids.Count > 0 && dev == null) continue;           // a driver for hardware this PC doesn't have
                if (!seen.Add(title)) continue;                         // an older version of one already listed
                bool isStore = !dl.StartsWith("https://dlcdnets.asus.com/", StringComparison.OrdinalIgnoreCase);
                var item = new VendorDriver
                {
                    Source = "ASUS", Category = catName, Title = $"{catName}: {title}", Version = S("Version"),
                    Date = S("ReleaseDate").Replace('/', '-'), SizeText = S("FileSize"), Url = dl, Sha256 = S("sha256"),
                    SilentArgs = args, Signer = "ASUSTeK", Device = dev?.Name ?? "", Installed = dev?.Version ?? "",
                    NeedsReboot = S("Reboot") == "1",
                    CanInstall = !isStore && args.Length > 0 && S("sha256").Length == 64,
                };
                if (dev == null)
                {
                    item.State = isStore ? "Microsoft Store app" : "App / utility";
                    item.Warning = isStore ? "Get it from the Microsoft Store." : "An ASUS app rather than a driver – only install it if you want it.";
                }
                else
                {
                    item.State = Compare(item.Version, item.Installed, out var newer);
                    item.IsSelected = newer && item.CanInstall;
                    if (item.State == "Yours is newer") item.Warning = "Your driver is newer than ASUS's – keep yours.";
                    else if (item.State.StartsWith("Can't")) item.Warning = "ASUS numbers this package differently from the driver, so it can't be compared – install only if something isn't working.";
                }
                if (title.Contains("System Control Interface", StringComparison.OrdinalIgnoreCase) && DirectFan.SciTooNew(item.Version))
                {
                    item.IsSelected = false;
                    item.Warning = "This version stops PC Optimizer's direct fan control (3.1.41 and newer). Fine to install if you don't use it.";
                }
                if (!item.CanInstall && dev != null && item.Warning.Length == 0) item.Warning = "Can't be installed from here (no checksum or silent install from ASUS).";
                all.Add(item);
            }
        }
        // several ASUS packages can fit one device (e.g. "Realtek Audio" and "Audio Driver"): keep the newest one
        var drivers = all.Where(x => x.Device.Length > 0)
            .GroupBy(x => x.Device + "|" + x.Installed)
            .Select(g => g.OrderByDescending(x => V(x.Version) ?? new Version(0, 0)).First());
        return drivers.Concat(all.Where(x => x.Device.Length == 0))
            .OrderByDescending(x => x.IsSelected).ThenBy(x => x.Device.Length == 0).ThenBy(x => x.Category).ToList();
    }

    // ---------- NVIDIA ----------

    /// <summary>NVIDIA's driver version from Windows' one: 32.0.15.6607 → 566.07.</summary>
    public static string NvidiaVersion(string windowsVersion)
    {
        var p = windowsVersion.Split('.');
        if (p.Length < 4) return windowsVersion;
        var digits = (p[2] + p[3].PadLeft(4, '0'));
        if (digits.Length < 5) return windowsVersion;
        digits = digits[^5..];
        return $"{digits[..3]}.{digits[3..]}";
    }

    public static async Task<VendorDriver?> NvidiaAsync(CancellationToken ct = default)
    {
        string? devId = null, name = null, winVer = null;
        bool laptop = false;
        await Task.Run(() =>
        {
            try
            {
                using var s = new ManagementObjectSearcher("SELECT Name, PNPDeviceID, DriverVersion FROM Win32_VideoController");
                foreach (ManagementObject o in s.Get())
                    using (o)
                    {
                        var m = Regex.Match(o["PNPDeviceID"]?.ToString() ?? "", @"VEN_10DE&DEV_([0-9A-F]{4})", RegexOptions.IgnoreCase);
                        if (m.Success) { devId = m.Groups[1].Value.ToUpperInvariant(); name = o["Name"]?.ToString(); winVer = o["DriverVersion"]?.ToString(); }
                    }
                using var b = new ManagementObjectSearcher("SELECT Name FROM Win32_Battery");
                laptop = b.Get().Count > 0;
            }
            catch { }
        }, ct);
        if (devId == null) return null;
        var os = Environment.OSVersion.Version;
        var q = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["dIDa"] = "", ["osC"] = $"{os.Major}.{os.Minor}", ["osB"] = os.Build.ToString(), ["is6"] = "1", ["lg"] = "1033",
            ["iLp"] = laptop ? "1" : "0", ["prvMd"] = "0", ["gcV"] = "3.27.0.112", ["gIsB"] = "0", ["dch"] = "1", ["upCRD"] = "0", ["isCRD"] = "0",
        }).Replace("\"dIDa\":\"\"", $"\"dIDa\":[\"{devId}_10DE\"]");
        var url = "https://gfwsl.geforce.com/nvidia_web_services/controller.gfeclientcontent.NG.php/com.nvidia.services.GFEClientContent_NG.getDispDrvrByDevid/" + Uri.EscapeDataString(q);
        using var doc = JsonDocument.Parse(await OAuth.Http.GetStringAsync(url, ct));
        if (!doc.RootElement.TryGetProperty("DriverAttributes", out var a) || a.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("NVIDIA didn't return a driver for this graphics chip.");
        string A(string p) => a.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var ver = A("Version");
        var installed = winVer != null ? NvidiaVersion(winVer) : "";
        var date = A("ReleaseDateTime");
        var item = new VendorDriver
        {
            Source = "NVIDIA", Category = "Graphics", Title = $"Graphics: NVIDIA {A("Name")}", Version = ver,
            Date = date.Length >= 10 ? date[..10] : date, Url = A("DownloadURLAdmin"), Signer = "NVIDIA Corporation",
            SilentArgs = "-s -noreboot", Device = name ?? "", Installed = installed, CanInstall = A("DownloadURLAdmin").StartsWith("https://", StringComparison.OrdinalIgnoreCase),
            SizeText = "about 1 GB",
        };
        bool newer = decimal.TryParse(ver, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var o2)
                  && decimal.TryParse(installed, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var i2) && o2 > i2;
        item.State = installed.Length == 0 ? "Not installed" : newer ? "Update" : ver == installed ? "Up to date" : "Yours is newer";
        item.IsSelected = newer;
        if (newer) item.Warning = "NVIDIA's newest driver is often newer than ASUS's tested one. It installs keeping your settings; the screen goes black for a few seconds.";
        return item;
    }

    // ---------- download, check, install ----------

    public static async Task<(bool ok, bool reboot, string message)> InstallAsync(VendorDriver d, IProgress<string> p, CancellationToken ct = default,bool quiet=true)
    {
        if (!d.CanInstall) return (false, false, $"{d.Title}: can't be installed from here.");
        Directory.CreateDirectory(DownloadFolder);
        var name = Path.GetFileName(new Uri(d.Url).LocalPath);
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return (false, false, $"{d.Title}: unexpected download type.");
        var file = Path.Combine(DownloadFolder, Guid.NewGuid().ToString("N")+"-"+name);
        try
        {
            using (var resp = await OAuth.Http.GetAsync(d.Url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? 0, got = 0;
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(file);
                var buf = new byte[1 << 20];
                int n; var last = DateTime.MinValue;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    got += n;
                    if (DateTime.UtcNow - last > TimeSpan.FromMilliseconds(500))
                    {
                        last = DateTime.UtcNow;
                        p.Report($"Downloading {d.Title}: {Format.Bytes(got)}" + (total > 0 ? $" of {Format.Bytes(total)} ({got * 100 / total}%)" : ""));
                    }
                }
            }
            if (d.Sha256.Length == 64)
            {
                p.Report($"Checking {d.Title}…");
                string hash;
                await using (var fs = File.OpenRead(file)) hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
                if (!hash.Equals(d.Sha256, StringComparison.OrdinalIgnoreCase))
                { File.Delete(file); return (false, false, $"{d.Title}: the download doesn't match ASUS's checksum, so it wasn't run."); }
            }
            var (sigOk, signer) = await SignatureAsync(file);
            if (!sigOk || !signer.Contains(d.Signer, StringComparison.OrdinalIgnoreCase))
            { File.Delete(file); return (false, false, $"{d.Title}: the download isn't validly signed by {d.Signer}, so it wasn't run. ({signer})"); }
            p.Report($"Installing {d.Title} (signed by {d.Signer})… the screen may flicker.");
            int code;
            if(quiet) code=(await ProcessRunner.RunAsync(file,d.SilentArgs,1_800_000)).ExitCode;
            else {
                using var process=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file){UseShellExecute=false,WorkingDirectory=System.IO.Path.GetDirectoryName(file)!});
                if(process==null)return(false,false,"Installer could not start.");
                await process.WaitForExitAsync();
                code=process.ExitCode;
            }
            ActivityLog.Add("Drivers",$"{d.Source} {d.Title} {d.Version} exit {code}");
            bool ok=code is 0 or 3010 or 1641;
            return (ok,ok && (d.NeedsReboot || code!=0),ok?$"{d.Title} installer completed.":$"{d.Title} exited with code {code}.");
        }
        catch (OperationCanceledException) { return (false, false, $"{d.Title}: stopped."); }
        catch (Exception ex) { return (false, false, $"{d.Title}: {ex.Message}"); }
        finally { try { if (File.Exists(file)) File.Delete(file); } catch { } }
    }

    private static async Task<(bool ok, string signer)> SignatureAsync(string file)
    {
        var ps = $"$ProgressPreference='SilentlyContinue'; $s = Get-AuthenticodeSignature -LiteralPath '{file.Replace("'", "''")}'; \"SIG|$($s.Status)|$($s.SignerCertificate.Subject)\"";
        var enc = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(ps));
        var r = await ProcessRunner.RunAsync("powershell", $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {enc}", 120_000);
        var line = r.Output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("SIG|")) ?? "";
        var parts = line.Length > 4 ? line[4..].Split('|', 2) : Array.Empty<string>();
        return parts.Length == 2 ? (parts[0] == "Valid", parts[1]) : (false, "signature couldn't be read");
    }
}
