using System.IO;
using System.Text.Json;

namespace PCOptimizer.Services;

/// <summary>
/// Per-minute totals of the live app traffic monitor, kept for 7 days so "how much did each app transfer
/// between X and Y" can be answered. Built only from the samples the monitor takes while it runs:
/// bytes = measured speed × time since the previous sample, so short connections that open and close between
/// two samples (and UDP / QUIC) are not counted. Stored in the app's own folder; nothing leaves the PC.
/// </summary>
internal static class TrafficHistory
{
    /// <summary>One minute of recorded traffic. Apps: process key ("name · PID") → [down KiB, up KiB, peak down KiB/s, peak up KiB/s].</summary>
    internal sealed class Minute
    {
        public DateTime At { get; set; }
        public Dictionary<string, double[]> Apps { get; set; } = new();
        /// <summary>Highest all-apps speed seen in one sample during this minute (KiB/s).</summary>
        public double PeakDown { get; set; }
        public double PeakUp { get; set; }
        public int Samples { get; set; }
        /// <summary>Seconds of sampling this minute covers.</summary>
        public double Seconds { get; set; }
    }

    internal sealed record AppTotal(string App, string[] Processes, double DownKiB, double UpKiB, double PeakUp, double PeakDown)
    {
        public double Total => DownKiB + UpKiB;
    }

    internal sealed record Summary(DateTime From, DateTime To, double DownKiB, double UpKiB, double PeakDown, double PeakUp,
        DateTime? PeakDownAt, DateTime? PeakUpAt, int Samples, double SecondsCovered, List<AppTotal> Apps);

    internal sealed record Point(DateTime At, double? Down, double? Up);

    public const int KeepDays = 7;
    static readonly string FilePath = Path.Combine(AppSettings.Folder, "TrafficMinutes.json");
    static List<Minute>? minutes;
    static DateTime lastSave = DateTime.MinValue;

    static List<Minute> All
    {
        get
        {
            if (minutes != null) return minutes;
            try { minutes = JsonSerializer.Deserialize<List<Minute>>(File.ReadAllText(FilePath)) ?? []; }
            catch { minutes = []; }
            minutes = minutes.Where(m => m != null && m.Apps != null).ToList();
            try { Prune(); } catch { minutes = []; }
            return minutes;
        }
    }

    internal static bool IsEmpty => All.Count == 0;
    internal static DateTime? Oldest => All.Count > 0 ? All[0].At : null;
    internal static DateTime? Newest => All.Count > 0 ? All[^1].At.AddMinutes(1) : null;

    /// <summary>The app name without its process ID ("chrome · 1234" → "chrome").</summary>
    internal static string AppOf(string process)
    {
        int i = process.LastIndexOf(" · ", StringComparison.Ordinal);
        return i > 0 ? process[..i] : process;
    }

    static void Prune()
    {
        var cut = DateTime.Now.AddDays(-KeepDays).AddHours(-1);
        minutes!.RemoveAll(m => m.At < cut);
        minutes.Sort((a, b) => a.At.CompareTo(b.At));
    }

    /// <summary>Adds one monitor sample. <paramref name="seconds"/> is the time since the previous sample of the same run (0 for the first).</summary>
    internal static void Add(DateTime at, IEnumerable<AppTraffic.Rate> rows, double seconds)
    {
        seconds = Math.Clamp(seconds, 0, 10);
        var list = All;
        var start = new DateTime(at.Year, at.Month, at.Day, at.Hour, at.Minute, 0, at.Kind);
        var m = list.Count > 0 && list[^1].At == start ? list[^1] : null;
        if (m == null)
        {
            m = new Minute { At = start };
            // samples arrive in time order; an out-of-order minute (clock change) is placed where it belongs
            int i = list.FindLastIndex(x => x.At < start);
            list.Insert(i + 1, m);
        }
        double down = 0, up = 0;
        foreach (var r in rows)
        {
            down += r.Down; up += r.Up;
            if (r.Down + r.Up <= 0) continue;
            if (!m.Apps.TryGetValue(r.Name, out var v)) m.Apps[r.Name] = v = new double[4];
            v[0] += r.Down * seconds; v[1] += r.Up * seconds;
            v[2] = Math.Max(v[2], r.Down); v[3] = Math.Max(v[3], r.Up);
        }
        m.PeakDown = Math.Max(m.PeakDown, down);
        m.PeakUp = Math.Max(m.PeakUp, up);
        m.Samples++;
        m.Seconds += seconds;
    }

    /// <summary>Saves at most once a minute unless <paramref name="force"/>. Writing happens off the UI thread.</summary>
    internal static void Save(bool force = false)
    {
        if (minutes == null || (!force && DateTime.Now - lastSave < TimeSpan.FromSeconds(60))) return;
        lastSave = DateTime.Now;
        Prune();
        string json;
        try { json = JsonSerializer.Serialize(minutes); } catch { return; }
        _ = Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(AppSettings.Folder);
                lock (FilePath)
                {
                    File.WriteAllText(FilePath + ".tmp", json);
                    File.Move(FilePath + ".tmp", FilePath, true);
                }
            }
            catch { /* the next save tries again */ }
        });
    }

    internal static void Clear() { All.Clear(); Save(force: true); }

    /// <summary>First run of this version: fill the minute totals from the raw samples saved by earlier versions.</summary>
    internal static void Backfill(IReadOnlyList<(DateTime At, AppTraffic.Rate[] Rows)> samples)
    {
        if (!IsEmpty || samples.Count == 0) return;
        DateTime? prev = null;
        foreach (var (at, rows) in samples)
        {
            double gap = prev is { } p ? (at - p).TotalSeconds : 0;
            Add(at, rows, gap is > 0 and <= 6 ? gap : 0);
            prev = at;
        }
        Save(force: true);
    }

    static IEnumerable<Minute> In(DateTime from, DateTime to) => All.Where(m => m.At.AddMinutes(1) > from && m.At < to);

    internal static Summary Summarize(DateTime from, DateTime to)
    {
        double down = 0, up = 0, pd = 0, pu = 0, secs = 0; int samples = 0;
        DateTime? pdAt = null, puAt = null;
        var apps = new Dictionary<string, (HashSet<string> procs, double d, double u, double pu, double pd)>();
        foreach (var m in In(from, to))
        {
            samples += m.Samples; secs += m.Seconds;
            if (m.PeakDown > pd) { pd = m.PeakDown; pdAt = m.At; }
            if (m.PeakUp > pu) { pu = m.PeakUp; puAt = m.At; }
            foreach (var (proc, v) in m.Apps)
            {
                down += v[0]; up += v[1];
                var app = AppOf(proc);
                var a = apps.TryGetValue(app, out var x) ? x : (procs: new HashSet<string>(), d: 0d, u: 0d, pu: 0d, pd: 0d);
                a.procs.Add(proc);
                apps[app] = (a.procs, a.d + v[0], a.u + v[1], Math.Max(a.pu, v[3]), Math.Max(a.pd, v[2]));
            }
        }
        var list = apps.Select(kv => new AppTotal(kv.Key, kv.Value.procs.ToArray(), kv.Value.d, kv.Value.u, kv.Value.pu, kv.Value.pd))
            .Where(a => a.Total > 0).OrderByDescending(a => a.Total).ToList();
        return new Summary(from, to, down, up, pd, pu, pdAt, puAt, samples, secs, list);
    }

    /// <summary>
    /// Average speed (KiB/s) per time slot for one process (or all when <paramref name="process"/> is null),
    /// at most <paramref name="maxPoints"/> slots; a slot with no samples is a gap (null).
    /// </summary>
    internal static List<Point> Series(string? process, DateTime from, DateTime to, int maxPoints = 240)
    {
        var span = to - from;
        double slotMinutes = Math.Max(1, Math.Ceiling(span.TotalMinutes / Math.Max(1, maxPoints)));
        int slots = (int)Math.Ceiling(span.TotalMinutes / slotMinutes);
        var sums = new (double d, double u, double s)[Math.Max(1, slots)];
        foreach (var m in In(from, to))
        {
            int i = (int)Math.Floor((m.At - from).TotalMinutes / slotMinutes);
            if (i < 0 || i >= sums.Length) continue;
            double d = 0, u = 0;
            if (process == null) foreach (var v in m.Apps.Values) { d += v[0]; u += v[1]; }
            else if (m.Apps.TryGetValue(process, out var v)) { d = v[0]; u = v[1]; }
            sums[i] = (sums[i].d + d, sums[i].u + u, sums[i].s + m.Seconds);
        }
        var points = new List<Point>(sums.Length);
        for (int i = 0; i < sums.Length; i++)
        {
            var at = from.AddMinutes((i + 0.5) * slotMinutes);
            points.Add(sums[i].s > 0 ? new Point(at, sums[i].d / sums[i].s, sums[i].u / sums[i].s) : new Point(at, null, null));
        }
        return points;
    }

    /// <summary>Days that have recorded traffic, newest first (for the custom range pickers).</summary>
    internal static List<DateTime> Days() => All.Select(m => m.At.Date).Distinct().OrderByDescending(d => d).ToList();

    // ---- formatting ----

    internal static string Size(double kib)
    {
        double b = kib * 1024;
        if (b < 1024) return $"{b:0} B";
        if (kib < 1024) return $"{kib:0.#} KiB";
        if (kib < 1024 * 1024) return $"{kib / 1024:0.##} MiB";
        return $"{kib / 1024 / 1024:0.##} GiB";
    }

    internal static string Speed(double kibPerSec)
    {
        if (kibPerSec < 1) return $"{kibPerSec * 1024:0} B/s";
        if (kibPerSec < 1024) return $"{kibPerSec:0.#} KiB/s";
        return $"{kibPerSec / 1024:0.##} MiB/s";
    }
}
