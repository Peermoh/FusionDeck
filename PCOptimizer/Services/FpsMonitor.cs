using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PCOptimizer.Services;

/// <summary>Live FPS figures for the game in front.</summary>
public sealed record FpsSample(int ProcessId, string Game, double Fps, double FrameMs, double Low1, double Avg, double Min, double Max, string Api,
    double? GpuPct = null, double? CpuTemp = null);

/// <summary>
/// Counts the frames each program shows, using the "frame presented" events Windows' graphics stack logs (ETW) –
/// the same events PresentMon / Afterburner-style overlays use. Nothing is injected into the game, so anti-cheat
/// is not affected. Needs admin (PC Optimizer runs as admin).
///
/// Sources: DXGI (DirectX 10/11/12, also most Vulkan games on Windows) and Direct3D 9; for anything else
/// (OpenGL, some Vulkan) the kernel graphics driver's flip/present events.
/// </summary>
public static class FpsMonitor
{
    // providers and the event ids that mean "a frame was presented"
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");     // Present_Start = 42, PresentMultiplaneOverlay_Start = 55
    private static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");     // Present_Start = 1
    private static readonly Guid DxgKrnl = new("802EC45A-1E99-4B83-9920-87C98277BA9D");  // Flip = 168, Present (blt) = 184
    private const string SessionName = "PCOptimizer-FPS";

    private sealed class Proc
    {
        public readonly Queue<long>[] Times = { new(), new(), new() }; // 0 = DXGI, 1 = D3D9, 2 = kernel
        public double SessionFrames, SessionSeconds, Min = double.MaxValue, Max;
        public string? Name; // process name, looked up once
    }

    private static readonly object Lock = new();
    private static readonly Dictionary<int, Proc> Procs = new();
    private static readonly int OwnPid = Environment.ProcessId;
    private static int _users;
    private static ulong _session, _trace;
    private static IntPtr _props, _logfile, _name;
    private static Thread? _thread;
    private static EventRecordCallback? _callback; // kept alive while the trace runs
    private static System.Threading.Timer? _timer;
    private static int _smiTick, _tempTick;
    private static double? _smiGpu, _cpuTemp;

    public static FpsSample? Current { get; private set; }
    public static string? Problem { get; private set; }
    public static event Action<FpsSample?>? Updated;

    /// <summary>Start counting (reference counted: each Acquire needs a Release).</summary>
    public static void Acquire()
    {
        lock (Lock)
        {
            if (_users++ > 0) return;
            Problem = Start();
            if (Problem != null) { ActivityLog.Add("FPS", Problem); return; }
            _timer = new System.Threading.Timer(_ => Tick(), null, 1000, 1000);
        }
    }

    public static void Release()
    {
        lock (Lock)
        {
            if (_users == 0 || --_users > 0) return;
            StopTrace();
            Current = null;
        }
    }

    public static void StopForExit() { lock (Lock) { _users = 0; StopTrace(); } }

    // ---------- the real-time trace session ----------

    private const int PropsSize = 120, LogfileSize = 448;

    private static string? Start()
    {
        try
        {
            _props = AllocProps();
            ControlTraceW(0, SessionName, _props, 1); // stop a session a crash left behind
            Marshal.FreeHGlobal(_props);
            _props = AllocProps();
            int err = StartTraceW(out _session, SessionName, _props);
            if (err != 0) return $"FPS counter couldn't start (Windows error {err}).";
            Enable(Dxgi, 0);
            Enable(D3D9, 0);
            Enable(DxgKrnl, 0x8000000UL | 0x8000000000000000UL); // Present | Performance keywords – keeps the volume low

            _logfile = Marshal.AllocHGlobal(LogfileSize);
            for (int i = 0; i < LogfileSize; i += 8) Marshal.WriteInt64(_logfile, i, 0);
            _name = Marshal.StringToHGlobalUni(SessionName);
            Marshal.WriteIntPtr(_logfile, 8, _name);                     // LoggerName
            Marshal.WriteInt32(_logfile, 28, 0x100 | 0x1000 | 0x10000000); // ProcessTraceMode: REAL_TIME | RAW_TIMESTAMP (QPC, like Stopwatch) | EVENT_RECORD
            _callback = OnEvent;
            Marshal.WriteIntPtr(_logfile, 424, Marshal.GetFunctionPointerForDelegate(_callback)); // EventRecordCallback
            _trace = OpenTraceW(_logfile);
            if (_trace == ulong.MaxValue) { var e = Marshal.GetLastWin32Error(); StopTrace(); return $"FPS counter couldn't open the event stream (Windows error {e})."; }
            var handle = _trace;
            _thread = new Thread(() => { var h = new[] { handle }; ProcessTrace(h, 1, IntPtr.Zero, IntPtr.Zero); }) { IsBackground = true, Name = "FPS events" };
            _thread.Start();
            return null;
        }
        catch (Exception ex) { StopTrace(); return "FPS counter couldn't start: " + ex.Message; }
    }

    private static void Enable(Guid provider, ulong keywords)
    {
        var g = provider;
        EnableTraceEx2(_session, ref g, 1 /* ENABLE */, 4 /* information */, keywords, 0, 0, IntPtr.Zero);
    }

    private static IntPtr AllocProps()
    {
        int size = PropsSize + 1024;
        var p = Marshal.AllocHGlobal(size);
        for (int i = 0; i < size; i += 4) Marshal.WriteInt32(p, i, 0);
        Marshal.WriteInt32(p, 0, size);              // Wnode.BufferSize
        Marshal.WriteInt32(p, 40, 1);                // Wnode.ClientContext: QPC time stamps
        Marshal.WriteInt32(p, 44, 0x00020000);       // Wnode.Flags: WNODE_FLAG_TRACED_GUID
        Marshal.WriteInt32(p, 48, 64);               // BufferSize (KB)
        Marshal.WriteInt32(p, 52, 4);                // MinimumBuffers
        Marshal.WriteInt32(p, 56, 32);               // MaximumBuffers
        Marshal.WriteInt32(p, 64, 0x100);            // LogFileMode: EVENT_TRACE_REAL_TIME_MODE
        Marshal.WriteInt32(p, 68, 1);                // FlushTimer: 1 s
        Marshal.WriteInt32(p, 116, PropsSize);       // LoggerNameOffset
        return p;
    }

    private static void StopTrace()
    {
        _timer?.Dispose(); _timer = null;
        if (_trace != 0 && _trace != ulong.MaxValue) CloseTrace(_trace);
        _trace = 0;
        if (_session != 0 || _props != IntPtr.Zero)
        {
            var p = AllocProps();
            ControlTraceW(_session, SessionName, p, 1); // EVENT_TRACE_CONTROL_STOP
            Marshal.FreeHGlobal(p);
        }
        _session = 0;
        if (_props != IntPtr.Zero) { Marshal.FreeHGlobal(_props); _props = IntPtr.Zero; }
        // ProcessTrace returns once the session stops; the log file block is freed after that
        var t = _thread; var lf = _logfile; var nm = _name;
        _thread = null; _logfile = IntPtr.Zero; _name = IntPtr.Zero;
        Task.Run(() =>
        {
            t?.Join(5000);
            if (lf != IntPtr.Zero) Marshal.FreeHGlobal(lf);
            if (nm != IntPtr.Zero) Marshal.FreeHGlobal(nm);
        });
        lock (Procs) Procs.Clear();
    }

    // EVENT_RECORD → EVENT_HEADER: ProcessId @12, TimeStamp @16, ProviderId @24, EventDescriptor.Id @40
    private static void OnEvent(IntPtr rec)
    {
        try
        {
            int id = (ushort)Marshal.ReadInt16(rec, 40);
            var provider = Marshal.PtrToStructure<Guid>(rec + 24);
            int src;
            if (provider == Dxgi) { if (id != 42 && id != 55) return; src = 0; }
            else if (provider == D3D9) { if (id != 1) return; src = 1; }
            else if (provider == DxgKrnl) { if (id != 168 && id != 184) return; src = 2; }
            else return;
            int pid = Marshal.ReadInt32(rec, 12);
            if (pid == OwnPid || pid <= 4) return;
            long ts = Marshal.ReadInt64(rec, 16);
            lock (Procs)
            {
                if (!Procs.TryGetValue(pid, out var p)) Procs[pid] = p = new Proc();
                var q = p.Times[src];
                q.Enqueue(ts);
                long cutoff = ts - Stopwatch.Frequency * 10; // keep 10 s for the 1% low
                while (q.Count > 0 && q.Peek() < cutoff) q.Dequeue();
            }
        }
        catch { }
    }

    // ---------- once a second: work out the figures for the game in front ----------

    private static string NameOf(int pid)
    {
        try { return Process.GetProcessById(pid).ProcessName; } catch { return $"process {pid}"; }
    }

    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    { "dwm", "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "TextInputHost", "ApplicationFrameHost", "LockApp" };

    private static void Tick()
    {
        FpsSample? sample = null;
        try
        {
            long now = Stopwatch.GetTimestamp(), oneSec = Stopwatch.Frequency;
            int fg = 0;
            var w = GetForegroundWindow();
            if (w != IntPtr.Zero) GetWindowThreadProcessId(w, out fg);
            lock (Procs)
            {
                foreach (var dead in Procs.Where(kv => kv.Value.Times.All(t => t.Count == 0 || t.Last() < now - oneSec * 10)).Select(kv => kv.Key).ToList())
                    Procs.Remove(dead);
                // Windows delivers these events in batches (about once a second), so "the last second" is measured
                // back from the newest event that has arrived – counting back from the clock would miss the batch
                // still on its way and show too few FPS.
                long end = 0;
                foreach (var p in Procs.Values) foreach (var q in p.Times) if (q.Count > 0) end = Math.Max(end, q.Last());
                if (end == 0 || end < now - oneSec * 3) end = now;

                // Browsers and some launchers draw from a helper process with the same name (e.g. Chrome's GPU
                // process), not from the window's own process – count those as "the program in front" too.
                string? fgName = null;
                if (fg > 0) try { fgName = Process.GetProcessById(fg).ProcessName; } catch { }

                (int pid, Proc p, int src)? best = null, fgBest = null;
                double bestFps = 0, fgFps = 0;
                foreach (var (pid, p) in Procs)
                {
                    int src = Enumerable.Range(0, 3).FirstOrDefault(i => p.Times[i].Count > 0 && p.Times[i].Last() > end - oneSec * 2, -1);
                    if (src < 0) continue;
                    double fps = p.Times[src].Count(t => t > end - oneSec && t <= end);
                    p.Name ??= NameOf(pid);
                    bool front = pid == fg || (fgName != null && p.Name.Equals(fgName, StringComparison.OrdinalIgnoreCase));
                    if (front && fps >= 1 && fps > fgFps) { fgFps = fps; fgBest = (pid, p, src); }
                    if (fps > bestFps && fps >= 10) { bestFps = fps; best = (pid, p, src); }
                }
                best = fgBest ?? best;
                if (best is { } b)
                {
                    string name = b.p.Name ?? NameOf(b.pid);
                    if (!NotGames.Contains(name))
                    {
                        var times = b.p.Times[b.src].ToArray();
                        var lastSec = times.Where(t => t > end - oneSec && t <= end).ToArray();
                        double fps = lastSec.Length;
                        var gaps = new List<double>();
                        for (int i = 1; i < times.Length; i++) gaps.Add((times[i] - times[i - 1]) * 1000.0 / Stopwatch.Frequency);
                        double frameMs = lastSec.Length > 1 ? (lastSec[^1] - lastSec[0]) * 1000.0 / Stopwatch.Frequency / (lastSec.Length - 1) : 0;
                        double low1 = 0;
                        if (gaps.Count >= 20)
                        {
                            gaps.Sort();
                            var worst = gaps[(int)Math.Min(gaps.Count - 1, Math.Floor(gaps.Count * 0.99))];
                            low1 = worst > 0 ? 1000.0 / worst : 0;
                        }
                        b.p.SessionFrames += fps; b.p.SessionSeconds++;
                        if (fps > 0) { b.p.Min = Math.Min(b.p.Min, fps); b.p.Max = Math.Max(b.p.Max, fps); }
                        string api = b.src switch { 0 => "DirectX (DXGI)", 1 => "Direct3D 9", _ => "OpenGL / Vulkan / other" };
                        sample = new FpsSample(b.pid, name, fps, frameMs, low1, b.p.SessionFrames / b.p.SessionSeconds,
                            b.p.Min == double.MaxValue ? 0 : b.p.Min, b.p.Max, api);
                    }
                }
            }
        }
        catch { }
        if (sample != null)
        {
            // GPU usage of the card the game draws on, and the CPU temperature (ASUS firmware reading, same as G-Helper)
            double? gpu = GpuUsage.Read(sample.ProcessId);
            if (gpu == null && !GpuUsage.CountersWork)
            {
                if (++_smiTick % 2 == 0) _ = Task.Run(async () => _smiGpu = await GpuUsage.ReadNvidiaAsync());
                gpu = _smiGpu;
            }
            if (_tempTick++ % 2 == 0) _cpuTemp = TemperatureService.ReadCelsius();
            sample = sample with { GpuPct = gpu, CpuTemp = _cpuTemp };
        }
        else GpuUsage.Read(); // keep the GPU counters' starting point fresh
        Current = sample;
        Updated?.Invoke(sample);
    }

    /// <summary>Start the session min/avg/max again for the current game.</summary>
    public static void ResetStats()
    {
        lock (Procs) foreach (var p in Procs.Values) { p.SessionFrames = p.SessionSeconds = p.Max = 0; p.Min = double.MaxValue; }
    }

    // ---------- Windows ----------

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void EventRecordCallback(IntPtr eventRecord);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int StartTraceW(out ulong handle, string name, IntPtr props);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int ControlTraceW(ulong handle, string? name, IntPtr props, uint code);
    [DllImport("advapi32.dll")] private static extern int EnableTraceEx2(ulong handle, ref Guid provider, uint control, byte level, ulong any, ulong all, uint timeout, IntPtr parameters);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern ulong OpenTraceW(IntPtr logfile);
    [DllImport("advapi32.dll")] private static extern int ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
    [DllImport("advapi32.dll")] private static extern int CloseTrace(ulong handle);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
}
