using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace PCOptimizer.Services;

/// <summary>
/// The background watch behind Insights. Every rule runs on its own schedule (cheap file reads every 15 minutes,
/// event-log and WMI reads every 1–6 hours) on one low-priority background thread, and only while the PC isn't busy
/// (skipped while the processor is over 40 % busy, or on battery under 30 %). Results are saved to
/// %LocalAppData%\PCOptimizer\insights-cache.json with the time each rule was checked, so the Home card and the
/// Insights page read them instantly and never wait for a check. Nothing is changed and nothing goes online.
/// </summary>
internal static class InsightWatch
{
    internal enum CheckState { Waiting, Ok, Found, Failed, Off }

    /// <summary>One line of the Checks list: rule id, plain name, when it last ran and what it found.
    /// Result is "OK", "Found", "Couldn't check: reason", "Not checked yet" or "Off".</summary>
    internal sealed record CheckStatus(string Id,string Name,string Explain,DateTime? CheckedAt,CheckState State,string Result,string? Reason,int EveryMinutes);

    internal sealed class Entry
    {
        public DateTime CheckedAt { get; set; }
        public CheckState State { get; set; }
        public string? Reason { get; set; }
        public Insight? Found { get; set; }
    }
    /// <summary>Processes using more than 1 GB at one memory check (name → bytes).</summary>
    internal sealed record MemorySample(DateTime At,Dictionary<string,long> Big);
    internal sealed class CacheFile
    {
        public Dictionary<string,Entry> Rules { get; set; } = new();
        public List<MemorySample> Memory { get; set; } = new();
        /// <summary>Camera / microphone start times seen per app, so "at night, unusually" can be judged.</summary>
        public Dictionary<string,List<DateTime>> Access { get; set; } = new();
        /// <summary>When the watch first saw Windows waiting for a restart (null when no restart is pending).</summary>
        public DateTime? RestartSeen { get; set; }
        public DateTime? LastRun { get; set; }
    }

    static readonly string FilePath=Path.Combine(AppSettings.Folder,"insights-cache.json");
    static readonly object gate=new();
    static CacheFile data=new();
    static Dispatcher? ui;
    static Thread? thread;
    static CancellationTokenSource? cts;
    static readonly AutoResetEvent wake=new(false);
    static int forceAll;
    static readonly HashSet<string> poked=new();
    static readonly List<TaskCompletionSource> waiters=new();
    static string signature="";

    /// <summary>True while checks are running (for a "Checking…" progress bar).</summary>
    internal static bool Running { get; private set; }
    /// <summary>Checks done / total in the current run.</summary>
    internal static (int Done,int Total) Progress { get; private set; }
    /// <summary>Set when a scheduled run was put off because the PC was busy (e.g. "PC busy (CPU 63 %)"); null otherwise.</summary>
    internal static string? Waiting { get; private set; }
    /// <summary>Raised on the UI thread whenever a check finishes, a run starts or ends, or a run is put off.</summary>
    internal static event Action? StatusChanged;

    // ---------- start / stop ----------
    internal static void Start()
    {
        if(thread!=null)return;
        ui=Application.Current?.Dispatcher;
        Load();
        try{signature=Signature();}catch{signature="";}
        cts=new CancellationTokenSource();
        thread=new Thread(()=>Loop(cts.Token)){IsBackground=true,Priority=ThreadPriority.Lowest,Name="FusionDeck insight watch"};
        thread.Start();
    }
    internal static void Stop()
    {
        try{cts?.Cancel();wake.Set();}catch{}
        Save();
    }

    /// <summary>Runs every rule that is on now (in the background, even if the PC is busy) and completes when done.</summary>
    internal static Task CheckNow()
    {
        if(thread==null)Start();
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(gate)waiters.Add(done);
        Interlocked.Exchange(ref forceAll,1);
        wake.Set();
        return done.Task;
    }
    /// <summary>Re-checks these rules soon (cheap ones, e.g. after a new start-up app appears or a rule is switched on).</summary>
    internal static void Poke(params string[] ids)
    {
        lock(gate)foreach(var id in ids)poked.Add(id);
        wake.Set();
    }

    // ---------- reading results (UI thread, instant) ----------
    internal static List<Insight> Findings()
    {
        lock(gate)
            return InsightEngine.Rules.Select(r=>data.Rules.TryGetValue(r.Id,out var e)&&e.State==CheckState.Found?e.Found:null).OfType<Insight>().ToList();
    }
    internal static List<CheckStatus> Status
    {
        get
        {
            var list=new List<CheckStatus>();
            lock(gate)
                foreach(var r in InsightEngine.Rules)
                {
                    data.Rules.TryGetValue(r.Id,out var e);
                    if(!InsightEngine.IsOn(r.Id))list.Add(new(r.Id,r.Name,r.Explain,e?.CheckedAt,CheckState.Off,"Off",null,r.Minutes));
                    else if(e==null)list.Add(new(r.Id,r.Name,r.Explain,null,CheckState.Waiting,"Not checked yet",null,r.Minutes));
                    else list.Add(new(r.Id,r.Name,r.Explain,e.CheckedAt,e.State,e.State switch{CheckState.Ok=>"OK",CheckState.Found=>"Found",CheckState.Failed=>"Couldn't check: "+e.Reason,_=>"Not checked yet"},e.Reason,r.Minutes));
                }
            return list;
        }
    }
    /// <summary>Counts for a summary line: checks that ran (on and checked), passed, found something, couldn't check; and when the last run ended.</summary>
    internal static (int Ran,int Ok,int Found,int Failed,int On,DateTime? Last) Counts()
    {
        var s=Status.Where(x=>x.State!=CheckState.Off).ToList();
        DateTime? last;lock(gate)last=data.LastRun;
        return (s.Count(x=>x.State is CheckState.Ok or CheckState.Found or CheckState.Failed),s.Count(x=>x.State==CheckState.Ok),
            s.Count(x=>x.State==CheckState.Found),s.Count(x=>x.State==CheckState.Failed),s.Count,last);
    }
    /// <summary>One plain line for the Home card, e.g. "12 checks ran · all clear · last run 14:05".</summary>
    internal static string Summary()
    {
        var c=Counts();
        if(Running)return $"Checking… {Progress.Done} of {Progress.Total}";
        if(c.Ran==0)return Waiting!=null?$"First checks waiting – {Waiting}":"First checks start a minute or two after FusionDeck opens";
        string when=c.Last is {} t?(t.Date==DateTime.Today?$"last run {t:HH:mm}":$"last run {t:d MMM HH:mm}"):"";
        string what=c.Found>0?(c.Found==1?"1 thing found":$"{c.Found} things found"):c.Ok==0?"nothing could be checked":c.Failed>0?$"nothing found in {c.Ok}":"all clear";
        return string.Join(" · ",new[]{$"{c.Ran} checks ran",what,c.Failed>0?$"{c.Failed} couldn't run":"",when}.Where(x=>x.Length>0));
    }

    // ---------- shared readings the rules keep between runs (watch thread only, under the lock) ----------
    internal static T With<T>(Func<CacheFile,T> f){lock(gate)return f(data);}

    // ---------- the loop ----------
    static void Loop(CancellationToken token)
    {
        // let FusionDeck finish starting before the first checks
        if(Sleep(TimeSpan.FromSeconds(90),token))return;
        while(!token.IsCancellationRequested)
        {
            bool force=Interlocked.Exchange(ref forceAll,0)==1;
            HashSet<string> asked;
            lock(gate){asked=new(poked);poked.Clear();}
            var now=DateTime.Now;
            var due=InsightEngine.Rules.Where(r=>InsightEngine.IsOn(r.Id)&&(force||asked.Contains(r.Id)||Due(r,now))).ToList();
            if(due.Count>0)
            {
                bool scheduled=!force&&!due.All(r=>asked.Contains(r.Id));
                string? busy=scheduled?BusyReason():null;
                if(busy!=null)
                {
                    // run only what was asked for; the rest waits for a quieter moment
                    due=due.Where(r=>asked.Contains(r.Id)).ToList();
                    Waiting=busy;Raise(false);
                }
                else Waiting=null;
                if(due.Count>0)Run(due,token);
            }
            if(force)
            {
                List<TaskCompletionSource> done;
                lock(gate){done=waiters.ToList();waiters.Clear();}
                foreach(var w in done)w.TrySetResult();
            }
            if(Sleep(TimeSpan.FromMinutes(5),token))break;
        }
        lock(gate)foreach(var w in waiters)w.TrySetResult();
    }
    /// <summary>Waits, waking early for Check now / Poke. True when the watch is stopping.</summary>
    static bool Sleep(TimeSpan time,CancellationToken token)
    {
        if(token.IsCancellationRequested)return true;
        WaitHandle.WaitAny([wake,token.WaitHandle],time);
        return token.IsCancellationRequested;
    }
    static bool Due(InsightEngine.Rule r,DateTime now)
    {
        lock(gate)
        {
            if(!data.Rules.TryGetValue(r.Id,out var e))return true;
            // a rule that couldn't check tries again sooner (at most hourly)
            int minutes=e.State==CheckState.Failed?Math.Min(r.Minutes,60):r.Minutes;
            return now-e.CheckedAt>=TimeSpan.FromMinutes(minutes)||e.CheckedAt>now.AddMinutes(5);
        }
    }

    static void Run(List<InsightEngine.Rule> rules,CancellationToken token)
    {
        Running=true;Progress=(0,rules.Count);Raise(false);
        try
        {
            int done=0;
            foreach(var rule in rules)
            {
                if(token.IsCancellationRequested)break;
                var entry=RunOne(rule);
                lock(gate)data.Rules[rule.Id]=entry;
                Progress=(++done,rules.Count);
                Raise(false);
            }
        }
        finally
        {
            lock(gate)data.LastRun=DateTime.Now;
            Running=false;
            Save();
            var now=Signature();
            bool changed=now!=signature;
            signature=now;
            Raise(changed);
        }
    }

    static readonly Dictionary<string,Task<Insight?>> inFlight=new();
    static Entry RunOne(InsightEngine.Rule rule)
    {
        var entry=new Entry{CheckedAt=DateTime.Now};
        try
        {
            // never start a second copy of a check whose earlier run is still stuck waiting for Windows
            Task<Insight?> work;
            lock(inFlight)
            {
                if(inFlight.TryGetValue(rule.Id,out var stuck)&&!stuck.IsCompleted)
                    throw new InsightEngine.CantCheck("Windows still hasn't answered the previous check");
                // run on a pool thread at lowest priority so a stuck Windows reading can't hold up the other checks
                work=Task.Run(()=>{
                    var t=Thread.CurrentThread;var old=t.Priority;
                    try{t.Priority=ThreadPriority.Lowest;return rule.Check();}
                    finally{try{t.Priority=old;}catch{}}
                });
                inFlight[rule.Id]=work;
            }
            if(!work.Wait(TimeSpan.FromMinutes(2)))throw new InsightEngine.CantCheck("Windows took too long to answer");
            var found=work.Result;
            entry.State=found==null?CheckState.Ok:CheckState.Found;
            entry.Found=found==null?null:found with{At=found.At==default?DateTime.Now:found.At};
        }
        catch(Exception ex)
        {
            var e=ex is AggregateException a&&a.InnerException!=null?a.InnerException:ex;
            entry.State=CheckState.Failed;
            entry.Reason=e is InsightEngine.CantCheck?e.Message:Short(e);
        }
        return entry;
    }
    static string Short(Exception e)
    {
        string m=e switch{
            UnauthorizedAccessException=>"Windows didn't allow FusionDeck to read this",
            System.Management.ManagementException=>"Windows management (WMI) didn't answer",
            System.Diagnostics.Eventing.Reader.EventLogException=>"the Windows event log couldn't be read",
            _=>e.Message};
        m=m.Replace('\n',' ').Replace('\r',' ').Trim();
        return m.Length>140?m[..140]+"…":m;
    }

    /// <summary>The set of findings as text: when it changes, the Home card and Insights page refresh.</summary>
    static string Signature()=>string.Join("\n",Findings().Select(i=>i.Rule+"|"+i.Title+"|"+string.Join(";",i.Evidence??[])));

    static void Raise(bool findingsChanged)
    {
        var d=ui;
        if(d==null||d.HasShutdownStarted)return;
        d.BeginInvoke(()=>{
            try{StatusChanged?.Invoke();}catch{}
            if(findingsChanged)try{InsightEngine.Refresh();}catch{}
        },DispatcherPriority.Background);
    }

    // ---------- is the PC busy? ----------
    [StructLayout(LayoutKind.Sequential)] struct FileTime { public uint Low, High; public ulong Value=>((ulong)High<<32)|Low; }
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FileTime idle,out FileTime kernel,out FileTime user);
    /// <summary>Why the checks should wait (CPU over 40 %, or on battery under 30 %), or null when the PC is quiet.</summary>
    static string? BusyReason()
    {
        try
        {
            var ps=System.Windows.Forms.SystemInformation.PowerStatus;
            if(ps.PowerLineStatus==System.Windows.Forms.PowerLineStatus.Offline&&ps.BatteryLifePercent is >=0 and <0.30f)
                return $"on battery at {ps.BatteryLifePercent*100:0} %";
        }catch{}
        try
        {
            if(!GetSystemTimes(out var i1,out var k1,out var u1))return null;
            Thread.Sleep(2000);
            if(!GetSystemTimes(out var i2,out var k2,out var u2))return null;
            double idle=i2.Value-i1.Value,total=(k2.Value-k1.Value)+(u2.Value-u1.Value);   // kernel time includes idle time
            if(total<=0)return null;
            double cpu=100*(1-idle/total);
            if(cpu>40)return $"PC busy (processor {cpu:0} %)";
        }catch{}
        return null;
    }

    // ---------- cache file ----------
    static void Load()
    {
        try
        {
            if(!File.Exists(FilePath))return;
            var c=JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(FilePath));
            if(c==null)return;
            c.Rules??=new();c.Memory??=new();c.Access??=new();
            foreach(var k in c.Rules.Where(kv=>kv.Value==null||(kv.Value.State==CheckState.Found&&(kv.Value.Found==null||kv.Value.Found.Evidence==null))).Select(kv=>kv.Key).ToList())c.Rules.Remove(k);
            lock(gate)data=c;
        }
        catch{}
    }
    static void Save()
    {
        try
        {
            string json;
            lock(gate)json=JsonSerializer.Serialize(data);
            Directory.CreateDirectory(AppSettings.Folder);
            File.WriteAllText(FilePath+".tmp",json);
            File.Move(FilePath+".tmp",FilePath,true);
        }
        catch{}
    }
}
