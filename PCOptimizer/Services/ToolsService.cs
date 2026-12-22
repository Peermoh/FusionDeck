using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

public record InstalledProgram(string Name, string Publisher, string Version, long SizeBytes, string InstallDate,
                               string UninstallString, string Scope, string InstallLocation = "", string RegistryPath = "", string DisplayIcon = "")
{
    public string SizeText => SizeBytes > 0 ? Format.Bytes(SizeBytes) : "";
    public string LocationLabel => string.IsNullOrWhiteSpace(InstallLocation) ? "No install folder registered. Use Show app files to inspect related paths." : InstallLocation;
    public string Details => string.Join(" · ", new[] { Publisher, Version, InstallDate, Scope }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

public class FoundFile : System.ComponentModel.INotifyPropertyChanged
{
    public required string Path { get; init; }
    public required long Size { get; init; }
    public DateTime Modified { get; init; }
    public string SizeText => Format.Bytes(Size);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string Name => System.IO.Path.GetFileName(Path);
    /// <summary>For duplicates: the group number (files with the same number are identical).</summary>
    public int Group { get; init; }
    public string? Fingerprint {get;init;}
    private bool? component;
    public bool IsComponent => component??=PrivacyService.IsProtected(Path) ||
        new[]{@"\AppData\",@"\node_modules\",@"\.git\",@"\.nuget\",@"\site-packages\",@"\bin\Debug\",@"\bin\Release\",@"\obj\"}.Any(p=>Path.Contains(p,StringComparison.OrdinalIgnoreCase)) ||
        System.IO.Path.GetExtension(Path).ToLowerInvariant() is ".exe" or ".dll" or ".sys" or ".pyd" or ".node" or ".ocx" or ".drv" or ".so";
    public bool CanChoose=>!IsComponent;
    public string Decision=>IsComponent?"Protected":IsSelected?"Recycle":"Keep";
    public string Detail=> (Group>0?$"Set {Group}   /   ":"")+(Modified==default?"Date unknown":Modified.ToString("dd MMM yyyy, HH:mm"))+(IsComponent?"   /   App or system file":"");
    public string GroupText => Group > 0 ? $"Set {Group}" : "";
    /// <summary>Extra info shown instead of the folder line (e.g. "empty folder").</summary>
    public string Note { get; init; } = "";
    public string SubText => Kind != "Folder" ? Note : Note.Length > 0 ? $"{Note} · {SizeText}" : Folder;
    /// <summary>Folder, Shortcut, Registry, Service or Task (uninstaller traces).</summary>
    public string Kind { get; init; } = "Folder";
    public string KindIcon => Kind switch { "Shortcut" => "\uE71B", "Registry" => "\uE8F1", "Service" => "\uE912", "Task" => "\uE916", _ => "\uE8B7" };
    /// <summary>Services and scheduled tasks are only shown – remove those in Windows' own tools.</summary>
    public bool CanRemove => Kind is "Folder" or "Shortcut" or "Registry";
    private bool _sel;
    public bool IsSelected { get => _sel; set { _sel = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); PropertyChanged?.Invoke(this,new(nameof(Decision))); } }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

public record DriveRow(string Letter, string Label, string Media, long Size, long Free)
{
    public string Text => $"{Letter}  {Label}  ·  {Media}  ·  {Format.Bytes(Free)} free of {Format.Bytes(Size)}";
}

public static class ToolsService
{
    // ---------- uninstaller ----------

    public static List<InstalledProgram> GetInstalledPrograms()
    {
        var list = new List<InstalledProgram>();
        void Read(RegistryHive hive, RegistryView view, string scope)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view).OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                if (root == null) return;
                foreach (var name in root.GetSubKeyNames())
                {
                    try
                    {
                        using var k = root.OpenSubKey(name);
                        if (k == null) continue;
                        var display = k.GetValue("DisplayName") as string;
                        var un = k.GetValue("UninstallString") as string;
                        if (string.IsNullOrWhiteSpace(display) || string.IsNullOrWhiteSpace(un)) continue;
                        if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;   // hidden from Settings → Apps too
                        if (k.GetValue("ParentKeyName") != null) continue;                  // updates / sub-components
                        if (k.GetValue("ReleaseType") is string rt && rt.Contains("Update", StringComparison.OrdinalIgnoreCase)) continue;
                        long size = k.GetValue("EstimatedSize") is int kb ? kb * 1024L : 0;
                        var date = k.GetValue("InstallDate") as string ?? "";
                        if (date.Length == 8 && DateTime.TryParseExact(date, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d)) date = d.ToShortDateString();
                        list.Add(new InstalledProgram(display.Trim(), (k.GetValue("Publisher") as string ?? "").Trim(),
                            k.GetValue("DisplayVersion") as string ?? "", size, date, un, scope,
                            (k.GetValue("InstallLocation") as string ?? "").Trim().Trim('"'), $"{hive}|{view}|{name}",
                            (k.GetValue("DisplayIcon") as string ?? "").Split(',')[0].Trim().Trim('"')));
                    }
                    catch { }
                }
            }
            catch { }
        }
        Read(RegistryHive.LocalMachine, RegistryView.Registry64, "all users");
        Read(RegistryHive.LocalMachine, RegistryView.Registry32, "all users");
        Read(RegistryHive.CurrentUser, RegistryView.Default, "you only");
        return list.GroupBy(p => (p.Name, p.Version)).Select(g => g.First())
                   .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Splits an UninstallString into program + arguments.</summary>
    public static (string file, string args) SplitCommand(string cmd)
    {
        cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            if (end > 0) return (cmd[1..end], cmd[(end + 1)..].Trim());
        }
        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return (cmd[..(exe + 4)], cmd[(exe + 4)..].Trim());
        int sp = cmd.IndexOf(' ');
        return sp > 0 ? (cmd[..sp], cmd[(sp + 1)..]) : (cmd, "");
    }

    /// <summary>Runs the program's own uninstaller (the same thing Settings → Apps → Uninstall does) and waits for it.</summary>
    public static async Task<string> UninstallAsync(InstalledProgram p)
    {
        var (file, args) = SplitCommand(p.UninstallString);
        // MSI: /I (repair/modify) → /X (remove)
        if (Path.GetFileName(file).Equals("MsiExec.exe", StringComparison.OrdinalIgnoreCase))
            args = System.Text.RegularExpressions.Regex.Replace(args, @"^/I", "/X", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        try
        {
            using var proc = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
            ActivityLog.Add("Uninstaller", "Started uninstaller for " + p.Name);
            if (proc != null) await proc.WaitForExitAsync();
            return $"The uninstaller for \"{p.Name}\" finished. (Some uninstallers keep running in another window – press Refresh when it's done.)";
        }
        catch (Exception ex) { return $"Couldn't start the uninstaller for \"{p.Name}\": {ex.Message}"; }
    }

    // ---------- app files & leftovers ----------

    /// <summary>
    /// Folders that belong to a program: where it's installed plus same-named folders in Program Files, ProgramData and
    /// your AppData. Only exact name matches are listed (never a whole publisher folder), and only folders that exist.
    /// </summary>
    public static List<FoundFile> FindAppFolders(InstalledProgram p)
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string[] roots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Path.Combine(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) ?? "", "LocalLow"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.GetTempPath().TrimEnd('\\'),
        };
        var names = NameVariants(p.Name);
        var candidates = new List<string>();
        if (p.InstallLocation.Length > 3) candidates.Add(p.InstallLocation);
        foreach (var exe in new[] { p.DisplayIcon, SplitCommand(p.UninstallString).file })
        {
            if (exe.Length < 4 || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            var dir = Path.GetDirectoryName(exe);
            if (dir != null && !dir.StartsWith(win, StringComparison.OrdinalIgnoreCase) && !dir.Contains(@"\Installer", StringComparison.OrdinalIgnoreCase)
                && !dir.Contains("Package Cache", StringComparison.OrdinalIgnoreCase)) candidates.Add(dir);
        }
        foreach (var root in roots.Where(r => r.Length > 0))
            foreach (var n in names)
            {
                candidates.Add(Path.Combine(root, n));
                if (p.Publisher.Length > 1) candidates.Add(Path.Combine(root, CleanPublisher(p.Publisher), n));
            }
        var result = new List<FoundFile>();
        foreach (var c in candidates.Select(c => c.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(c) || IsTooBroad(c, roots)) continue;
            if (result.Any(r => c.StartsWith(r.Path + "\\", StringComparison.OrdinalIgnoreCase))) continue; // already inside a listed folder
            result.RemoveAll(r => r.Path.StartsWith(c + "\\", StringComparison.OrdinalIgnoreCase));
            long size = 0; int files = 0;
            try
            {
                foreach (var f in Walk(c, CancellationToken.None)) { try { size += f.Length; files++; } catch { } if (files > 200_000) break; }
            }
            catch { }
            result.Add(new FoundFile { Path = c, Size = size, Modified = Directory.GetLastWriteTime(c), Note = files == 0 ? "empty folder" : $"{files:N0} files" });
        }
        var dirs = result.Select(r => r.Path).ToList();
        try { result.AddRange(FindShortcuts(names, dirs)); } catch { }
        try { result.AddRange(FindRegistryKeys(p, names)); } catch { }
        try { result.AddRange(FindServices(names, dirs)); } catch { }
        try { result.AddRange(FindTasks(names, dirs)); } catch { }
        return result;
    }

    private static bool NameHit(string text, List<string> names) =>
        names.Any(n => text.Equals(n, StringComparison.OrdinalIgnoreCase) || text.StartsWith(n + " ", StringComparison.OrdinalIgnoreCase));

    private static bool UnderAny(string text, List<string> dirs) =>
        dirs.Any(d => d.Length > 3 && text.Contains(d.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));

    /// <summary>Start-menu and desktop shortcuts named after the program, or pointing into its folders.</summary>
    private static IEnumerable<FoundFile> FindShortcuts(List<string> names, List<string> dirs)
    {
        string[] places =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var place in places.Where(Directory.Exists))
        {
            // a Start-menu folder named after the program
            foreach (var d in Directory.EnumerateDirectories(place))
                if (NameHit(Path.GetFileName(d), names) && seen.Add(d))
                    yield return new FoundFile { Path = d, Size = 0, Kind = "Shortcut", Note = "Start-menu folder" };
            IEnumerable<string> links;
            try { links = Directory.EnumerateFiles(place, "*.lnk", SearchOption.AllDirectories).ToList(); } catch { continue; }
            foreach (var l in links)
            {
                if (seen.Any(x => l.StartsWith(x + "\\", StringComparison.OrdinalIgnoreCase))) continue;
                bool hit = NameHit(Path.GetFileNameWithoutExtension(l), names);
                if (!hit && dirs.Count > 0) { var t = LinkTarget(l); hit = t != null && UnderAny(t, dirs); }
                if (hit && seen.Add(l)) yield return new FoundFile { Path = l, Size = 0, Kind = "Shortcut", Note = "Shortcut" };
            }
        }
    }

    private static string? LinkTarget(string lnk)
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return null;
            dynamic sh = Activator.CreateInstance(t)!;
            try { return (string)sh.CreateShortcut(lnk).TargetPath; }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(sh); }
        }
        catch { return null; }
    }

    private static readonly string[] NeverKeys = { "Microsoft", "Classes", "Policies", "Windows", "Wow6432Node", "Clients", "RegisteredApplications", "Intel", "Google", "Mozilla", "Apple Inc." };

    /// <summary>Settings keys named after the program (HKCU/HKLM \Software\[Publisher\]Name), never shared publisher keys.</summary>
    private static IEnumerable<FoundFile> FindRegistryKeys(InstalledProgram p, List<string> names)
    {
        var pubs = new List<string>();
        if (p.Publisher.Length > 1) { pubs.Add(p.Publisher.Trim()); pubs.Add(CleanPublisher(p.Publisher)); }
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, label) in new[] { (Registry.CurrentUser, "HKCU"), (Registry.LocalMachine, "HKLM") })
            foreach (var root in new[] { "Software", @"Software\WOW6432Node" })
            {
                if (hive == Registry.CurrentUser && root.Contains("WOW")) continue;
                var paths = names.Where(n => !NeverKeys.Contains(n, StringComparer.OrdinalIgnoreCase)).Select(n => $@"{root}\{n}")
                    .Concat(pubs.Distinct().SelectMany(pub => names.Select(n => $@"{root}\{pub}\{n}")));
                foreach (var sub in paths)
                {
                    string? note = null;
                    try
                    {
                        using var k = hive.OpenSubKey(sub);
                        if (k != null) note = $"Registry key · {k.ValueCount} value(s), {k.SubKeyCount} sub-key(s)";
                    }
                    catch { }
                    var full = $@"{label}\{sub}";
                    if (note != null && found.Add(full)) yield return new FoundFile { Path = full, Size = 0, Kind = "Registry", Note = note };
                }
            }
    }

    /// <summary>Windows services whose program lives in the app's folders or that carry its name (shown only).</summary>
    private static IEnumerable<FoundFile> FindServices(List<string> names, List<string> dirs)
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        if (root == null) yield break;
        foreach (var name in root.GetSubKeyNames())
        {
            string img = "", disp = "";
            try
            {
                using var k = root.OpenSubKey(name);
                img = k?.GetValue("ImagePath") as string ?? "";
                disp = k?.GetValue("DisplayName") as string ?? "";
            }
            catch { continue; }
            if (img.Length == 0) continue;
            if (UnderAny(img, dirs) || NameHit(name, names) || NameHit(disp, names))
                yield return new FoundFile { Path = $"Service: {(disp.Length > 0 && !disp.StartsWith("@") ? disp : name)} ({name})", Size = 0, Kind = "Service",
                    Note = "Windows service – " + img.Trim() + " (shown only: stop/remove it in Services, or it's removed by the app's uninstaller)" };
        }
    }

    /// <summary>Scheduled tasks named after the app or that run something from its folders (shown only).</summary>
    private static IEnumerable<FoundFile> FindTasks(List<string> names, List<string> dirs)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Tasks");
        if (!Directory.Exists(dir)) yield break;
        List<string> files;
        try { files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList(); } catch { yield break; }
        foreach (var f in files)
        {
            var rel = f.Substring(dir.Length).TrimStart('\\');
            if (rel.StartsWith(@"Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
            bool hit = names.Any(n => Path.GetFileName(f).Contains(n, StringComparison.OrdinalIgnoreCase));
            if (!hit && dirs.Count > 0)
            {
                try { var x = File.ReadAllText(f); hit = UnderAny(x, dirs); } catch { }
            }
            if (hit) yield return new FoundFile { Path = @"Task: \" + rel, Size = 0, Kind = "Task", Note = "Scheduled task (shown only: remove it in Task Scheduler, or it's removed by the app's uninstaller)" };
        }
    }

    /// <summary>Removes a leftover registry key after saving it to a .reg file you can double-click to put it back.</summary>
    public static string RemoveRegistryKey(string full)
    {
        try
        {
            var (hive, sub) = full.StartsWith(@"HKCU\") ? (Registry.CurrentUser, full[5..]) : full.StartsWith(@"HKLM\") ? (Registry.LocalMachine, full[5..]) : (null, "");
            if (hive == null || sub.Count(c => c == '\\') < 1 || NeverKeys.Any(n => sub.Equals(@"Software\" + n, StringComparison.OrdinalIgnoreCase))) return "Refused: " + full;
            var backups = Path.Combine(AppSettings.Folder, "Backups");
            Directory.CreateDirectory(backups);
            var file = Path.Combine(backups, $"regkey-{DateTime.Now:yyyyMMdd-HHmmss}-{Math.Abs(full.GetHashCode()):x}.reg");
            using (var pr = Process.Start(new ProcessStartInfo("reg.exe", $"export \"{full}\" \"{file}\" /y") { CreateNoWindow = true, UseShellExecute = false }))
                pr?.WaitForExit(15000);
            if (!File.Exists(file)) return $"{full}: couldn't save a backup first, so it was left alone.";
            hive.DeleteSubKeyTree(sub, false);
            ActivityLog.Add("Uninstaller", $"Leftover registry key removed: {full} (backup: {file})");
            return "";
        }
        catch (Exception ex) { return $"{full}: {ex.Message}"; }
    }

    /// <summary>
    /// Only local fixed drives have a Recycle Bin. On a USB stick, card or network share Windows would delete for good,
    /// so FusionDeck skips those instead of quietly deleting permanently.
    /// </summary>
    static string NoBin(string path)
    {
        try
        {
            if (path.StartsWith(@"\\")) return "Skipped – network folders have no Recycle Bin, so it would be deleted for good: " + path;
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || new DriveInfo(root).DriveType != DriveType.Fixed)
                return "Skipped – this drive has no Recycle Bin, so it would be deleted for good: " + path;
            return "";
        }
        catch (Exception ex) { return $"Skipped – could not check the drive: {path} ({ex.Message})"; }
    }

    /// <summary>Moves a shortcut (file or Start-menu folder) to the Recycle Bin.</summary>
    public static string RecycleShortcut(string path)
    {
        try
        {
            if (NoBin(path) is { Length: > 0 } skip) return skip;
            if (Directory.Exists(path))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else return "Refused: " + path;
            ActivityLog.Add("Uninstaller", "Leftover shortcut moved to Recycle Bin: " + path);
            return "";
        }
        catch (Exception ex) { return $"{path}: {ex.Message}"; }
    }

    /// <summary>Opens where a trace lives: Explorer for files, Registry Editor at the key, Services, Task Scheduler.</summary>
    public static void OpenTrace(FoundFile f)
    {
        try
        {
            switch (f.Kind)
            {
                case "Registry":
                    using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Applets\Regedit"))
                        k.SetValue("LastKey", (f.Path.StartsWith("HKCU") ? "Computer\\HKEY_CURRENT_USER" : "Computer\\HKEY_LOCAL_MACHINE") + f.Path[4..]);
                    Process.Start(new ProcessStartInfo("regedit.exe", "/m") { UseShellExecute = true });
                    break;
                case "Service": Process.Start(new ProcessStartInfo("services.msc") { UseShellExecute = true }); break;
                case "Task": Process.Start(new ProcessStartInfo("taskschd.msc") { UseShellExecute = true }); break;
                case "Shortcut":
                    if (File.Exists(f.Path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{f.Path}\"") { UseShellExecute = true });
                    else OpenFolder(f.Path);
                    break;
                default: OpenFolder(f.Path); break;
            }
        }
        catch { }
    }

    /// <summary>Is the uninstall entry still in the registry?</summary>
    public static bool StillListed(InstalledProgram p)
    {
        var parts = p.RegistryPath.Split('|');
        if (parts.Length != 3 || !Enum.TryParse<RegistryHive>(parts[0], out var hive) || !Enum.TryParse<RegistryView>(parts[1], out var view)) return false;
        try
        {
            using var k = RegistryKey.OpenBaseKey(hive, view).OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + parts[2]);
            return k != null;
        }
        catch { return false; }
    }

    private static string CleanPublisher(string pub) =>
        System.Text.RegularExpressions.Regex.Replace(pub, @"[,\.]?\s*(Inc|LLC|Ltd|GmbH|Corporation|Corp|Co|S\.A|AG|BV|Limited)\.?$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

    /// <summary>"Foo App 2.1.0 (x64)" → "Foo App 2.1.0 (x64)", "Foo App", "FooApp".</summary>
    public static List<string> NameVariants(string name)
    {
        var list = new List<string> { name.Trim() };
        var stripped = System.Text.RegularExpressions.Regex.Replace(name, @"\s*(\(.*?\)|v?\d+(\.\d+)+.*|x64|x86|64-bit|32-bit)\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        stripped = System.Text.RegularExpressions.Regex.Replace(stripped, @"\s*(\(.*?\)|x64|x86|64-bit|32-bit)\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        if (stripped.Length >= 3) { list.Add(stripped); list.Add(stripped.Replace(" ", "")); }
        return list.Where(n => n.Length >= 3 && n.IndexOfAny(Path.GetInvalidFileNameChars()) < 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Never offer a drive root, a system root folder, a user profile or a generic folder.</summary>
    private static bool IsTooBroad(string dir, string[] roots)
    {
        var full = Path.GetFullPath(dir).TrimEnd('\\');
        if (full.Length <= 3) return true;
        string[] never =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Common Files"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Common Files"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps"),
            AppSettings.Folder,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        };
        if (roots.Concat(never).Any(r => r.Length > 0 && string.Equals(r.TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase))) return true;
        if (full.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Moves a whole folder to the Recycle Bin (recoverable).</summary>
    public static string RecycleFolder(string path)
    {
        try
        {
            if (IsTooBroad(path, Array.Empty<string>())) return "Refused (too broad): " + path;
            if (NoBin(path) is { Length: > 0 } skip) return skip;
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            ActivityLog.Add("Uninstaller", "Leftover folder moved to Recycle Bin: " + path);
            return "";
        }
        catch (Exception ex) { return $"{path}: {ex.Message}"; }
    }

    public static void OpenFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); } catch { }
    }

    // ---------- shared: safe file walk ----------

    private static readonly string[] SkipDirs = { "$Recycle.Bin", "System Volume Information", "$WinREAgent", "Config.Msi", "Recovery" };

    /// <summary>Walks a folder, never following links and skipping Windows' own folders and system files.</summary>
    private static IEnumerable<FileInfo> Walk(string root, CancellationToken ct, Action? checkpoint=null)
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if(root==DiskScans.All){
            foreach(var drive in DiskScans.Drives(true))
                foreach(var item in Walk(drive,ct,checkpoint))yield return item;
            yield break;
        }
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(root));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            checkpoint?.Invoke();
            var dir = stack.Pop();
            FileSystemInfo[] items;
            try { items = dir.GetFileSystemInfos(); } catch { continue; }
            foreach (var it in items)
            {
                checkpoint?.Invoke();
                if ((it.Attributes & (FileAttributes.Offline | (FileAttributes)0x00400000))!=0 || it.Attributes.HasFlag(FileAttributes.ReparsePoint) || it.Attributes.HasFlag(FileAttributes.System)) continue;
                if (it is DirectoryInfo d)
                {
                    if (SkipDirs.Contains(d.Name, StringComparer.OrdinalIgnoreCase) || d.FullName.Equals(win, StringComparison.OrdinalIgnoreCase)) continue;
                    stack.Push(d);
                }
                else if (it is FileInfo f) yield return f;
            }
        }
    }

    // ---------- large files ----------

    /// <summary>The number of files the background scans pass as their usual cap (DiskScans asks for the top 200).</summary>
    public const int DefaultCap = 200;
    /// <summary>Safety ceiling for "Show: all" so a whole-drive scan can't use unbounded memory.</summary>
    public const int AllCap = 200_000;
    /// <summary>The "Show" choice on the Large files tab (200, 1,000 or 0 = all). Replaces the usual cap of 200.</summary>
    public static volatile int LargeFileCap = DefaultCap;
    private static volatile int _seenLarge, _seenDup;
    /// <summary>How many files the last large-file or duplicate scan looked at (for "Scanned N files").</summary>
    public static int LastScanned(bool dup) => dup ? _seenDup : _seenLarge;

    public static List<FoundFile> FindLargeFiles(string root, long minBytes, int max, IProgress<string>? progress, CancellationToken ct, Action? checkpoint=null)
    {
        if (max == DefaultCap) max = LargeFileCap;
        if (max <= 0) max = AllCap;
        var heap = new PriorityQueue<(string Path, DateTime Modified), long>(); // smallest on top
        int seen = 0, kept = 0;
        foreach (var f in Walk(root, ct,checkpoint))
        {
            long len;
            try { len = f.Length; } catch { continue; }
            if (++seen % 5000 == 0) progress?.Report($"Looked at {seen:N0} files · {kept:N0} match so far…");
            if (len < minBytes) continue;
            kept++;
            if (heap.Count >= max && heap.TryPeek(out _, out var smallest) && len <= smallest) continue;
            DateTime m; try { m = f.LastWriteTime; } catch { m = default; }
            heap.Enqueue((f.FullName, m), len);
            if (heap.Count > max) heap.Dequeue();
        }
        _seenLarge = seen;
        var list = new List<FoundFile>(heap.Count);
        while (heap.TryDequeue(out var f, out var len)) list.Add(new FoundFile { Path = f.Path, Size = len, Modified = f.Modified });
        list.Reverse();
        return list;
    }

    // ---------- duplicates ----------

    public static List<FoundFile> FindDuplicates(string root, long minBytes, IProgress<string>? progress, CancellationToken ct, Action? checkpoint=null)
    {
        var bySize = new Dictionary<long, List<string>>();
        int seen = 0;
        foreach (var f in Walk(root, ct,checkpoint))
        {
            long len;
            try { len = f.Length; } catch { continue; }
            if (++seen % 5000 == 0) progress?.Report($"Looked at {seen:N0} files…");
            if (len < Math.Max(1, minBytes)) continue; // empty files are never "duplicates" worth reviewing
            (bySize.TryGetValue(len, out var l) ? l : bySize[len] = new()).Add(f.FullName);
        }
        _seenDup = seen;
        var result = new List<FoundFile>();
        int group = 0, checkedSets = 0;
        var candidates = bySize.Where(kv => kv.Value.Count > 1).OrderByDescending(kv => kv.Key).ToList();
        foreach (var (size, paths) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            checkpoint?.Invoke();
            if(++checkedSets%25==1)progress?.Report($"Comparing contents… {checkedSets:N0} of {candidates.Count:N0} size matches");
            // quick: first 64 KB, then full hash only for files that still match
            foreach (var quick in paths.GroupBy(p => Hash(p, 64 * 1024,ct,checkpoint)).Where(g => g.Key != null && g.Count() > 1))
            {
                var full = quick.GroupBy(p => size <= 64 * 1024 ? quick.Key : Hash(p, long.MaxValue,ct,checkpoint)).Where(g => g.Key != null && g.Count() > 1);
                foreach (var same in full)
                {
                    group++;
                    foreach (var p in same.OrderBy(p => p.Length).ThenBy(p => p))
                    {
                        checkpoint?.Invoke();
                        DateTime m = default;
                        try { m = File.GetLastWriteTime(p); } catch { }
                        result.Add(new FoundFile { Path = p, Size = size, Modified = m, Group = group, Fingerprint = same.Key });
                    }
                }
            }
        }
        return result;
    }

    internal static string Recheck(FoundFile f, IEnumerable<FoundFile> keep){
        try{
            var info=new FileInfo(f.Path);
            if(f.IsComponent||!info.Exists||info.Length!=f.Size||info.LastWriteTime!=f.Modified||info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return "Protected, moved or changed: "+f.Name;
            if(f.Group>0 && (f.Fingerprint==null||Hash(f.Path,long.MaxValue)!=f.Fingerprint||
                !keep.Any(k=>k.Group==f.Group&&!k.Path.Equals(f.Path,StringComparison.OrdinalIgnoreCase)&&Hash(k.Path,long.MaxValue)==f.Fingerprint)))
                return "No verified matching copy: "+f.Name;
            return "";
        }catch{return "Unable to verify "+f.Name;}
    }
    private static string? Hash(string path, long maxBytes,CancellationToken ct=default,Action? checkpoint=null)
    {
        try
        {
            checkpoint?.Invoke();
            var sharing=checkpoint==null?FileShare.ReadWrite:FileShare.ReadWrite|FileShare.Delete;
            FileStream Open() => new(path, FileMode.Open, FileAccess.Read, sharing, 1 << 16);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 16];
            long left = maxBytes;
            var fs = Open();
            try
            {
                while (left > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    if (checkpoint != null)
                    {
                        // A checkpoint may wait indefinitely. Keep the hash state, not the file handle.
                        long position = fs.Position;
                        long length = fs.Length;
                        var lastWriteUtc = File.GetLastWriteTimeUtc(fs.SafeFileHandle);
                        fs.Dispose();
                        checkpoint();
                        ct.ThrowIfCancellationRequested();
                        fs = Open();
                        if (fs.Length != length || File.GetLastWriteTimeUtc(fs.SafeFileHandle) != lastWriteUtc)
                            return null;
                        fs.Seek(position, SeekOrigin.Begin);
                    }
                    int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                    if (n == 0) break;
                    sha.AppendData(buf, 0, n);
                    left -= n;
                }
            }
            finally { fs.Dispose(); }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch(OperationCanceledException){throw;}
        catch { return null; }
    }

    /// <summary>Moves a file to the Recycle Bin (recoverable).</summary>
    public static string Recycle(string path)
    {
        try
        {
            if (PrivacyService.IsProtected(path)) return "Skipped (Windows or program folder): " + path;
            if (NoBin(path) is { Length: > 0 } skip) return skip;
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            ActivityLog.Add("Disk tools", "Moved to Recycle Bin: " + path);
            return "";
        }
        catch (Exception ex) { return $"{Path.GetFileName(path)}: {ex.Message}"; }
    }

    public static void ShowInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); } catch { }
    }

    // ---------- drive optimisation (Windows' own defrag.exe: TRIM on SSDs, defrag on hard disks) ----------

    public static async Task<List<DriveRow>> GetDrivesAsync()
    {
        var media = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        const string ps = "foreach($p in Get-Partition){ if($p.DriveLetter){ $d = Get-PhysicalDisk | Where-Object DeviceId -eq ([string]$p.DiskNumber) | Select-Object -First 1; \"$($p.DriveLetter)|$($d.MediaType)\" } }";
        var enc = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(ps));
        var r = await ProcessRunner.RunAsync("powershell", $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {enc}", 60_000);
        foreach (var line in r.Output.Split('\n'))
        {
            var parts = line.Trim().Split('|');
            if (parts.Length == 2 && parts[0].Length == 1) media[parts[0]] = parts[1] switch { "SSD" => "SSD", "HDD" => "Hard disk", _ => "Unknown type" };
        }
        var list = new List<DriveRow>();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var letter = d.Name[..1];
            list.Add(new DriveRow(letter + ":", d.VolumeLabel, media.GetValueOrDefault(letter, "Unknown type"), d.TotalSize, d.TotalFreeSpace));
        }
        return list;
    }

    /// <summary>Same as Windows "Optimize Drives": TRIM for SSDs, defragment for hard disks.</summary>
    public static async Task<string> OptimizeAsync(DriveRow d)
    {
        ActivityLog.Add("Disk tools", $"Optimizing {d.Letter} ({d.Media})");
        var r = await ProcessRunner.RunAsync("defrag", $"{d.Letter} /O /U /V", 4 * 60 * 60 * 1000);
        var tail = string.Join("\n", r.Output.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(8));
        return r.ExitCode == 0 ? $"{d.Letter} optimized.\n{tail}" : $"Windows reported a problem optimizing {d.Letter} (code {r.ExitCode}):\n{tail}";
    }

    // ---------- timed shutdown ----------

    public static DateTime? ScheduledAt { get; private set; }
    public static string ScheduledAction { get; private set; } = "";

    public static async Task<string> ScheduleAsync(bool restart, int minutes)
    {
        await ProcessRunner.RunAsync("shutdown", "/a"); // replace any earlier one
        var r = await ProcessRunner.RunAsync("shutdown", $"{(restart ? "/r" : "/s")} /t {minutes * 60} /c \"FusionDeck timer\"");
        if (r.ExitCode != 0) return "Windows refused: " + r.Output.Trim();
        ScheduledAt = DateTime.Now.AddMinutes(minutes);
        ScheduledAction = restart ? "Restart" : "Shut down";
        ActivityLog.Add("Tools", $"{ScheduledAction} scheduled for {ScheduledAt:t}");
        return $"{ScheduledAction} at {ScheduledAt:t}. Save your work before then. Cancel any time here.";
    }

    public static async Task<string> CancelScheduleAsync()
    {
        var r = await ProcessRunner.RunAsync("shutdown", "/a");
        bool had = ScheduledAt != null;
        ScheduledAt = null;
        if (had) ActivityLog.Add("Tools", "Scheduled shutdown cancelled");
        return r.ExitCode == 0 ? "Cancelled." : had ? "Nothing was scheduled any more." : "Nothing is scheduled.";
    }
}
