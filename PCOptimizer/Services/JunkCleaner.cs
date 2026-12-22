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

    /// <summary>The files found by the last scan with preview (largest first); null when the category was scanned for totals only.</summary>
    public List<ScanEntry>? Preview { get; private set; }
    private bool _selected = true;
    private int _chosenCount; private long _chosenBytes; private bool _bulk;
    private DateTime _oldest; private long _previewBytes;

    /// <summary>
    /// True when anything in this category is chosen for cleaning. Setting it chooses (or leaves out) every file.
    /// With a file list, the per-file choice lives on each <see cref="ScanEntry.IsChosen"/>.
    /// </summary>
    public bool IsSelected
    {
        get => HasFiles ? _chosenCount > 0 : _selected;
        set
        {
            _selected = value;
            if (Preview != null) { _bulk = true; try { foreach (var e in Preview) e.IsChosen = value; } finally { _bulk = false; } }
            ChoiceChanged();
        }
    }
    private bool HasFiles => Preview is { Count: > 0 };
    /// <summary>All files chosen (true), none (false) or some (null) – drives the three-state tick.</summary>
    public bool? Tick => !HasFiles ? _selected : _chosenCount == 0 ? false : _chosenCount == Preview!.Count ? true : null;
    /// <summary>Only some of the files are chosen.</summary>
    public bool IsPartial => Tick == null;
    public int ChosenCount => HasFiles ? _chosenCount : _selected ? FileCount : 0;
    public long ChosenBytes => HasFiles ? _chosenBytes : _selected ? SizeBytes : 0;
    /// <summary>"312 of 2,077 chosen" (or all / none), for the open category and its row.</summary>
    public string ChosenText => !HasFiles ? "" : _chosenCount == 0 ? "None chosen – tick files to include them"
        : _chosenCount == Preview!.Count ? $"All {_chosenCount:N0} chosen · {Format.Bytes(_chosenBytes)}"
        : $"{_chosenCount:N0} of {Preview.Count:N0} chosen · {Format.Bytes(_chosenBytes)}";
    /// <summary>"2,077 files · 362 MB · oldest 14 days ago".</summary>
    public string FilesSummary => IsRecycleBin ? "Windows reports totals only for the Recycle Bin. Emptying it removes all current items."
        : !HasFiles ? "Nothing to clean here right now."
        : $"{Preview!.Count:N0} files · {Format.Bytes(_previewBytes)} · oldest {JunkNames.Ago(_oldest)}";

    /// <summary>Puts a fresh file list in place. A file keeps its earlier choice (by path); new files follow the category tick.</summary>
    internal void SetPreview(List<ScanEntry>? files, IReadOnlyDictionary<string, bool>? earlier = null)
    {
        // the old rows no longer count towards this category, even if a stale row is still toggled
        if (Preview != null) foreach (var o in Preview) if (ReferenceEquals(o.Owner, this)) o.Owner = null;
        _chosenCount = 0; _chosenBytes = 0; _oldest = DateTime.MaxValue; _previewBytes = 0;
        // a file that was not there before is chosen only when everything was chosen before (never after a partial choice)
        bool fresh = earlier is { Count: > 0 } ? earlier.Values.All(v => v) : _selected;
        if (files != null)
        {
            _bulk = true;
            try
            {
                foreach (var e in files)
                {
                    e.Owner = this;
                    e.IsChosen = earlier != null && earlier.TryGetValue(e.Path, out var was) ? was : fresh;
                    if (e.Modified < _oldest) _oldest = e.Modified;
                    _previewBytes += e.Bytes;
                }
            }
            finally { _bulk = false; }
        }
        Preview = files;
        if (files is { Count: > 0 } && earlier != null) _selected = _chosenCount > 0;
        ChoiceChanged(); OnChanged(nameof(Preview)); OnChanged(nameof(FilesSummary));
    }

    /// <summary>The choice of every file in the list, by path (to carry it over a new scan).</summary>
    internal Dictionary<string, bool>? Choices() =>
        Preview?.DistinctBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(e => e.Path, e => e.IsChosen, StringComparer.OrdinalIgnoreCase);

    internal void EntryToggled(ScanEntry e, bool chosen)
    {
        if (chosen) { _chosenCount++; _chosenBytes += e.Bytes; } else { _chosenCount--; _chosenBytes -= e.Bytes; }
        if (!_bulk) ChoiceChanged();
    }

    private void ChoiceChanged()
    {
        OnChanged(nameof(IsSelected)); OnChanged(nameof(Tick)); OnChanged(nameof(IsPartial));
        OnChanged(nameof(ChosenCount)); OnChanged(nameof(ChosenBytes)); OnChanged(nameof(ChosenText));
    }

    private long _size; private int _count;
    private bool _scanned;
    public long SizeBytes { get => _size; set { _size = value; _scanned = true; OnChanged(nameof(SizeBytes)); OnChanged(nameof(SizeText)); OnChanged(nameof(BadgeSize)); } }
    public int FileCount { get => _count; set { _count = value; _scanned = true; OnChanged(nameof(FileCount)); OnChanged(nameof(SizeText)); OnChanged(nameof(BadgeSize)); } }
    public string BadgeSize => !_scanned ? "Pending" : Format.Bytes(SizeBytes);
    public string SizeText => !_scanned ? "not scanned yet"
        : SizeBytes == 0 && FileCount == 0 ? "empty"
        : IsRecycleBin ? Format.Bytes(SizeBytes) : $"{Format.Bytes(SizeBytes)}  ({FileCount:N0} files)";

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged(string p) => PropertyChanged?.Invoke(this, new(p));
}

/// <summary>What a cleanup did. <paramref name="Skipped"/> lists files that were left in place and why ("path|reason").</summary>
public record CleanResult(long BytesFreed, int FilesDeleted, int FilesSkipped, IReadOnlyList<string>? Skipped = null);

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

    /// <summary>What a scan found; built on a worker, put in place with <see cref="Apply"/> on the thread that owns the category.</summary>
    internal sealed record Collected(List<ScanEntry>? Files, long Size, int Count, bool Known = true);

    public static void Scan(JunkCategory c) => Scan(c,false);
    internal static void Scan(JunkCategory c,bool preview,IReadOnlyDictionary<string,bool>? earlier=null) => Apply(c, Collect(c, preview), earlier);

    /// <summary>Walks the category's folders (slow – run on a worker). Does not touch the category.</summary>
    internal static Collected Collect(JunkCategory c, bool preview)
    {
        if (c.IsRecycleBin)
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            return SHQueryRecycleBin(null, ref info) == 0 ? new(null, info.i64Size, (int)info.i64NumItems) : new(null, 0, 0, false);
        }
        var list = preview ? new List<ScanEntry>() : null;
        long size = 0; int count = 0;
        foreach (var f in Candidates(c))
        {
            try {
                var length=f.Length;
                list?.Add(new ScanEntry(f.FullName,length,f.LastWriteTimeUtc));
                size += length; count++;
            } catch { }
        }
        list?.Sort((a,b)=>b.Bytes.CompareTo(a.Bytes));
        return new(list, size, count);
    }

    /// <summary>Puts a scan result in place (call on the UI thread when the category is shown on screen).</summary>
    internal static void Apply(JunkCategory c, Collected data, IReadOnlyDictionary<string,bool>? earlier=null)
    {
        c.SetPreview(data.Files, earlier);
        if (data.Known) { c.SizeBytes = data.Size; c.FileCount = data.Count; }
    }

    public static CleanResult Clean(JunkCategory c) => Clean(c, null);

    /// <summary>Cleans and rescans; the rescan is applied right here (for categories that are not on screen).</summary>
    internal static CleanResult Clean(JunkCategory c, IReadOnlyList<ScanEntry>? only)
    {
        var earlier = c.Choices();
        var (result, after) = CleanCore(c, only);
        Apply(c, after, earlier);
        return result;
    }

    /// <summary>
    /// Cleans a category. With a reviewed file list (a scan with preview) only listed, unchanged files are deleted:
    /// <paramref name="only"/> when given (the files the user chose), otherwise the whole list.
    /// Without a list every current candidate goes (the quick-clean paths).
    /// </summary>
    /// <summary>
    /// The work of a cleanup (run on a worker): deletes, then collects the rescan without putting it in place.
    /// <paramref name="only"/>: the files to delete; null means the whole reviewed list (or, with no list, every current candidate).
    /// </summary>
    internal static (CleanResult Result, Collected After) CleanCore(JunkCategory c, IReadOnlyList<ScanEntry>? only)
    {
        if (c.IsRecycleBin)
        {
            long before = c.SizeBytes; int items = c.FileCount;
            if (SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND)!=0)
                return (new CleanResult(0,0,items,["Recycle Bin|Windows did not empty it"]), Collect(c,false));
            var now = Collect(c,false);
            return (new CleanResult(Math.Max(0, before - now.Size), items, 0), now);
        }

        if (c.Preview == null)
        {
            long freed0 = 0; int deleted0 = 0, skipped0 = 0;
            foreach (var f in Candidates(c).ToList())
            {
                try
                {
                    long len = f.Length;
                    if (f.IsReadOnly) f.IsReadOnly = false;
                    f.Delete();
                    freed0 += len; deleted0++;
                }
                catch { skipped0++; } // locked / in use: leave it, exactly like Disk Cleanup does
            }
            foreach (var folder in c.Folders.SelectMany(ExpandFolder)) RemoveEmptySubfolders(folder);
            return (new CleanResult(freed0, deleted0, skipped0), Collect(c,false));
        }

        // reviewed list: delete exactly the listed files, each checked again against the category's own folders
        var targets = (only ?? c.Preview).DistinctBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var allowed = new Allowed(c);
        long freed = 0; int deleted = 0, skipped = 0;
        var notes = new List<string>();
        void Skip(string path, string why) { skipped++; if (notes.Count < 500) notes.Add(path + "|" + why); }
        foreach (var e in targets)
        {
            try
            {
                if (allowed.Check(e.Path) is { } why) { Skip(e.Path, why); continue; }
                var f = new FileInfo(e.Path);
                if (!f.Exists) continue; // already gone – nothing to free, nothing to report
                if ((f.Attributes & FileAttributes.ReparsePoint) != 0) { Skip(e.Path, "a link to somewhere else – never followed"); continue; }
                bool listed = allowed.IsListedFile(e.Path); // single files (privacy eraser) skip the folder rules, as when scanning
                if (!listed && !FileSystemName.MatchesSimpleExpression(c.FilePattern, f.Name, true)) { Skip(e.Path, "not a file this category cleans"); continue; }
                if (!listed && c.MinAge > TimeSpan.Zero && f.LastWriteTimeUtc >= DateTime.UtcNow - c.MinAge) { Skip(e.Path, "too new – may still be in use"); continue; }
                long len = f.Length;
                if (len != e.Bytes || f.LastWriteTimeUtc != e.Modified) { Skip(e.Path, "changed since the scan"); continue; }
                if (f.IsReadOnly) f.IsReadOnly = false;
                f.Delete();
                freed += len; deleted++;
            }
            catch (IOException) { Skip(e.Path, "in use by another app"); }
            catch (UnauthorizedAccessException) { Skip(e.Path, "Windows did not allow it (in use or protected)"); }
            catch (Exception ex) { Skip(e.Path, ex.Message); }
        }
        return (new CleanResult(freed, deleted, skipped, notes), Collect(c, true));
    }

    /// <summary>
    /// The folders (and single files) a category may touch right now. A path is allowed only when it sits inside
    /// one of them, and no folder on the way down – nor the file – is a junction or symbolic link.
    /// </summary>
    private sealed class Allowed
    {
        private readonly List<(string Root, string Anchor)> _roots = new();
        private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);

        public Allowed(JunkCategory c)
        {
            foreach (var pattern in c.Folders)
            {
                var full = Env(pattern).TrimEnd(Path.DirectorySeparatorChar);
                int star = full.IndexOf('*');
                // the fixed part above a "*" segment (e.g. ...\User Data for ...\User Data\*\Cache)
                string anchor = star < 0 ? full : full[..full.LastIndexOf(Path.DirectorySeparatorChar, star)];
                foreach (var root in ExpandFolder(pattern))
                {
                    string r;
                    try { r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar); } catch { continue; }
                    if (r.Length > 3 && Path.GetPathRoot(r) is { } drive && !r.Equals(drive.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                        _roots.Add((r, anchor));
                }
            }
            foreach (var pattern in c.Files)
            {
                var full = Env(pattern);
                var dir = Path.GetDirectoryName(full); var name = Path.GetFileName(full);
                if (dir == null) continue;
                foreach (var d in ExpandFolder(dir)) _files.Add(Path.Combine(d, name));
            }
        }

        public bool IsListedFile(string path) => _files.Contains(path);

        /// <summary>Null when the path may be deleted, otherwise the reason it may not.</summary>
        public string? Check(string path)
        {
            string full;
            try { full = Path.GetFullPath(path); } catch { return "not a valid path"; }
            if (!full.Equals(path, StringComparison.OrdinalIgnoreCase)) return "path changed since the scan";
            if (_files.Contains(full))
                return LinkOnTheWay(Path.GetDirectoryName(full), Path.GetDirectoryName(full)) ? "a folder on the way is a link – never followed" : null;
            foreach (var (root, anchor) in _roots)
            {
                if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                // every folder from the file up to the category folder (and up to the fixed part above a "*") must be a real folder
                bool wildcard = !root.Equals(anchor, StringComparison.OrdinalIgnoreCase);
                if (LinkOnTheWay(Path.GetDirectoryName(full), wildcard ? anchor : root, includeStop: !wildcard)) return "a folder on the way is a link – never followed";
                return null;
            }
            return "no longer inside this category's folders";
        }

        private static bool LinkOnTheWay(string? dir, string? stop, bool includeStop = true)
        {
            for (var d = dir; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            {
                bool atStop = stop != null && d.TrimEnd(Path.DirectorySeparatorChar).Equals(stop.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
                if (atStop && !includeStop) return false;
                try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) return true; } catch { return true; }
                if (atStop || stop == null) return false;
            }
            return false;
        }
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
