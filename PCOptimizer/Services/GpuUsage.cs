using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PCOptimizer.Services;

/// <summary>
/// GPU usage the way Task Manager shows it: Windows' "GPU Engine" counters (busiest engine of a graphics card,
/// all programs added up). Works for NVIDIA, AMD and Intel and doesn't wake a sleeping NVIDIA GPU.
/// If the counters aren't available, falls back to nvidia-smi (NVIDIA only).
/// </summary>
public static class GpuUsage
{
    private static IntPtr _query, _counter;
    private static bool _pdhFailed;
    private static readonly object Lock = new();
    private static readonly Regex Inst = new(@"pid_(\d+)_luid_(0x[0-9A-Fa-f]+_0x[0-9A-Fa-f]+)_phys_(\d+)_eng_(\d+)", RegexOptions.Compiled);

    /// <summary>
    /// Usage % of the graphics card the given program draws on (its busiest card when pid = 0), or null.
    /// Call about once a second: each value is the average since the previous call.
    /// </summary>
    public static double? Read(int pid = 0)
    {
        lock (Lock)
        {
            if (!_pdhFailed)
            {
                var v = ReadPdh(pid);
                if (v != null) return v;
            }
            return null;
        }
    }

    private static double? ReadPdh(int pid)
    {
        try
        {
            if (_query == IntPtr.Zero)
            {
                if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0 ||
                    PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _counter) != 0)
                { _pdhFailed = true; return null; }
                PdhCollectQueryData(_query); // the first sample only sets the starting point
                return null;
            }
            if (PdhCollectQueryData(_query) != 0) return null;
            uint size = 0, count = 0;
            int r = PdhGetFormattedCounterArrayW(_counter, PDH_FMT_DOUBLE, ref size, ref count, IntPtr.Zero);
            if (r != PDH_MORE_DATA || size == 0) return null;
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(_counter, PDH_FMT_DOUBLE, ref size, ref count, buf) != 0) return null;
                var engines = new Dictionary<string, double>();   // luid|phys|eng → % (all programs)
                var mine = new Dictionary<string, double>();      // luid → this program's %
                int item = IntPtr.Size + 16;                      // PDH_FMT_COUNTERVALUE_ITEM_W: name pointer + {status, pad, double}
                for (int i = 0; i < count; i++)
                {
                    var p = buf + i * item;
                    var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(p)) ?? "";
                    if (Marshal.ReadInt32(p + IntPtr.Size) != 0) continue; // status not OK
                    double val = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(p + IntPtr.Size + 8));
                    var m = Inst.Match(name);
                    if (!m.Success || val <= 0) continue;
                    string luid = m.Groups[2].Value, key = $"{luid}|{m.Groups[3].Value}|{m.Groups[4].Value}";
                    engines[key] = engines.GetValueOrDefault(key) + val;
                    if (pid != 0 && int.Parse(m.Groups[1].Value) == pid) mine[luid] = Math.Max(mine.GetValueOrDefault(luid), val);
                }
                // a card's usage = its busiest engine (3D, copy, video…), like Task Manager
                var cards = engines.GroupBy(e => e.Key.Split('|')[0]).ToDictionary(g => g.Key, g => Math.Min(100, g.Max(e => e.Value)));
                if (cards.Count == 0) return 0;
                if (pid != 0 && mine.Count > 0)
                {
                    var luid = mine.MaxBy(kv => kv.Value).Key;
                    if (cards.TryGetValue(luid, out var c)) return c;
                }
                return cards.Values.Max();
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { _pdhFailed = true; return null; }
    }

    /// <summary>NVIDIA's own reading (wakes the GPU – only used while a game runs, so it's awake anyway).</summary>
    public static async Task<double?> ReadNvidiaAsync()
    {
        if (NvidiaGpu.SmiPath is not { } smi) return null;
        var r = await Helpers.ProcessRunner.RunAsync(smi, "--query-gpu=utilization.gpu --format=csv,noheader,nounits", 5000);
        var line = r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        return r.ExitCode == 0 && double.TryParse(line, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    public static bool CountersWork => !_pdhFailed;

    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const int PDH_MORE_DATA = unchecked((int)0x800007D2);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, ref uint count, IntPtr items);
}
