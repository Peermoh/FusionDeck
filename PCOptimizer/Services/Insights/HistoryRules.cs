using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PCOptimizer.Services;

/// <summary>
/// Insight rules over what FusionDeck already keeps on this PC (PC history, battery log, traffic minutes, connection
/// tests, undervolt history, idle file review) and a few local Windows readings (wake events, camera use, start-up list).
/// </summary>
internal static partial class InsightEngine
{
    // ---------- kept CPU offset not proven stable ----------
    static Insight? UndervoltRisk()
    {
        int kept=S.CurveKeptOffset;
        if(kept>=0)return null;
        var evidence=new List<string>();
        if(CurveTrial.UnsafeOffset is int bad&&kept<=bad)
            evidence.Add($"Offset {bad} was marked unstable (Windows or FusionDeck stopped while it was being tested); kept offset is {kept}");
        var last=UndervoltHistory.Load().FirstOrDefault(e=>e.Title.StartsWith($"Offset {kept} ",StringComparison.Ordinal));
        if(last!=null&&last.Report.Contains("The clock dropped during the trial",StringComparison.Ordinal))
            evidence.Add($"{last.At:yyyy-MM-dd HH:mm}   last test of offset {kept}: the clock dropped during the trial");
        if(evidence.Count==0)return null;
        return new("undervolt",$"Kept CPU offset {kept} may not be stable",
            "An unstable undervolt causes freezes, crashes or app errors. A milder offset (3 to 5 steps less negative) is safer; CPU undervolt lets you test or change it and asks first.",
            evidence.ToArray(),"curve","Open CPU undervolt","speed","CPU undervolt",HueBad,InsightLevel.Important,last?.At??DateTime.Now);
    }

    // ---------- memory often full ----------
    static Insight? MemoryPressure()
    {
        // sample the big processes now (working set over 1 GB), keep the last 8 samples
        var big=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        foreach(var p in Process.GetProcesses())
            using(p)
                try{long ws=p.WorkingSet64;if(ws>1L<<30&&(!big.TryGetValue(p.ProcessName,out var had)||ws>had))big[p.ProcessName]=ws;}catch{}
        var samples=InsightWatch.With(d=>{
            d.Memory.Add(new(DateTime.Now,big));
            if(d.Memory.Count>8)d.Memory.RemoveRange(0,d.Memory.Count-8);
            return d.Memory.ToList();
        });
        var evidence=new List<string>();
        DateTime at=DateTime.Now;
        if(samples.Count>=4)
            foreach(var name in samples.SelectMany(s=>s.Big.Where(kv=>kv.Value>2L<<30).Select(kv=>kv.Key)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var hits=samples.Where(s=>s.Big.TryGetValue(name,out var b)&&b>2L<<30).ToList();
                if(hits.Count>=4)evidence.Add($"{name}: over 2 GB at {hits.Count} of the last {samples.Count} checks (up to {Helpers.Format.Bytes(hits.Max(s=>s.Big[name]))})");
            }
        if(S.HistoryEnabled)
        {
            var frames=Frames().Where(f=>f.At>=DateTime.Now.AddDays(-3)).OrderBy(f=>f.At).ToArray();
            DateTime? start=null,prev=null;TimeSpan best=TimeSpan.Zero;DateTime bestStart=default;
            foreach(var f in frames)
            {
                if(f.Ram>=85&&start!=null&&prev!=null&&f.At-prev.Value<=TimeSpan.FromMinutes(3)){}
                else if(f.Ram>=85)start=f.At;
                else start=null;
                prev=f.At;
                if(start!=null&&f.At-start.Value>best){best=f.At-start.Value;bestStart=start.Value;}
            }
            if(best>=TimeSpan.FromMinutes(60)){evidence.Insert(0,$"{bestStart:yyyy-MM-dd HH:mm}: memory 85 % or more used for {best.TotalMinutes:0} minutes in a row");at=bestStart+best;}
        }
        else if(samples.Count<4)throw new CantCheck("PC history is off and too few memory checks so far");
        if(evidence.Count==0)return null;
        return new("memory","Memory is often nearly full",
            "When memory fills up Windows starts using the drive instead, and everything slows down. Memory usage shows which apps hold the most; close or restart the big ones.",
            evidence.Take(6).ToArray(),"memory","Open Memory usage","speed","Memory usage",HueWarn,InsightLevel.Worth,at);
    }

    // ---------- battery wearing out ----------
    static Insight? BatteryWear()
    {
        var b=BatteryHealth.Read();
        if(!b.Present)throw new CantCheck("this PC has no battery");
        if(b.HealthPercent is not double health)throw new CantCheck("the battery doesn't report its capacity");
        var evidence=new List<string>{$"Now: {health:0} % of design capacity ({b.FullMWh:N0} of {b.DesignMWh:N0} mWh)"+(b.Cycles is int c?$", {c} charge cycles":"")};
        bool found=health<80;
        var months=Observations.Load<Reports.Point>("MonthlyCapacity").Where(p=>p.Health!=null).OrderBy(p=>p.At).ToList();
        var old=months.LastOrDefault(p=>DateTime.Now-p.At>=TimeSpan.FromDays(60)&&DateTime.Now-p.At<=TimeSpan.FromDays(100));
        if(old?.Health is double was)
        {
            double perMonth=(was-health)/((DateTime.Now-old.At).TotalDays/30.4);
            evidence.Add($"{old.At:MMM yyyy}: {was:0} %  →  now {health:0} %  ({perMonth:0.0} points a month)");
            if(perMonth>=2)found=true;
        }
        if(!found)return null;
        return new("battery",health<80?$"Battery health is {health:0} %":"Battery is wearing faster than usual",
            "The battery holds less charge than when new. Heat and staying at 100 % wear it fastest; Battery health shows the full report and a charge limit can slow it down.",
            evidence.ToArray(),"battery","Open Battery health","battery","Battery health",HueWarn,InsightLevel.Worth,DateTime.Now);
    }

    // ---------- wakes at night / short sleeps (same reading as "What woke my PC?") ----------
    static (DateTime At,WakeReport.Result R)? wakeCache;
    static readonly object wakeGate=new();
    static WakeReport.Result WakeData()
    {
        if(!Monitor.TryEnter(wakeGate,TimeSpan.FromSeconds(5)))throw new CantCheck("the wake history is still being read");
        try
        {
            if(wakeCache is {} c&&DateTime.Now-c.At<TimeSpan.FromMinutes(10))return c.R;
            var r=WakeReport.Read().GetAwaiter().GetResult();
            if(r.Wakes.Count==0&&r.WakesError!=null)throw new CantCheck("the wake history couldn't be read");
            wakeCache=(DateTime.Now,r);return r;
        }
        finally{Monitor.Exit(wakeGate);}
    }
    static bool ByUser(string source)=>Regex.IsMatch(source,@"power button|lid|keyboard|mouse|touch|input|pen|fingerprint",RegexOptions.IgnoreCase);
    static string SourceText(string s)=>s.Length>0?s:"no reason recorded by Windows";
    static Insight? NightWakes()
    {
        var since=DateTime.Now.AddDays(-7);
        var night=WakeData().Wakes.Where(w=>w.At>=since&&w.At.Hour<6&&!ByUser(w.Source)).ToList();
        if(night.Count<3)return null;
        var common=night.GroupBy(w=>SourceText(w.Source)).OrderByDescending(g=>g.Count()).First();
        var evidence=new List<string>{$"Most common reason: {common.Key} ({common.Count()} of {night.Count})"};
        evidence.AddRange(night.Take(6).Select(w=>$"{w.At:yyyy-MM-dd HH:mm}   {w.Kind}   woken by {SourceText(w.Source)}"));
        return new("nightwake",$"Your PC woke up {night.Count} times at night this week",
            "Something woke the PC between midnight and 6 am, which drains the battery and can make a laptop warm in a bag. What woke my PC? shows the cause and lets you stop a device or timer from waking it.",
            evidence.ToArray(),"moon","Open What woke my PC?","battery","What woke my PC?",HueWarn,InsightLevel.Worth,night[0].At);
    }
    static Insight? ShortSleeps()
    {
        var since=DateTime.Now.AddDays(-7);
        var shortOnes=WakeData().Wakes.Where(w=>w.At>=since&&w.Asleep is {} a&&a<TimeSpan.FromMinutes(5)&&!ByUser(w.Source)).ToList();
        if(shortOnes.Count<5)return null;
        var common=shortOnes.GroupBy(w=>SourceText(w.Source)).OrderByDescending(g=>g.Count()).First();
        var evidence=new List<string>{$"Most common reason: {common.Key} ({common.Count()} of {shortOnes.Count})"};
        evidence.AddRange(shortOnes.Take(6).Select(w=>$"{w.At:yyyy-MM-dd HH:mm}   asleep {w.Asleep!.Value.TotalMinutes:0.#} min   woken by {SourceText(w.Source)}"));
        return new("shortsleep",$"The PC woke up minutes after sleeping {shortOnes.Count} times",
            "Something keeps waking the PC soon after it goes to sleep – often a network adapter, a mouse or a wake timer. What woke my PC? shows which.",
            evidence.ToArray(),"moon","Open What woke my PC?","battery","What woke my PC?",HueWarn,InsightLevel.Worth,shortOnes[0].At);
    }

    // ---------- unusual upload (Live traffic history, read from its saved file) ----------
    static Insight? UploadSpike()
    {
        var path=Path.Combine(AppSettings.Folder,"TrafficMinutes.json");
        if(!File.Exists(path))throw new CantCheck("Live traffic hasn't recorded anything yet");
        var minutes=(JsonSerializer.Deserialize<List<TrafficHistory.Minute>>(File.ReadAllText(path))??[]).Where(m=>m?.Apps!=null).ToList();
        var today=DateTime.Today;
        var earlierDays=minutes.Select(m=>m.At.Date).Where(d=>d<today&&d>=today.AddDays(-7)).Distinct().Count();
        if(earlierDays<2)throw new CantCheck("needs 2 earlier days of Live traffic history");
        var up=new Dictionary<string,(double Today,double Before)>(StringComparer.OrdinalIgnoreCase);
        foreach(var m in minutes)
        {
            if(m.At.Date<today.AddDays(-7))continue;
            foreach(var (proc,v) in m.Apps)
            {
                if(v==null||v.Length<2)continue;
                var app=TrafficHistory.AppOf(proc);
                var x=up.GetValueOrDefault(app);
                up[app]=m.At.Date==today?(x.Today+v[1],x.Before):(x.Today,x.Before+v[1]);
            }
        }
        var hits=up.Select(kv=>(App:kv.Key,kv.Value.Today,Avg:kv.Value.Before/earlierDays))
            .Where(a=>a.Today>500*1024&&a.Today>5*a.Avg).OrderByDescending(a=>a.Today).ToList();
        if(hits.Count==0)return null;
        return new("upload",$"{hits[0].App} uploaded {TrafficHistory.Size(hits[0].Today)} today",
            "Much more than usual left this PC today. It may be a backup or a cloud sync – or something you didn't expect. Live traffic shows when and to where.",
            hits.Take(5).Select(a=>$"{a.App}: {TrafficHistory.Size(a.Today)} uploaded today; daily average {TrafficHistory.Size(a.Avg)} over the {earlierDays} earlier days recorded").ToArray(),
            "signal","Open Live traffic","connections","Live traffic",HueWarn,InsightLevel.Worth,DateTime.Now);
    }

    // ---------- connection getting worse (Wi-Fi doctor tests) ----------
    static double Median(IEnumerable<double> v){var a=v.OrderBy(x=>x).ToArray();return a.Length==0?0:a.Length%2==1?a[a.Length/2]:(a[a.Length/2-1]+a[a.Length/2])/2;}
    static Insight? ConnectionWorse()
    {
        var runs=PingHistory.Load();
        if(runs.Count<6)throw new CantCheck($"needs 6 connection tests (Wi-Fi doctor), {runs.Count} so far");
        var last=runs.Take(3).ToList();var before=runs.Skip(3).ToList();
        double mNetAvg=Median(before.Where(r=>r.NetAvg!=null).Select(r=>r.NetAvg!.Value)),mNetPeak=Median(before.Where(r=>r.NetPeak!=null).Select(r=>(double)r.NetPeak!.Value));
        double mRouterAvg=Median(before.Where(r=>r.RouterAvg!=null).Select(r=>r.RouterAvg!.Value)),mRouterPeak=Median(before.Where(r=>r.RouterPeak!=null).Select(r=>(double)r.RouterPeak!.Value));
        double mNetRep=Median(before.Select(r=>(double)r.NetReplies)),mRouterRep=Median(before.Select(r=>(double)r.RouterReplies));
        static bool Worse(double? now,double median)=>now==null||(now>median*1.5&&now>median+20);
        bool RouterWorse(PingHistory.Run r)=>Worse(r.RouterAvg,mRouterAvg)||Worse(r.RouterPeak,mRouterPeak)||r.RouterReplies<=mRouterRep-2;
        bool NetWorse(PingHistory.Run r)=>Worse(r.NetAvg,mNetAvg)||Worse(r.NetPeak,mNetPeak)||r.NetReplies<=mNetRep-2;
        if(!last.All(r=>RouterWorse(r)||NetWorse(r)))return null;
        bool home=last.All(RouterWorse);
        static string Ms(double? v)=>v is {} x?$"{x:0} ms":"no reply";
        var evidence=last.Select(r=>$"{r.At:yyyy-MM-dd HH:mm}   router {Ms(r.RouterAvg)} avg, {r.RouterReplies}/10 replies   ·   internet {Ms(r.NetAvg)} avg, worst {Ms(r.NetPeak)}, {r.NetReplies}/10").ToList();
        evidence.Add($"Earlier {before.Count} tests (middle value): router {mRouterAvg:0} ms, internet {mNetAvg:0} ms avg, worst {mNetPeak:0} ms");
        return new("ping","Your connection is getting worse",
            home?"The delay already starts between this PC and your router – so the problem is inside your home: Wi-Fi signal, interference or the router. Test beside the router to compare."
                :"Your router answers as before but the internet doesn't – so the problem is beyond your router: the internet line or provider. Retest later, and contact the provider if it lasts.",
            evidence.ToArray(),"wifi","Open Wi-Fi doctor","connections","Wi-Fi doctor",HueWarn,InsightLevel.Worth,last[0].At);
    }

    // ---------- camera or microphone used at night ----------
    static Insight? NightAccess()
    {
        var uses=WindowsReadings.Access();
        var since=DateTime.Now.AddDays(-7);
        var hits=new List<string>();DateTime at=default;
        InsightWatch.With(d=>{
            foreach(var (app,start,_) in uses)
            {
                var seen=d.Access.TryGetValue(app,out var l)?l:d.Access[app]=new();
                var earlier=seen.Where(t=>t<start).ToList();
                if(start>=since&&start.Hour<6&&earlier.Count(t=>t.Hour<6)<2)
                {
                    hits.Add($"{start:yyyy-MM-dd HH:mm}   {app.Replace("   /   "," · ")}   (earlier uses seen: {earlier.Count}, at night: {earlier.Count(t=>t.Hour<6)})");
                    if(start>at)at=start;
                }
                if(!seen.Contains(start)){seen.Add(start);seen.Sort();if(seen.Count>30)seen.RemoveRange(0,seen.Count-30);}
            }
            return 0;
        });
        if(hits.Count==0)return null;
        return new("camera","Camera or microphone used at night",
            "An app used the camera or microphone between midnight and 6 am, which it doesn't usually do. If you weren't using it then, look at Camera & microphone and block the app.",
            hits.Take(6).ToArray(),"camera","Open Camera & microphone","protect","Camera & microphone",HueWarn,InsightLevel.Worth,at);
    }

    // ---------- many start-up apps ----------
    static Insight? ManyStartups()
    {
        var items=StartupManager.GetItems();
        var on=items.Where(i=>i.IsEnabled).ToList();
        if(on.Count<=15)return null;
        return new("startups",$"{on.Count} apps start with Windows",
            "Every app that starts with Windows makes the PC slower to be ready after you sign in and uses memory in the background. Turn off the ones you don't need straight away – turning one off never uninstalls it.",
            [$"{on.Count} of {items.Count} start-up entries are switched on",string.Join(", ",on.Take(10).Select(i=>i.Name))+(on.Count>10?$" and {on.Count-10} more":"")],
            "rocket","Open Start-up apps","speed","Startup apps","#F26B0F",InsightLevel.Worth,DateTime.Now);
    }

    // ---------- big files not touched for a year (idle file review results) ----------
    static Insight? BigOldFiles()
    {
        var prefs=IdleFileReview.Current;
        if(!prefs.Enabled&&prefs.LastRunUtc==default)throw new CantCheck("the idle file review is off (Maintenance › Large files)");
        var files=IdleFileReview.Load(false,prefs.Root)??throw new CantCheck("the idle file review hasn't finished a scan yet");
        var old=files.Where(f=>f.Size>1L<<30&&f.Modified<DateTime.Now.AddDays(-365)).OrderByDescending(f=>f.Size).ToList();
        if(old.Count==0)return null;
        return new("oldfiles",$"{old.Count} big file{(old.Count>1?"s":"")} untouched for a year ({Helpers.Format.Bytes(old.Sum(f=>f.Size))})",
            "These files are over 1 GB and haven't changed for more than a year. Move them to an external drive or delete the ones you don't need; Large files shows them and asks before deleting anything.",
            old.Take(6).Select(f=>$"{Helpers.Format.Bytes(f.Size),9}   changed {f.Modified:yyyy-MM-dd}   {f.Path}").ToArray(),
            "file","Open Large files","care","Large files","#7FB800",InsightLevel.Info,DateTime.Now);
    }
}
