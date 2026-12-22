using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;

namespace PCOptimizer.Services;

/// <summary>
/// "Scan while I'm away": when the PC has been idle for 5+ minutes, is plugged in and the processor is calm,
/// one folder is checked for large files and duplicate files on a low-priority thread, at most every 12 hours.
/// The scan stops the moment the user touches the mouse or keyboard and is tried again at the next idle spell.
/// Results are only cached for review on the Large files / Duplicate files tabs – nothing is ever deleted here.
/// Preferences and the cached results live in %LocalAppData%\PCOptimizer\idle-file-review*.json.
/// </summary>
internal static class IdleFileReview
{
    internal const long LargeMin = 100L << 20, DupMin = 1L << 20;
    private const int CacheMax = 5000;
    private static readonly TimeSpan Every = TimeSpan.FromHours(12), Away = TimeSpan.FromMinutes(5);

    internal sealed class Prefs
    {
        public bool Enabled { get; set; }
        public string Root { get; set; } = DiskScans.Home;
        public DateTime LastRunUtc { get; set; }
        public int LargeSeen { get; set; }
        public int DupSeen { get; set; }
        public int LargeCount { get; set; }
        public int DupSets { get; set; }
        public string LastNote { get; set; } = "";
    }

    internal sealed record Cached(string P, long S, long M, int G, string? F);
    private sealed class CacheFile { public string Root { get; set; } = ""; public List<Cached> Large { get; set; } = new(); public List<Cached> Dup { get; set; } = new(); }

    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCOptimizer");
    private static readonly string PrefsPath = Path.Combine(Dir, "idle-file-review.json");
    private static readonly string CachePath = Path.Combine(Dir, "idle-file-review-results.json");

    internal static Prefs Current { get; private set; } = Load();
    /// <summary>Raised on the UI thread when a scan starts, stops or finishes.</summary>
    internal static event Action? Changed;
    internal static bool Running => _cts != null;
    internal static string Activity { get; private set; } = "";

    private static DispatcherTimer? _timer;
    private static CancellationTokenSource? _cts;
    private static (ulong idle, ulong total) _cpuLast;
    private static double _cpu = 100;

    /// <summary>Starts the 30-second idle check. Safe to call more than once (App startup and the Disk &amp; Tools page both call it).</summary>
    internal static void Start()
    {
        if (_timer != null) return;
        try
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
            _timer.Tick += (_, _) => Tick();
            _timer.Start();
        }
        catch { _timer = null; }
    }

    internal static void Stop() { _timer?.Stop(); _timer = null; _cts?.Cancel(); }

    internal static void SetEnabled(bool on, string root)
    {
        Current.Enabled = on;
        if (on) Current.Root = root;
        else _cts?.Cancel();
        Save();
        if (on) Start();
        Changed?.Invoke();
    }

    /// <summary>The chosen folder changed on the page: later idle scans check that one (old results stay until then).</summary>
    internal static void SetRoot(string root)
    {
        if (!Current.Enabled || Current.Root == root) return;
        Current.Root = root; Current.LastRunUtc = default; Save();
        Changed?.Invoke();
    }

    /// <summary>One line for the page: when it last ran, or what it is waiting for.</summary>
    internal static string Describe()
    {
        var p = Current;
        if (!p.Enabled) return "";
        if (Running) return "Checking now while you're away – it stops as soon as you come back. " + Activity;
        var place = p.Root == DiskScans.Home ? "your user folder" : p.Root;
        if (p.LastRunUtc == default) return $"Waiting for a quiet moment (away 5+ minutes, plugged in) to check {place}.";
        var t = p.LastRunUtc.ToLocalTime();
        var when = t.Date == DateTime.Today ? $"today {t:t}" : t.Date == DateTime.Today.AddDays(-1) ? $"yesterday {t:t}" : t.ToString("g");
        return $"Last checked automatically {when}: {place} · {p.LargeCount:N0} large files (100 MB+), {p.DupSets:N0} duplicate sets (1 MB+). Next check after {(t + Every):t} when you're away.";
    }

    // ---------- the scan ----------

    private static void Tick()
    {
        SampleCpu();
        var p = Current;
        if (_cts != null)
        {
            if (IdleFor() < TimeSpan.FromSeconds(20) || !OnAC()) _cts.Cancel(); // the user is back
            return;
        }
        if (!p.Enabled || DateTime.UtcNow - p.LastRunUtc < Every) return;
        if (IdleFor() < Away || !OnAC() || _cpu > 25) return;
        if (DiskScans.For(false).Running || DiskScans.For(true).Running) return;
        if (p.Root != DiskScans.All && !Directory.Exists(p.Root)) return;
        _ = Run(p.Root);
    }

    private static async Task Run(string root)
    {
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        Activity = ""; Changed?.Invoke();
        int calls = 0;
        // checked often inside the walk: stop at once when the mouse or keyboard is used again
        void Checkpoint()
        {
            ct.ThrowIfCancellationRequested();
            if (++calls % 256 == 0 && IdleFor() < TimeSpan.FromSeconds(3)) { cts.Cancel(); ct.ThrowIfCancellationRequested(); }
        }
        try
        {
            var (large, dup, largeSeen, dupSeen) = await Task.Factory.StartNew(() =>
            {
                Thread.CurrentThread.Priority = ThreadPriority.Lowest;
                var l = ToolsService.FindLargeFiles(root, LargeMin, 1000, null, ct, Checkpoint);
                int ls = ToolsService.LastScanned(false);
                var d = ToolsService.FindDuplicates(root, DupMin, null, ct, Checkpoint);
                int ds = ToolsService.LastScanned(true);
                foreach (var f in l.Concat(d)) { Checkpoint(); _ = f.IsComponent; }
                return (l, d, ls, ds);
            }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var p = Current;
            p.LastRunUtc = DateTime.UtcNow;
            p.LargeSeen = largeSeen; p.DupSeen = dupSeen;
            p.LargeCount = large.Count; p.DupSets = dup.Select(f => f.Group).Distinct().Count();
            p.LastNote = "";
            Save();
            await Task.Run(() => SaveCache(root, large, dup));
            ActivityLog.Add("Disk tools", $"Idle file review of {root}: {large.Count} large files, {p.DupSets} duplicate sets (nothing removed)");
        }
        catch (OperationCanceledException) { Current.LastNote = "Paused because you came back – it continues at the next quiet moment."; }
        catch (Exception ex) { Current.LastNote = "Idle check failed: " + ex.Message; Current.LastRunUtc = DateTime.UtcNow; Save(); }
        finally
        {
            if (ReferenceEquals(_cts, cts)) _cts = null;
            cts.Dispose();
            Changed?.Invoke();
        }
    }

    /// <summary>The cached results for this folder (files that are gone or changed size are dropped). Runs file checks – call off the UI thread.</summary>
    internal static List<FoundFile>? Load(bool dup, string root)
    {
        try
        {
            if (!File.Exists(CachePath)) return null;
            var c = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(CachePath));
            if (c == null || !string.Equals(c.Root, root, StringComparison.OrdinalIgnoreCase)) return null;
            var list = new List<FoundFile>();
            foreach (var e in dup ? c.Dup : c.Large)
            {
                try { var fi = new FileInfo(e.P); if (!fi.Exists || fi.Length != e.S) continue; } catch { continue; }
                list.Add(new FoundFile { Path = e.P, Size = e.S, Modified = new DateTime(e.M, DateTimeKind.Local), Group = e.G, Fingerprint = e.F });
            }
            // a duplicate set needs two copies left to still be a set
            if (dup) list = list.GroupBy(f => f.Group).Where(g => g.Count() > 1).SelectMany(g => g).ToList();
            return list;
        }
        catch { return null; }
    }

    private static void SaveCache(string root, List<FoundFile> large, List<FoundFile> dup)
    {
        static Cached C(FoundFile f) => new(f.Path, f.Size, f.Modified.Ticks, f.Group, f.Fingerprint);
        // biggest sets first, whole sets only
        var sets = dup.GroupBy(f => f.Group).OrderByDescending(g => g.First().Size * (g.Count() - 1));
        var keepDup = new List<Cached>();
        foreach (var g in sets) { if (keepDup.Count + g.Count() > CacheMax) break; keepDup.AddRange(g.Select(C)); }
        var file = new CacheFile { Root = root, Large = large.Take(CacheMax).Select(C).ToList(), Dup = keepDup };
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = CachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(file));
            File.Move(tmp, CachePath, true);
        }
        catch { }
    }

    // ---------- prefs ----------

    private static Prefs Load()
    {
        try { if (File.Exists(PrefsPath)) return JsonSerializer.Deserialize<Prefs>(File.ReadAllText(PrefsPath)) ?? new(); } catch { }
        return new();
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = PrefsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, PrefsPath, true);
        }
        catch { }
    }

    // ---------- conditions ----------

    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    private static TimeSpan IdleFor()
    {
        var li = new LastInput { Size = 8 };
        try { return GetLastInputInfo(ref li) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - li.Time)) : TimeSpan.Zero; }
        catch { return TimeSpan.Zero; }
    }

    private static bool OnAC()
    {
        try { return System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online; }
        catch { return false; }
    }

    /// <summary>Processor load between two ticks (kernel time includes idle time).</summary>
    private static void SampleCpu()
    {
        try
        {
            if (!GetSystemTimes(out var idle, out var kernel, out var user)) return;
            ulong i = (ulong)idle, t = (ulong)(kernel + user);
            if (_cpuLast.total != 0 && t > _cpuLast.total)
                _cpu = 100.0 * (1 - (double)(i - _cpuLast.idle) / (t - _cpuLast.total));
            _cpuLast = (i, t);
        }
        catch { }
    }
}
