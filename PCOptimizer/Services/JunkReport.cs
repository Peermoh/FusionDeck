using PCOptimizer.Helpers;
namespace PCOptimizer.Services;

/// <summary>
/// One file found by a junk scan. Whether it is chosen for cleaning is kept here (not in the list row), so the
/// choice survives scrolling through a virtualised list of 10,000+ files.
/// </summary>
public sealed class ScanEntry : System.ComponentModel.INotifyPropertyChanged
{
    public ScanEntry(string path, long bytes, DateTime modified) { Path = path; Bytes = bytes; Modified = modified; }
    public string Path { get; }
    public long Bytes { get; }
    /// <summary>Last change, UTC.</summary>
    public DateTime Modified { get; }
    public string Size => Format.Bytes(Bytes);
    public string Name => System.IO.Path.GetFileName(Path) is { Length: > 0 } n ? n : Path;

    /// <summary>The category the file was found in (set by the scan).</summary>
    internal JunkCategory? Owner { get; set; }

    private bool _chosen;
    /// <summary>Chosen for cleaning.</summary>
    public bool IsChosen
    {
        get => _chosen;
        set
        {
            if (_chosen == value) return;
            _chosen = value;
            Owner?.EntryToggled(this, value);
            PropertyChanged?.Invoke(this, new(nameof(IsChosen)));
        }
    }

    private JunkNames.Label? _label;
    private JunkNames.Label L => _label ??= JunkNames.Describe(this);
    /// <summary>"Cache file" for unnamed cache data, otherwise the file name.</summary>
    public string Title => L.Title;
    /// <summary>Whose file it is: "Chrome · Default profile · Code cache", "Temp folder" …</summary>
    public string Owning => L.Owner;
    /// <summary>The folder with the category folder named and hash-like folder names folded into "…".</summary>
    public string Folder => L.Folder;
    /// <summary>File type for the pill: "LOG", "TMP", "DATA" (cache data with no type) …</summary>
    public string Kind => L.Kind;
    public string ChangedText => JunkNames.Changed(Modified);
    public string ChangedExact => Modified.Year < 1990 ? "Unknown" : Modified.ToLocalTime().ToString("f");

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Friendly text for junk files: who owns them, a short folder and a relative "changed" time.</summary>
internal static partial class JunkNames
{
    internal sealed record Label(string Title, string Owner, string Folder, string Kind);

    [System.Text.RegularExpressions.GeneratedRegex(@"^[{(]?[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}[)}]?$|^[0-9a-fA-F][0-9a-fA-F_\-]{11,}$")]
    private static partial System.Text.RegularExpressions.Regex HashLike();
    [System.Text.RegularExpressions.GeneratedRegex(@"^([0-9a-fA-F]{8,}(_[0-9a-zA-Z]+)?|f_[0-9a-fA-F]{6}|data_\d+|index|the-real-index|[{(]?[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}[)}]?)$")]
    private static partial System.Text.RegularExpressions.Regex BlobLike();

    private static readonly Dictionary<string, string> Folders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Cache"] = "Cache", ["Code Cache"] = "Code cache", ["GPUCache"] = "GPU cache", ["CacheStorage"] = "Service worker cache",
        ["ShaderCache"] = "Shader cache", ["GrShaderCache"] = "Graphics shader cache", ["cache2"] = "Cache",
        ["Temp"] = "Temp folder", ["Download"] = "Update downloads", ["ReportArchive"] = "Archived error reports",
        ["ReportQueue"] = "Queued error reports", ["WER"] = "Error reports", ["CrashDumps"] = "App crash dumps",
        ["Minidump"] = "Windows minidumps", ["LiveKernelReports"] = "Kernel reports", ["Explorer"] = "Explorer thumbnails",
        ["D3DSCache"] = "DirectX cache", ["DXCache"] = "DirectX cache", ["GLCache"] = "OpenGL cache", ["DxCache"] = "DirectX cache",
        ["CBS"] = "Servicing logs", ["DISM"] = "DISM logs", ["MoSetup"] = "Setup logs",
    };

    internal static Label Describe(ScanEntry e)
    {
        var c = e.Owner;
        var dir = System.IO.Path.GetDirectoryName(e.Path) ?? "";
        var ext = System.IO.Path.GetExtension(e.Path).TrimStart('.');
        var bare = System.IO.Path.GetFileNameWithoutExtension(e.Path);
        bool blob = BlobLike().IsMatch(e.Name) || ((ext.Length == 0 || ext.Length > 6) && HashLike().IsMatch(bare));
        string kind = ext.Length is > 0 and <= 6 && !HashLike().IsMatch(ext) ? ext.ToUpperInvariant() : blob ? "DATA" : "FILE";
        if (c == null) return new(e.Name, "", Collapse(dir.Split('\\', StringSplitOptions.RemoveEmptyEntries), 3), kind);

        // which of the category's folders holds the file (a "*" segment is a browser profile)
        foreach (var pattern in c.Folders)
        {
            var segs = Environment.ExpandEnvironmentVariables(pattern).TrimEnd('\\').Split('\\');
            var parts = dir.TrimEnd('\\').Split('\\');
            if (parts.Length < segs.Length) continue;
            string? profile = null; bool ok = true;
            for (int i = 0; i < segs.Length && ok; i++)
            {
                if (segs[i] == "*") profile = parts[i];
                else ok = segs[i].Equals(parts[i], StringComparison.OrdinalIgnoreCase);
            }
            if (!ok) continue;
            var last = segs[^1];
            var place = Folders.TryGetValue(last, out var l) ? l : last;
            if (segs.Length > 1 && segs[^2] is "NVIDIA" or "AMD") place = segs[^2] + " " + place;
            if (last.Equals("Temp", StringComparison.OrdinalIgnoreCase) && c.Name.StartsWith("Windows", StringComparison.OrdinalIgnoreCase)) place = "Windows Temp folder";
            var app = App(c);
            var owner = app != null
                ? string.Join(" · ", new[] { app, profile == null ? null : Profile(profile), place }.Where(x => x != null))
                : place;
            var rest = parts[segs.Length..];
            var folder = rest.Length == 0 ? place : place + " › " + Collapse(rest, 3);
            return new(blob ? (Cachey(c) ? "Cache file" : "Temporary file") : e.Name, owner, folder, kind);
        }
        return new(blob ? (Cachey(c) ? "Cache file" : "Temporary file") : e.Name, c.Name, Collapse(dir.Split('\\', StringSplitOptions.RemoveEmptyEntries), 3), kind);
    }

    private static bool Cachey(JunkCategory c) => c.Name.Contains("cache", StringComparison.OrdinalIgnoreCase);

    /// <summary>The browser behind a browser cache category ("Chrome", "Edge" …), else null.</summary>
    private static string? App(JunkCategory c)
    {
        if (!c.Folders.Any(f => f.Contains('*')) && !c.Name.Contains("Chrome") && !c.Name.Contains("Edge") && !c.Name.Contains("Brave") && !c.Name.Contains("Firefox")) return null;
        var n = c.Name.Replace(" cache", "", StringComparison.OrdinalIgnoreCase).Replace("Google ", "").Replace("Microsoft ", "").Trim();
        return n.Length > 0 ? n : null;
    }

    private static string Profile(string seg)
    {
        if (seg.Equals("Default", StringComparison.OrdinalIgnoreCase)) return "Default profile";
        // Firefox: "x1y2z3.default-release" → "default-release profile"
        var dot = seg.IndexOf('.');
        if (dot > 0 && dot < seg.Length - 1) seg = seg[(dot + 1)..];
        return seg.Contains("profile", StringComparison.OrdinalIgnoreCase) ? seg : seg + " profile";
    }

    /// <summary>Keeps meaningful folder names, folds runs of hash-like names into one "…", and keeps the last few parts.</summary>
    private static string Collapse(string[] parts, int keep)
    {
        var outp = new List<string>();
        foreach (var p in parts)
        {
            if (HashLike().IsMatch(p)) { if (outp.Count == 0 || outp[^1] != "…") outp.Add("…"); }
            else outp.Add(p);
        }
        if (outp.Count > keep) outp = ["…", .. outp.Skip(outp.Count - keep).SkipWhile(x => x == "…")];
        return string.Join(" › ", outp);
    }

    /// <summary>"Today 3:12 PM", "Yesterday 9:05 AM", "2 days ago", "3 weeks ago" …</summary>
    internal static string Changed(DateTime utc)
    {
        if (utc.Year < 1990) return "Unknown";
        var t = utc.Kind == DateTimeKind.Local ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
        var today = DateTime.Today;
        if (t.Date == today) return "Today " + t.ToString("t");
        if (t.Date == today.AddDays(-1)) return "Yesterday " + t.ToString("t");
        return Ago(utc);
    }

    /// <summary>"today", "yesterday", "14 days ago", "3 months ago", "over a year ago".</summary>
    internal static string Ago(DateTime utc)
    {
        if (utc.Year < 1990 || utc == DateTime.MaxValue) return "unknown";
        var t = utc.Kind == DateTimeKind.Local ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
        var days = (DateTime.Today - t.Date).TotalDays;
        return days switch
        {
            < 0 => "in the future (clock change)",
            < 1 => "today",
            < 2 => "yesterday",
            < 14 => $"{(int)days} days ago",
            < 60 => $"{(int)(days / 7)} weeks ago",
            < 365 => $"{(int)(days / 30)} months ago",
            < 730 => "over a year ago",
            _ => $"{(int)(days / 365)} years ago",
        };
    }
}

// UI-thread coordinator. Only the file walk runs on a worker. No paths are persisted.
public static class JunkReport
{
    public static List<JunkCategory>? Current {get; private set;}
    public static DateTime Completed {get; private set;}
    public static string Progress {get; private set;}="";
    public static string Error {get; private set;}="";
    public static event Action? Changed;
    private static void Notify()
    {
        var dispatcher=System.Windows.Application.Current?.Dispatcher;
        if (dispatcher==null || dispatcher.HasShutdownStarted)return;
        if (dispatcher.CheckAccess()) Changed?.Invoke();
        else dispatcher.InvokeAsync(()=>Changed?.Invoke());
    }
    private static Task<List<JunkCategory>>? pending;
    public static bool Busy => pending is {IsCompleted:false} || Cleaning;
    public static bool Cleaning {get; private set;}
    public static Task<List<JunkCategory>> Get(bool refresh=false)
    {
        if (pending is {IsCompleted:false}) return pending;
        if (Current!=null && (!refresh || Cleaning)) return Task.FromResult(Current);
        pending=Read();
        return pending;
    }
    private static async Task<List<JunkCategory>> Read()
    {
        await Task.Yield();
        Error="";
        try {
            var next=JunkCleaner.BuildCategories();
            var selected=Current?.Where(c=>c.IsSelected).Select(c=>c.Name).ToHashSet();
            // per-file choices carry over a new scan (by path); new files follow the category tick
            var choices=Current?.DistinctBy(c=>c.Name).ToDictionary(c=>c.Name,c=>c.Choices());
            int i=0;
            foreach(var c in next) {
                Progress=$"Scanning {++i} of {next.Count}  ·  {c.Name}";
                Notify();
                if(selected!=null)c.IsSelected=selected.Contains(c.Name);
                var earlier=choices!=null && choices.TryGetValue(c.Name,out var m) ? m : null;
                var found=await Task.Run(()=>JunkCleaner.Collect(c,true));
                JunkCleaner.Apply(c,found,earlier); // back on the UI thread
            }
            Current=next; Completed=DateTime.Now;
        } catch(Exception ex){Error="Scan incomplete. "+ex.Message;}
        finally {Progress=""; pending=null; Notify();}
        return Current ?? new();
    }
    public static async Task<CleanResult?> Clean(List<JunkCategory> selected)
    {
        if(Busy || Current==null || selected.Any(c=>!Current.Contains(c)))return null;
        Cleaning=true; Error=""; long bytes=0; int removed=0,skipped=0;
        var notes=new List<string>();
        // the files to delete are fixed here, on the UI thread, before any work starts. Only real ticks count: a category with a file list cleans exactly its ticked files (none ticked = nothing);
        // the whole category goes only when there is no file list at all (e.g. the Recycle Bin)
        var plan=selected.Select(c=>(c,only:c.Preview is {Count:>0} p ? p.Where(e=>e.IsChosen).ToList() : null,earlier:c.Choices())).ToList();
        try {
            foreach(var (c,only,earlier) in plan) {
                if(only is {Count:0})continue;
                Progress="Cleaning "+c.Name; Notify();
                var (r,after)=await Task.Run(()=>JunkCleaner.CleanCore(c,only));
                JunkCleaner.Apply(c,after,earlier); // back on the UI thread
                bytes+=r.BytesFreed;removed+=r.FilesDeleted;skipped+=r.FilesSkipped;
                if(r.Skipped!=null)notes.AddRange(r.Skipped);
            }
            ActivityLog.Add("Cleaner",$"Freed {Format.Bytes(bytes)} · {removed} removed · {skipped} skipped");
            return new CleanResult(bytes,removed,skipped,notes);
        } catch(Exception ex){Error="Cleanup incomplete. "+ex.Message;return null;}
        finally {Cleaning=false;Progress="";Notify();}
    }
}
