using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace PCOptimizer.Services;

/// <summary>How much a note matters: shown in this order (most important first).</summary>
internal enum InsightLevel { Info=0, Worth=1, Important=2 }

/// <summary>One thing FusionDeck noticed: what, why (the exact log lines), the rule that fired, and one suggested tool.
/// Level and At are optional so older code (and the saved cache) keep working: At is when the newest reading behind the note happened.</summary>
internal record Insight(string Rule,string Title,string Detail,string[] Evidence,string Picture,string ActionLabel,string Group,string Tool,string Hue,
    InsightLevel Level=InsightLevel.Worth,DateTime At=default)
{
    internal string LevelText=>Level switch{InsightLevel.Important=>"Important",InsightLevel.Worth=>"Worth a look",_=>"Info"};
}

/// <summary>
/// The Insight engine: a fixed set of plain rules over the logs FusionDeck already keeps on this PC
/// (PC history, power events, fan stops, start-up watch, junk scan, cooling weeks). No AI, nothing online:
/// every note says exactly which readings made it appear, and nothing is changed until you open the tool and confirm.
/// </summary>
internal static partial class InsightEngine
{
    /// <summary>One rule. Minutes = how often the background watch runs it (cheap file reads every 15 minutes, event-log and WMI reads every 1–6 hours).</summary>
    internal record Rule(string Id,string Name,string Explain,Func<Insight?> Check,int Minutes=15);
    /// <summary>Thrown by a rule that cannot read its data; the Checks list shows "Couldn't check: reason".</summary>
    internal sealed class CantCheck(string reason):Exception(reason);
    static AppSettings S=>AppSettings.Current;
    internal static event Action? Changed;

    internal static readonly Rule[] Rules=
    [
        new("history","PC history is off","Shown while PC history is off: most other rules need its readings.",History),
        new("shutdowns","Unexpected shutdowns","2 or more times in the last 30 days that Windows restarted without shutting down cleanly (Windows events 41 and 6008), with the likely cause of each.",UnexpectedShutdowns,60),
        new("appcrash","An app keeps crashing","The same app closed unexpectedly 3 or more times in the last 14 days (Windows event 1000).",AppCrashes,60),
        new("ssd","Drive health warning","Windows reports a drive as not healthy, 90 % or more of its rated wear used, or uncorrected read/write errors.",DriveHealth,360),
        new("defender","Virus protection","Microsoft Defender real-time protection is off, or its virus definitions are more than 7 days old (skipped when another antivirus is in charge).",Defender,180),
        new("restore","No recent restore point","No Windows restore point in the last 30 days, or System Restore has none at all.",RestorePoints,360),
        new("devices","Devices with problems","1 or more devices that Windows reports with a problem code (not counting disabled or unplugged devices).",ProblemDevices,180),
        new("restart","Restart waiting","Windows has been waiting for a restart to finish updates for more than 3 days.",PendingRestart,60),
        new("uptime","Not restarted for a long time","Windows has run for more than 14 days without a restart (Fast Startup shutdowns don't count as a restart).",LongUptime,60),
        new("undervolt","Kept CPU offset not proven stable","A CPU offset is kept, and that offset (or a milder one) once crashed during a test, or its last test saw the clock drop.",UndervoltRisk,60),
        new("memory","Memory often full","Memory 85 % or more used for 60 minutes in a row in PC history (it keeps the last day), or one process using more than 2 GB at 4 or more of the last 8 checks.",MemoryPressure,15),
        new("fanwake","Fan stopped after sleep","2 or more fan stops while warm (50 °C or more) within 15 minutes after waking, in the last 14 days.",FanAfterWake),
        new("hotidle","Hot while doing little","5 or more minutes in the last day at 85 °C or more while the processor was under 20 % busy.",HotWhileIdle),
        new("fanwork","Fan working harder than before","The fan needed 20 % more speed than two weeks ago for the same load, temperature and mode.",FanWorkingHarder),
        new("battery","Battery wearing out","Battery health under 80 % of its design capacity, or losing 2 or more points a month over the last 3 months.",BatteryWear,360),
        new("charge","Kept full on the charger","Plugged in at 99–100 % for 12 hours or more of the last day, with no charge limit set.",KeptFull),
        new("nightwake","Wakes up at night","3 or more wakes between midnight and 6 am in the last 7 days that were not started by the power button, lid, keyboard or mouse.",NightWakes,180),
        new("shortsleep","Sleeps only a few minutes","5 or more times in the last 7 days the PC woke up less than 5 minutes after going to sleep.",ShortSleeps,180),
        new("upload","Unusual upload","An app uploaded more than 500 MB today and more than 5 times its daily average of the previous days (Live traffic history, needs 2 earlier days).",UploadSpike,30),
        new("ping","Connection getting worse","The last 3 connection tests were all worse than the middle value of your earlier tests (average or worst delay 1.5× and 20 ms higher, or 2 more missed replies); needs 6 tests.",ConnectionWorse,30),
        new("camera","Camera or microphone used at night","An app used the camera or microphone between midnight and 6 am in the last 7 days, and fewer than 2 of its earlier uses seen by FusionDeck were at night.",NightAccess,60),
        new("startups","Many start-up apps","More than 15 apps are switched on to start with Windows.",ManyStartups,180),
        new("startup","New start-up apps","An app added itself to start with Windows in the last 7 days.",NewStartup),
        new("space","Drive C: getting full","Less than 10 % free on drive C:, or more than 2 GB of junk found by the last scan.",LowSpace),
        new("oldfiles","Big files you haven't touched","Files over 1 GB not changed for a year, found by the idle file review.",BigOldFiles,360),
    ];

    static volatile HashSet<string>? offSnapshot;
    internal static bool IsOn(string id)=>!(offSnapshot??=new HashSet<string>(S.InsightsOff)).Contains(id);
    internal static void SetOn(string id,bool on)
    {
        S.InsightsOff.Remove(id);
        if(!on)S.InsightsOff.Add(id);
        offSnapshot=new HashSet<string>(S.InsightsOff);
        if(on)InsightWatch.Poke(id);
        S.Save();Changed?.Invoke();
    }
    internal static void NotNow(string id)
    {
        S.InsightsSnoozed[id]=DateTime.Now.AddDays(7);
        S.Save();Changed?.Invoke();
    }
    internal static void Never(string id)=>SetOn(id,false);
    internal static void Refresh()=>Changed?.Invoke();
    internal static bool Snoozed(string id)=>S.InsightsSnoozed.TryGetValue(id,out var until)&&until>DateTime.Now;

    // ---------- "Reviewed – hide until something changes" (Home card) ----------
    /// <summary>A short stable fingerprint of what a note showed (not string.GetHashCode, which changes every run).</summary>
    internal static string Signature(string text)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)),0,8);
    internal static string ReviewKey(Insight i)=>"insight:"+i.Rule;
    /// <summary>Level, title and evidence: a note that gets more serious or shows new readings counts as changed.</summary>
    internal static string Signature(Insight i)=>Signature((int)i.Level+"\n"+i.Title+"\n"+string.Join("\n",i.Evidence??[]));
    /// <summary>
    /// True while the note still shows exactly what it showed when it was marked reviewed. Stored as "signature@ticks";
    /// with <paramref name="expires"/> (important items) the mark only lasts 7 days.
    /// </summary>
    internal static bool IsReviewed(string key,string signature,bool expires=false)
    {
        if(!S.InsightsReviewed.TryGetValue(key,out var s))return false;
        int at=s.IndexOf('@');
        string sig=at<0?s:s[..at];
        if(sig!=signature)return false;
        if(!expires)return true;
        return at>0&&long.TryParse(s[(at+1)..],out var ticks)&&ticks>0&&ticks<=DateTime.MaxValue.Ticks&&new DateTime(ticks)>DateTime.Now.AddDays(-7);
    }
    internal static bool IsReviewed(Insight i)=>IsReviewed(ReviewKey(i),Signature(i),i.Level==InsightLevel.Important);
    internal static void MarkReviewed(string key,string signature){S.InsightsReviewed[key]=signature+"@"+DateTime.Now.Ticks;S.Save();Changed?.Invoke();}
    internal static void MarkReviewed(Insight i)=>MarkReviewed(ReviewKey(i),Signature(i));
    /// <summary>"Not now" for something that is not a rule (e.g. a Smart Scan result): hidden for 7 days.</summary>
    internal static void NotNowKey(string key){S.InsightsSnoozed[key]=DateTime.Now.AddDays(7);S.Save();Changed?.Invoke();}
    /// <summary>Brings hidden notes back: forgets their "reviewed" and "not now" entries.</summary>
    internal static void Unhide(IEnumerable<string> reviewKeys,IEnumerable<string> snoozeKeys)
    {
        foreach(var k in reviewKeys)S.InsightsReviewed.Remove(k);
        foreach(var k in snoozeKeys)S.InsightsSnoozed.Remove(k);
        S.Save();Changed?.Invoke();
    }

    /// <summary>
    /// Notes to show now: rules that are on, not snoozed, and whose last background check found something.
    /// Reads only the background watch's saved results (never the logs), so it is instant and safe on the UI thread.
    /// Most important first, then newest.
    /// </summary>
    internal static List<Insight> Current()
    {
        var list=new List<Insight>();
        foreach(var found in InsightWatch.Findings())
        {
            if(!IsOn(found.Rule)||Snoozed(found.Rule))continue;
            list.Add(found);
        }
        return list.OrderByDescending(i=>i.Level).ThenByDescending(i=>i.At).ToList();
    }

    // ---------- start-up watch keeps a short list so the rule can see it later ----------
    static bool started;
    internal static void Start()
    {
        if(started)return;
        started=true;
        StartupWatch.NewEntries+=names=>{
            foreach(var name in names)Reports.Append("StartupNew",$"{DateTime.Now:yyyy-MM-dd HH:mm}   {name}",40);
            InsightWatch.Poke("startup","startups");
        };
    }

    // ---------- reading the logs ----------
    static Observations.Frame[] Frames()=>Observations.Load<Observations.Frame>("PcTimeline");
    static void NeedHistory(){if(!S.HistoryEnabled)throw new CantCheck("PC history is off");}
    static DateTime? Stamp(string line,int length)
    {
        if(line.Length<length)return null;
        return DateTime.TryParseExact(line[..length],length==16?"yyyy-MM-dd HH:mm":"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var t)?t:null;
    }
    /// <summary>Wake-up times from the power log ("{time:g}   Resume   /   AC …", written in this PC's own date format).</summary>
    static List<DateTime> Wakes()
    {
        var list=new List<DateTime>();
        foreach(var line in Reports.Read("Supply"))
        {
            int at=line.IndexOf("   Resume",StringComparison.Ordinal);
            if(at>0&&DateTime.TryParse(line[..at],CultureInfo.CurrentCulture,DateTimeStyles.None,out var t))list.Add(t);
        }
        return list;
    }

    // ---------- the rules ----------
    static Insight? History()=>S.HistoryEnabled?null:new("history","Let FusionDeck notice things for you",
        "PC history is off, so FusionDeck can't spot patterns like a fan that stops after sleep or a battery kept at 100 %. It keeps one reading a minute on this PC only.",
        ["PC history: off"],"bulb","Open PC history","insight","page:kitreports","#F59F00",InsightLevel.Info);

    static Insight? FanAfterWake()
    {
        if(AsusAcpi.Instance==null)throw new CantCheck("this PC's fan speed can't be read");
        var wakes=Wakes();
        if(wakes.Count==0)return null;
        var since=DateTime.Now.AddDays(-14);
        var hits=new List<string>();
        foreach(var line in Reports.Read("FanStops"))
        {
            if(Stamp(line,19) is not {} t||t<since)continue;
            var wake=wakes.Where(w=>w<=t&&t-w<=TimeSpan.FromMinutes(15)).DefaultIfEmpty(DateTime.MinValue).Max();
            if(wake==DateTime.MinValue)continue;
            hits.Add($"{line.Trim()}   ({(t-wake).TotalMinutes:0} min after waking at {wake:t})");
        }
        if(hits.Count<2)return null;
        return new("fanwake",$"The fan stopped after sleep {hits.Count} times",
            S.FanWakeCheck?"The fan wake-up check is on: after sleep FusionDeck looks at the fan once and re-applies your fan mode if it is stopped while warm."
                :"After waking, the fan stayed at 0 RPM while the processor was warm. A fan wake-up check can look once after each wake and re-apply your own fan mode if that happens.",
            hits.Take(6).ToArray(),"fan",S.FanWakeCheck?"Open Fan control":"Turn on fan wake-up check","cooling","Fan control","#1C8ED6",InsightLevel.Worth,DateTime.Now);
    }

    static Insight? HotWhileIdle()
    {
        NeedHistory();
        var since=DateTime.Now.AddDays(-1);
        var hot=Frames().Where(f=>f.At>=since&&f.Cpu<20&&f.Temp is >=85 and <120).ToArray();
        if(hot.Length<5)return null;
        return new("hotidle",$"Hot while doing little ({hot.Length} minutes today)",
            "The processor reached 85 °C or more while it was less than 20 % busy. That often means dust in the vents, a blocked air intake (bed, sofa) or a background app. Check what is running and keep the vents clear.",
            hot.OrderByDescending(f=>f.Temp).Take(5).Select(f=>$"{f.At:g}   {f.Temp:0} °C   CPU {f.Cpu:0} % busy"+(f.Rpm is int r?$"   fan {r:N0} RPM":"")).ToArray(),
            "therm","Open Live sensors","cooling","Live sensors","#E03131",InsightLevel.Worth,hot.Max(f=>f.At));
    }

    static Insight? FanWorkingHarder()
    {
        var weeks=Observations.Load<Observations.Week>("CoolingWeeks");
        var lines=new List<string>();
        foreach(var g in weeks.GroupBy(x=>(x.Mode,x.Ac,x.Load,x.Heat)))
        {
            var pair=g.OrderBy(x=>x.Start).TakeLast(2).ToArray();
            if(pair.Length!=2||pair.Any(x=>x.Count<10||x.Rpm<=0))continue;
            var delta=(pair[1].Rpm/pair[0].Rpm-1)*100;
            if(delta>=20)lines.Add($"Week of {pair[0].Start:MMM d}: {pair[0].Rpm:0} RPM  →  week of {pair[1].Start:MMM d}: {pair[1].Rpm:0} RPM  (+{delta:0} %)   at CPU {pair[1].Load}–{Math.Min(100,pair[1].Load+9)} %, {pair[1].Heat}–{pair[1].Heat+4} °C");
        }
        if(lines.Count==0)return null;
        return new("fanwork","The fan works harder than two weeks ago",
            "For the same load, temperature and fan mode, the fan now spins noticeably faster. Dust building up in the cooler is the usual reason; a warmer room is another.",
            lines.Take(5).ToArray(),"fan","Open Cooling health","cooling","Cooling health","#1C8ED6",InsightLevel.Worth,DateTime.Now);
    }

    static Insight? KeptFull()
    {
        if(S.BatteryChargeLimit is >0 and <100)return null;
        NeedHistory();
        var since=DateTime.Now.AddDays(-1);
        var frames=Frames().Where(f=>f.At>=since&&f.Charge!=null).ToArray();
        var full=frames.Where(f=>f.Ac&&f.Charge>=99).ToArray();
        if(full.Length<12*60)return null;   // one reading a minute
        return new("charge","Your battery sits at 100 % on the charger",
            $"It was plugged in and full for about {full.Length/60} hours of the last day. Keeping a battery at 100 % wears it faster; an 80 % charge limit is kinder when the laptop mostly stays plugged in.",
            [$"{full.Length:N0} of {frames.Length:N0} readings in the last day: plugged in at 99–100 %","Charge limit: not set"],
            "battery","Open Battery controls","battery","Battery controls","#1F9D55",InsightLevel.Info,full.Max(f=>f.At));
    }

    static Insight? NewStartup()
    {
        var since=DateTime.Now.AddDays(-7);
        var lines=Reports.Read("StartupNew").Where(l=>Stamp(l,16) is {} t&&t>=since).ToArray();
        if(lines.Length==0)return null;
        return new("startup",lines.Length==1?"A new app starts with Windows":$"{lines.Length} new apps start with Windows",
            "These apps added themselves to start-up in the last week. Each one can make the PC slower to be ready after you sign in. Turning one off never uninstalls it.",
            lines.Take(6).ToArray(),"rocket","Open Start-up apps","speed","Startup apps","#F26B0F",InsightLevel.Worth,Stamp(lines[0],16)??DateTime.Now);
    }

    static Insight? LowSpace()
    {
        var evidence=new List<string>();
        try
        {
            if(SystemMonitor.SystemDrive() is {IsReady:true} d&&d.TotalSize>0)
            {
                double free=100.0*d.AvailableFreeSpace/d.TotalSize;
                if(free<10)evidence.Add($"Drive {d.Name.TrimEnd('\\')}: {free:0} % free ({Helpers.Format.Bytes(d.AvailableFreeSpace)} of {Helpers.Format.Bytes(d.TotalSize)})");
            }
        }catch{}
        if(JunkReport.Current is {} junk)
        {
            long total=junk.Sum(j=>j.SizeBytes);
            if(total>2L*1024*1024*1024)evidence.Add($"Last junk scan ({JunkReport.Completed:g}): {Helpers.Format.Bytes(total)} can go");
        }
        if(evidence.Count==0)return null;
        return new("space","Space to free on drive C:",
            "The junk cleaner lists only files that are safe to remove and shows them before anything is deleted.",
            evidence.ToArray(),"trash","Open Junk cleaner","care","Junk cleaner","#7FB800",InsightLevel.Worth,DateTime.Now);
    }
}

/// <summary>
/// Fan wake-up check (off until you turn it on): one minute after the PC wakes, if the CPU fan reads 0 RPM while the
/// processor is at 65 °C or more, FusionDeck re-applies your own saved fan mode once. It never changes the temperature guard.
/// </summary>
internal static class FanWake
{
    static bool started;
    internal static void Start()
    {
        if(started)return;
        started=true;
        try{SystemEvents.PowerModeChanged+=OnPower;}catch{}
    }
    internal static void Stop()
    {
        try{SystemEvents.PowerModeChanged-=OnPower;}catch{}
    }
    static async void OnPower(object sender,PowerModeChangedEventArgs e)
    {
        if(e.Mode!=PowerModes.Resume||!AppSettings.Current.FanWakeCheck)return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(60));
            if(!AppSettings.Current.FanWakeCheck||AppSettings.Current.AsusFanMode is <0 or >2||AsusAcpi.Instance is not {} a)return;
            var (rpm,temp)=await Task.Run(()=>(a.FanRpm(AsusAcpi.CpuFan),TemperatureService.ReadCelsius()));
            if(rpm!=0||temp is not (>=65 and <120))return;
            await Task.Run(()=>FanSettings.ApplyAsus(a));
            Reports.Append("FanStops",$"{DateTime.Now:yyyy-MM-dd HH:mm:ss}   {temp:0} °C   after sleep – fan mode re-applied",60);
            ActivityLog.Add("Fans",$"Fan wake-up check: fan was stopped at {temp:0} °C after sleep – your fan mode was re-applied");
        }
        catch(Exception ex){ActivityLog.Add("Fans","Fan wake-up check could not run: "+ex.Message);}
    }
}
