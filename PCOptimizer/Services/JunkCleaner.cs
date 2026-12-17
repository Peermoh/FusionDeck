using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>A group of junk files that can be scanned and cleaned together.</summary>
public class JunkCategory : System.ComponentModel.INotifyPropertyChanged
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    /// <summary>Folders whose contents are junk. Wildcards (*) allowed in one path segment, e.g. browser profiles.</summary>
    public List<string> Folders { get; init; } = new();
    /// <summary>Only files matching this pattern are taken (default all).</summary>
    public string FilePattern { get; init; } = "*";
    /// <summary>Files newer than this are left alone (in-use protection).</summary>
    public TimeSpan MinAge { get; init; } = TimeSpan.Zero;
    public bool IsRecycleBin { get; init; }
    /// <summary>Single files (one "*" path segment allowed, e.g. browser profiles) – used by the privacy eraser.</summary>
    public List<string> Files { get; init; } = new();
    /// <summary>Apps that must be closed first (process names without .exe), e.g. a browser holding its history open.</summary>
    public string[] MustClose { get; init; } = Array.Empty<string>();
    /// <summary>Shown as the group header (e.g. "Browsers").</summary>
    public string Group { get; init; } = "";

    public List<ScanEntry>? Preview { get; internal set; }
    private bool _selected = true;
    public bool IsSelected { get => _selected; set { _selected = value; OnChanged(nameof(IsSelected)); } }

    private long _size; private int _count;
    public long SizeBytes { get => _size; set { _size = value; OnChanged(nameof(SizeBytes)); OnChanged(nameof(SizeText)); } }
    public int FileCount { get => _count; set { _count = value; OnChanged(nameof(FileCount)); OnChanged(nameof(SizeText)); } }
    public string SizeText => IsRecycleBin ? Format.Bytes(SizeBytes) : $"{Format.Bytes(SizeBytes)}  ({FileCount:N0} files)";

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged(string p) => PropertyChanged?.Invoke(this, new(p));
}

public record CleanResult(long BytesFreed, int FilesDeleted, int FilesSkipped);

public static class JunkCleaner
{
    private static string Env(string v) => Environment.ExpandEnvironmentVariables(v);

    public static List<JunkCategory> BuildCategories()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        List<string> Chromium(string userDataRoot) => new()
        {
            Path.Combine(userDataRoot, "*", "Cache"),
            Path.Combine(userDataRoot, "*", "Code Cache"),
            Path.Combine(userDataRoot, "*", "GPUCache"),
            Path.Combine(userDataRoot, "*", "Service Worker", "CacheStorage"),
            Path.Combine(userDataRoot, "ShaderCache"),
            Path.Combine(userDataRoot, "GrShaderCache"),
        };

        return new()
        {
            new() { Name = "User temporary files", Description = "Leftovers from apps and installers in your Temp folder",
                    Folders = { Path.GetTempPath() }, MinAge = TimeSpan.FromHours(24) },
            new() { Name = "Windows temporary files", Description = @"System Temp folder (C:\Windows\Temp)",
                    Folders = { Path.Combine(win, "Temp") }, MinAge = TimeSpan.FromHours(24) },
            new() { Name = "Windows Update cache", Description = "Already-installed update downloads",
                    Folders = { Path.Combine(win, @"SoftwareDistribution\Download") }, MinAge = TimeSpan.FromDays(1) },
            new() { Name = "Delivery Optimization cache", Description = "Update files shared with other PCs",
                    Folders = { Path.Combine(win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache") } },
            new() { Name = "Error reports", Description = "Windows Error Reporting archives and queue",
                    Folders = { Path.Combine(progData, @"Microsoft\Windows\WER\ReportArchive"),
                                Path.Combine(progData, @"Microsoft\Windows\WER\ReportQueue"),
                                Path.Combine(local, @"Microsoft\Windows\WER") } },
            new() { Name = "Crash dumps", Description = "Memory dumps written when apps or Windows crash",
                    Folders = { Path.Combine(local, "CrashDumps"), Path.Combine(win, "Minidump"), Path.Combine(win, "LiveKernelReports") },
                    FilePattern = "*.*dmp" },
            new() { Name = "Thumbnail cache", Description = "Explorer re-creates thumbnails on demand",
                    Folders = { Path.Combine(local, @"Microsoft\Windows\Explorer") }, FilePattern = "thumbcache_*.db" },
            new() { Name = "DirectX / GPU shader cache", Description = "Rebuilt automatically by games and drivers",
                    Folders = { Path.Combine(local, "D3DSCache"), Path.Combine(local, @"NVIDIA\DXCache"),
                                Path.Combine(local, @"NVIDIA\GLCache"), Path.Combine(local, @"AMD\DxCache"), Path.Combine(local, @"AMD\GLCache") } },
            new() { Name = "Google Chrome cache", Description = "Cache only: history, passwords and cookies are kept",
                    Folders = Chromium(Path.Combine(local, @"Google\Chrome\User Data")) },
            new() { Name = "Microsoft Edge cache", Description = "Cache only: history, passwords and cookies are kept",
                    Folders = Chromium(Path.Combine(local, @"Microsoft\Edge\User Data")) },
            new() { Name = "Brave cache", Description = "Cache only: history, passwords and cookies are kept",
                    Folders = Chromium(Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data")) },
            new() { Name = "Firefox cache", Description = "Cache only: history, passwords and cookies are kept",
                    Folders = { Path.Combine(local, @"Mozilla\Firefox\Profiles\*\cache2") } },
            new() { Name = "Old Windows logs", Description = "Setup and servicing logs older than 7 days",
                    Folders = { Path.Combine(win, @"Logs\CBS"), Path.Combine(win, @"Logs\DISM"), Path.Combine(win, @"Logs\MoSetup") },
                    MinAge = TimeSpan.FromDays(7) },
            new() { Name = "Recycle Bin", Description = "Files you already deleted", IsRecycleBin = true, IsSelected = false },
        };
    }

    // ---------- folder expansion & safe enumeration ----------

    /// <summary>Expands a single "*" path segment (e.g. browser profile folders).</summary>
    private static IEnumerable<string> ExpandFolder(string pattern)
    {
        pattern = Env(pattern);
        int star = pattern.IndexOf('*');
        if (star < 0) { if (Directory.Exists(pattern)) yield return pattern; yield break; }

        string parent = pattern[..pattern.LastIndexOf(Path.DirectorySeparatorChar, star)];
        string rest = pattern[(pattern.IndexOf(Path.DirectorySeparatorChar, star) is var i and >= 0 ? i + 1 : pattern.Length)..];
        if (!Directory.Exists(parent)) yield break;
        string[] dirs;
        try { dirs = Directory.GetDirectories(parent); } catch { yield break; }
        foreach (var d in dirs)
        {
            var full = rest.Length == 0 ? d : Path.Combine(d, rest);
            foreach (var r in ExpandFolder(full)) yield return r;
        }
    }

    /// <summary>Recursively lists files, never following junctions/symlinks (critical for safety).</summary>
    private static IEnumerable<FileInfo> SafeFiles(string root, string pattern)
    {
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(root));
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            FileSystemInfo[] items;
            try { if ((dir.Attributes & FileAttributes.ReparsePoint)!=0) continue; items = dir.GetFileSystemInfos(); } catch { continue; }
            foreach (var item in items)
            {
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (item is DirectoryInfo sub) stack.Push(sub);
                else if (item is FileInfo f && (pattern == "*" || FileSystemName.MatchesSimpleExpression(pattern, f.Name, true)))
                    yield return f;
            }
        }
    }

    private static IEnumerable<FileInfo> Candidates(JunkCategory c)
    {
        foreach (var pattern in c.Files)
        {
            var full = Env(pattern);
            var dir = Path.GetDirectoryName(full); var name = Path.GetFileName(full);
            if (dir == null) continue;
            foreach (var d in ExpandFolder(dir))
            {
                var f = new FileInfo(Path.Combine(d, name));
                if (f.Exists && !f.Attributes.HasFlag(FileAttributes.ReparsePoint)) yield return f;
            }
        }
        var cutoff = DateTime.Now - c.MinAge;
        foreach (var folder in c.Folders.SelectMany(ExpandFolder).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var f in SafeFiles(folder, c.FilePattern))
                if (c.MinAge == TimeSpan.Zero || f.LastWriteTime < cutoff)
                    yield return f;
    }

    // ---------- Recycle Bin (shell32) ----------

    // Natural alignment = 24 bytes on x64 (shellapi.h only packs this struct on 32-bit Windows).
    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint flags);

    private const uint SHERB_NOCONFIRMATION = 0x1, SHERB_NOPROGRESSUI = 0x2, SHERB_NOSOUND = 0x4;

    // ---------- public API ----------

    /// <summary>Names of the apps in <see cref="JunkCategory.MustClose"/> that are running now.</summary>
    public static List<string> RunningBlockers(JunkCategory c) =>
        c.MustClose.Where(n => System.Diagnostics.Process.GetProcessesByName(n) is { Length: > 0 } ps && ps.All(p => { p.Dispose(); return true; })).ToList();

    public static void Scan(JunkCategory c) => Scan(c,false);
    internal static void Scan(JunkCategory c,bool preview)
    {
        c.Preview=preview && !c.IsRecycleBin ? new() : null;
        if (c.IsRecycleBin)
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(null, ref info) == 0) { c.SizeBytes = info.i64Size; c.FileCount = (int)info.i64NumItems; }
            return;
        }
        long size = 0; int count = 0;
        foreach (var f in Candidates(c))
        {
            try {
                var length=f.Length;
                c.Preview?.Add(new ScanEntry(f.FullName,length,f.LastWriteTimeUtc));
                size += length; count++;
            } catch { }
        }
        c.Preview?.Sort((a,b)=>b.Bytes.CompareTo(a.Bytes));
        c.SizeBytes = size; c.FileCount = count;
    }

    public static CleanResult Clean(JunkCategory c)
    {
        if (c.IsRecycleBin)
        {
            long before = c.SizeBytes; int items = c.FileCount;
            if (SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND)!=0)
                return new CleanResult(0,0,items);
            Scan(c);
            return new CleanResult(Math.Max(0, before - c.SizeBytes), items, 0);
        }

        long freed = 0; int deleted = 0, skipped = 0;
        var reviewed=c.Preview?.DistinctBy(e=>e.Path,StringComparer.OrdinalIgnoreCase).ToDictionary(e=>e.Path,StringComparer.OrdinalIgnoreCase);
        foreach (var f in Candidates(c).ToList())
        {
            try
            {
                long len = f.Length;
                if (reviewed!=null && (!reviewed.TryGetValue(f.FullName,out var item) || item.Bytes!=len || item.Modified!=f.LastWriteTimeUtc)) { skipped++; continue; }
                if (f.IsReadOnly) f.IsReadOnly = false;
                f.Delete();
                freed += len; deleted++;
            }
            catch { skipped++; } // locked / in use: leave it, exactly like Disk Cleanup does
        }
        if (reviewed==null) foreach (var folder in c.Folders.SelectMany(ExpandFolder)) RemoveEmptySubfolders(folder);
        Scan(c,reviewed!=null);
        return new CleanResult(freed, deleted, skipped);
    }

    /// <summary>Deletes empty sub-folders but never the root folder itself.</summary>
    private static void RemoveEmptySubfolders(string root)
    {
        string[] subs;
        try { subs = Directory.GetDirectories(root); } catch { return; }
        foreach (var sub in subs)
        {
            try
            {
                if (new DirectoryInfo(sub).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                RemoveEmptySubfolders(sub);
                if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub);
            }
            catch { }
        }
    }
}
