using System.Management;
using System.Numerics;

namespace PCOptimizer.Services;

public sealed record StressSample(int Second, double Load, double Mhz, double PerfLimit, double? TempC);

public sealed record StressResult(string Verdict, string Details, bool Throttled, List<StressSample> Samples, bool Completed=false);

/// <summary>
/// CPU stress test that answers "is my CPU being held back?": every core runs heavy maths (at below-normal priority,
/// so the PC stays usable) while the real clock speed, Windows' "% Performance Limit" (below 100 % = the CPU is being
/// limited by power or heat) and the temperature are recorded each second. Stops by itself at 98 °C.
/// </summary>
public static class StressTest
{
    public const double SafetyStopC = 98;
    private static readonly object TestLock=new();
    private static CancellationTokenSource? currentTest;
    private static string? heatStop;
    public static bool Running { get { lock(TestLock)return currentTest!=null; } }
    internal static double StopLimit(bool curve,bool enabled,int threshold) =>
        Math.Min(curve?90:SafetyStopC,enabled?threshold:SafetyStopC);
    internal static double StopLimit(bool curve) =>
        StopLimit(curve,AppSettings.Current.ThermalGuardEnabled,AppSettings.Current.ThermalThreshold);

    internal static void StopForHeat(double temp,int threshold)
    {
        lock(TestLock)
        {
            if(currentTest==null || temp<threshold)return;
            heatStop=$"Temperature guard reached {temp:0.#} °C (trigger {threshold} °C). CPU workload stopped. Let the laptop cool.";
            currentTest.Cancel();
        }
    }


    private static double BaseMhz()
    {
        try
        {
            if (CpuLimits.BaseMhz.IsValueCreated && CpuLimits.BaseMhz.Value is int cached && cached > 0) return cached;
            using var s = new ManagementObjectSearcher("SELECT MaxClockSpeed FROM Win32_Processor");
            foreach (ManagementObject o in s.Get()) using (o) return Convert.ToDouble(o["MaxClockSpeed"] ?? 0);
        }
        catch { }
        return 0;
    }

    /// <summary>(load %, performance % of base clock, performance limit %) – the same counters Task Manager uses.</summary>
    private static (double load, double perf, double limit) Counters()
    {
        try
        {
            using var s = new ManagementObjectSearcher(
                "SELECT PercentProcessorUtility, PercentProcessorPerformance, PercentPerformanceLimit, PercentProcessorTime FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name='_Total'");
            foreach (ManagementObject o in s.Get())
                using (o)
                {
                    if (o["PercentProcessorTime"] == null || o["PercentProcessorPerformance"] == null) continue;
                    double load = Convert.ToDouble(o["PercentProcessorTime"]);
                    double perf = Convert.ToDouble(o["PercentProcessorPerformance"] ?? 0);
                    double limit = Convert.ToDouble(o["PercentPerformanceLimit"] ?? 100);
                    return (Math.Min(100, load), perf, limit);
                }
        }
        catch { }
        return (0, 0, 100);
    }

    // Allow cold Windows providers to initialise only before the workload starts.
    internal static async Task<T> CheckSensor<T>(string label, Func<T> read, TimeSpan timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try { return await Task.Run(read, token).WaitAsync(timeout, token); }
        catch (TimeoutException ex)
        {
            throw new TimeoutException($"{label} timed out after {timeout.TotalSeconds:0} s. No CPU load started. Try again after the laptop is idle.", ex);
        }
    }

    internal static async Task<double> PrepareClock(CancellationToken token, Action<string> status)
    {
        status("Checking Windows CPU base clock...");
        double mhz = await CheckSensor("Windows CPU base clock", BaseMhz, TimeSpan.FromSeconds(12), token);
        if (!double.IsFinite(mhz) || mhz <= 0)
            throw new InvalidOperationException("Windows did not report the CPU base clock. No test started.");
        status("Warming up Windows performance counters...");
        var first = await CheckSensor("Windows CPU performance counters", Counters, TimeSpan.FromSeconds(12), token);
        if (first.perf <= 0 || !double.IsFinite(first.perf))
        {
            await Task.Delay(1000, token);
            first = await CheckSensor("Windows CPU performance counters", Counters, TimeSpan.FromSeconds(5), token);
            if (first.perf <= 0 || !double.IsFinite(first.perf))
                throw new InvalidOperationException("Windows CPU performance readings are unavailable. No test started. Restart Windows before retrying.");
        }
        return mhz;
    }

    internal static double SampleClock()
    {
        double mhz=(CpuLimits.BaseMhz.Value??0)*Counters().perf/100.0;
        CpuLimits.NotePeak(mhz);
        return mhz;
    }
    internal static int Target(double seconds,bool gradual)=>gradual?Math.Clamp(20+2*(int)seconds,20,100):100;
    private static void Burn(CancellationToken ct,System.Diagnostics.Stopwatch clock,bool gradual)
    {
        // floating-point + SIMD work that keeps the core's execution units busy (like a light Prime95 / Cinebench load)
        var a = new Vector<double>(1.000001);
        var b = new Vector<double>(0.999999);
        var acc = Vector<double>.One;
        double x = 1.0;
        while (!ct.IsCancellationRequested)
        {
            var start=clock.ElapsedMilliseconds;
            int active=Target(clock.Elapsed.TotalSeconds,gradual);
            do
            {
                for (int i = 0; i < 20000; i++)
                {
                    acc = acc * a + b;
                    acc = Vector.SquareRoot(Vector.Abs(acc)) + b;
                    x = Math.Sqrt(x * 1.0000001 + 0.5) + Math.Sin(x);
                }
            }while(!ct.IsCancellationRequested && clock.ElapsedMilliseconds-start<active);
            int rest=100-(int)(clock.ElapsedMilliseconds-start);
            if(rest>0)ct.WaitHandle.WaitOne(rest);
        }
        GC.KeepAlive(acc); GC.KeepAlive(x);
    }

    public static async Task<StressResult> RunAsync(TimeSpan duration, IProgress<StressSample> progress, CancellationToken ct,bool gradual=true,bool curve=false, double? preparedClock=null)
    {

        double limitC=StopLimit(curve);
        double? Temperature()=>curve?AsusAcpi.Instance?.CpuTempC():TemperatureService.ReadCelsius();

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock(TestLock)
        {
            if(currentTest!=null)throw new InvalidOperationException("A stress test is already running.");
            if(ThermalGuard.Active)return new StressResult("Test not started –","the temperature guard is limiting the CPU (boost off, lower top speed). Release it from the undervolt page, then try again",false,new());
            currentTest=stop;
            heatStop=null;
        }
        var threads = new List<Thread>();
        var samples = new List<StressSample>();
        string stoppedBy = "";
        try
        {
            if(ct.IsCancellationRequested)return new StressResult("Test stopped","Stopped by you.",false,samples);
            double baseMhz = preparedClock ?? await PrepareClock(stop.Token, _ => { });
            var initial=await CheckSensor("CPU temperature sensor",Temperature,TimeSpan.FromSeconds(5),stop.Token);
            if(curve&&!CurveTrial.OnAc)return new StressResult("Test stopped","AC power disconnected.",false,samples);
            limitC=Math.Min(limitC,StopLimit(curve));
            if(initial==null||!double.IsFinite(initial.Value)||initial<=0||initial>=Math.Min(curve?75:limitC,limitC))return new StressResult("Test not started",initial==null?"Temperature sensor unavailable.":"Let the laptop cool down first.",false,samples);
            if(ct.IsCancellationRequested)return new StressResult("Test stopped","Stopped by you.",false,samples);
            stop.Token.ThrowIfCancellationRequested();
            var clock=System.Diagnostics.Stopwatch.StartNew();
            stop.CancelAfter(TimeSpan.FromSeconds(8));
            for (int i = 0; i < Environment.ProcessorCount; i++)
            {
                var t = new Thread(() => Burn(stop.Token,clock,gradual)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "PCOptimizer stress " + i };
                threads.Add(t); t.Start();
            }
            // Under full load Windows' performance counters occasionally answer late. One slow reading is skipped;
            // the query that is still running is reused instead of starting another. Several in a row stop the test.
            Task<(double load,double perf,double limit)>? pendingCounters=null;
            int counterMisses=0,tempMisses=0;
            while (clock.Elapsed < duration && !stop.IsCancellationRequested)
            {
                try { await Task.Delay(1000, stop.Token); } catch (OperationCanceledException) { break; }
                if(curve&&!CurveTrial.OnAc){stoppedBy="AC power disconnected.";break;}
                pendingCounters??=Task.Run(Counters);
                var counters=pendingCounters.WaitAsync(TimeSpan.FromSeconds(3),stop.Token);
                double? temp;
                try{temp=await Task.Run(Temperature).WaitAsync(TimeSpan.FromSeconds(3),stop.Token);tempMisses=0;}
                catch(TimeoutException)
                {
                    if(++tempMisses>=2){stoppedBy="CPU temperature reading timed out twice in a row. No comparison was made.";break;}
                    stop.CancelAfter(TimeSpan.FromSeconds(8));continue;
                }
                if(temp==null||!double.IsFinite(temp.Value)||temp<=0){stoppedBy="Stopped because temperature readings are unavailable.";break;}
                limitC=Math.Min(limitC,StopLimit(curve));
                if (temp >= limitC)
                {
                    stop.Cancel();
                    stoppedBy=$"CPU reached {temp:0.#} °C (stop threshold {limitC:0} °C). Let the laptop cool. No comparison saved.";
                    break;
                }
                double load,perf,limit;
                try{(load,perf,limit)=await counters;pendingCounters=null;counterMisses=0;}
                catch(TimeoutException)
                {
                    if(++counterMisses>=4){stoppedBy="Windows CPU performance readings stopped answering. No comparison was made.";break;}
                    stop.CancelAfter(TimeSpan.FromSeconds(8));continue;
                }
                catch(Exception){pendingCounters=null;if(++counterMisses>=4){stoppedBy="Windows CPU performance readings failed. No comparison was made.";break;}continue;}
                if (perf <= 0 || !double.IsFinite(perf)) { stoppedBy="Windows lost CPU clock readings. No comparison was made."; break; }
                var smp = new StressSample((int)(clock.Elapsed).TotalSeconds, load, baseMhz * perf / 100.0, limit, temp);
                samples.Add(smp);
                progress.Report(smp);
                stop.CancelAfter(TimeSpan.FromSeconds(8));

            }
            if (stop.IsCancellationRequested && stoppedBy.Length == 0) stoppedBy = ct.IsCancellationRequested?"Stopped by you.":"Test timed out.";
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested){stoppedBy=ct.IsCancellationRequested?"Stopped by you.":"Test timed out.";}
        catch(TimeoutException ex){stoppedBy=ex.Message;}
        catch(InvalidOperationException ex){stoppedBy=ex.Message;}
        finally
        {
            stop.Cancel();
            await Task.Run(()=>{foreach (var t in threads)t.Join(2000);});
            lock(TestLock)
            {
                if(heatStop!=null)stoppedBy=heatStop;
                currentTest=null;
                heatStop=null;
            }
        }
        if(stoppedBy.Length>0)return new StressResult("Test stopped",stoppedBy,false,samples);
        if(samples.Any(s=>s.Mhz<=0||!double.IsFinite(s.Mhz)))return new StressResult("Incomplete test","Clock readings unavailable.",false,samples);
        if(!gradual)return Analyse(samples,stoppedBy);
        var steady=samples.Where(x=>x.Second>40).ToList();
        var result=Analyse(steady,stoppedBy);
        return result with { Samples=samples, Details="Gradual start. Analysis excludes the first 40 seconds. "+result.Details };
    }

    private static StressResult Analyse(List<StressSample> s, string stoppedBy)
    {
        if (s.Count < 10) return new StressResult("Too short to tell – run it for at least a minute.", stoppedBy, false, s);
        bool onBattery = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline;
        double peak = s.Take(Math.Min(20, s.Count)).Max(x => x.Mhz);
        var tail = s.Skip(s.Count / 2).ToList();                 // the sustained part
        double sustained = tail.Average(x => x.Mhz);
        double drop = peak > 0 ? 1 - sustained / peak : 0;
        double load = tail.Average(x => x.Load);
        var temps = s.Where(x => x.TempC.HasValue).Select(x => x.TempC!.Value).ToList();
        double? maxT = temps.Count > 0 ? temps.Max() : null;
        double? tailT = tail.Any(x => x.TempC.HasValue) ? tail.Where(x => x.TempC.HasValue).Average(x => x.TempC!.Value) : null;
        int limited = s.Count(x => x.PerfLimit < 99);
        double limitedShare = (double)limited / s.Count;
        double minLimit = s.Min(x => x.PerfLimit);

        string details =
            $"Clock: {peak / 1000:0.00} GHz at the start → {sustained / 1000:0.00} GHz sustained ({drop:P0} lower). " +
            $"Load {load:0} %. " +
            (maxT is { } mt ? $"Temperature: up to {mt:0} °C (average {tailT:0} °C in the second half). " : "Temperature: not readable on this PC. ") +
            $"Windows reported the CPU as limited for {limited} of {s.Count} s (lowest 'performance limit' {minLimit:0} %). " +
            (onBattery ? "⚠ On battery – laptops cut CPU power on battery; plug in for a real result. " : "") + stoppedBy;

        bool clocksDropped = drop > 0.10 || limitedShare > 0.25;
        bool hot = maxT >= 90;
        string verdict;
        bool throttled;
        if (load < 85)
        {
            verdict = "⚠ The CPU wasn't fully loaded – another app or Windows' power settings held it back, so this run can't judge throttling.";
            throttled = false;
        }
        else if (clocksDropped && hot)
        {
            verdict = $"🔥 Thermal throttling: the CPU got hot ({maxT:0} °C) and slowed down {drop:P0}. Try a stronger fan mode (Turbo / Performance), " +
                      "a cooling pad, clean the vents – or a lower power mode if quiet matters more.";
            throttled = true;
        }
        else if (clocksDropped)
        {
            verdict = $"⚡ Power-limited: the CPU slowed down {drop:P0} although it wasn't too hot" + (maxT is { } t2 ? $" ({t2:0} °C)" : "") +
                      ". That's the laptop's power limit (normal in Silent / Balanced modes or on battery). Performance / Turbo mode and the charger raise it.";
            throttled = true;
        }
        else
        {
            verdict = $"No sustained clock drop detected in the measured interval ({sustained / 1000:0.00} GHz).";
            throttled = false;
        }
        return new StressResult(verdict, details, throttled, s,load>=85);
    }
}
