using System.Globalization;
using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PCOptimizer.Services;

/// <summary>
/// Insight rules that read Windows itself (event logs, WMI, the registry): crashes, drive health, virus protection,
/// restore points, problem devices, pending restarts and uptime. All read-only; every note only opens a tool.
/// </summary>
internal static partial class InsightEngine
{
    const string HueBad="#E03131",HueWarn="#F59F00",HueInfo="#1C8ED6";

    // ---------- unexpected shutdowns (Kernel-Power 41 / EventLog 6008, with stop codes from WER 1001) ----------
    internal sealed record Shutdown(DateTime At,string Cause,string Kind);
    [ThreadStatic] static List<WindowsReadings.Event>? lastShutdownEvents;

    /// <summary>Unexpected shutdowns in the last <paramref name="days"/> days, newest first, each with the most likely cause Windows recorded.</summary>
    internal static List<Shutdown> Shutdowns(int days)
    {
        long ms=days*86400000L;
        var events=WindowsReadings.Events("System",
            $"((EventID=41 and Provider[@Name='Microsoft-Windows-Kernel-Power']) or EventID=6008 or (EventID=1001 and Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'])) and TimeCreated[timediff(@SystemTime) <= {ms}]",200).ToList();
        lastShutdownEvents=events.Where(e=>e.Id is 41 or 6008).ToList();
        var power=events.Where(e=>e.Id==41).ToList();
        var stops=events.Where(e=>e.Id==1001).ToList();
        var list=new List<Shutdown>();
        foreach(var e in power)
            list.Add(ShutdownCause(e,stops.FirstOrDefault(s=>Math.Abs((s.At-e.At).TotalMinutes)<=10)));
        // 6008 alone (no Kernel-Power 41 within 10 minutes): Windows only knows the shutdown wasn't clean
        foreach(var e in events.Where(e=>e.Id==6008))
            if(!power.Any(p=>Math.Abs((p.At-e.At).TotalMinutes)<=10))
                list.Add(new(e.At,"not recorded – Windows only noted that the previous shutdown wasn't clean","unknown"));
        return list.OrderByDescending(x=>x.At).ToList();
    }
    static Shutdown ShutdownCause(WindowsReadings.Event e,WindowsReadings.Event? stop)
    {
        long.TryParse(e.Get("BugcheckCode"),out long bug);
        if(bug==0&&stop!=null)
        {
            var m=Regex.Match(stop.Get("param1")+" "+stop.Message,@"0x([0-9a-fA-F]{1,8})");
            if(m.Success)long.TryParse(m.Groups[1].Value,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out bug);
        }
        if(bug!=0)
        {
            var name=StopName(bug);
            return new(e.At,$"blue screen, stop code 0x{bug:X}"+(name!=null?" – "+name:""),$"blue screen 0x{bug:X}"+(name!=null?" – "+name.Split(" (")[0]:""));
        }
        string button=e.Get("PowerButtonTimestamp"),longPress=e.Get("LongPowerButtonPressDetected");
        if((button.Length>0&&button!="0")||longPress.Equals("true",StringComparison.OrdinalIgnoreCase))
            return new(e.At,"forced off by holding the power button (usually because the PC had frozen)","forced power-off");
        if(e.Get("SleepInProgress") is {Length:>0} sleep&&sleep!="0")
            return new(e.At,"stopped while going to sleep or waking up (often a driver or a power problem)","stopped during sleep");
        return new(e.At,"power was cut or the PC froze with no stop code (battery ran out, cable pulled, or a hard freeze)","power cut or freeze");
    }
    /// <summary>Plain meaning of the most common stop codes.</summary>
    static string? StopName(long code)=>code switch{
        0x116=>"graphics driver stopped responding (VIDEO_TDR_FAILURE)",
        0x117=>"graphics driver stopped responding (VIDEO_TDR_TIMEOUT_DETECTED)",
        0x133=>"a driver took too long (DPC_WATCHDOG_VIOLATION)",
        0x9F=>"a driver failed during sleep or wake (DRIVER_POWER_STATE_FAILURE)",
        0x124=>"hardware error – processor, memory, or CPU tuning (WHEA_UNCORRECTABLE_ERROR)",
        0x1A=>"memory problem (MEMORY_MANAGEMENT)",
        0xD1=>"a driver accessed memory it shouldn't (DRIVER_IRQL_NOT_LESS_OR_EQUAL)",
        0xA=>"a driver or hardware problem (IRQL_NOT_LESS_OR_EQUAL)",
        0x50=>"bad memory access – driver or RAM (PAGE_FAULT_IN_NONPAGED_AREA)",
        0x7E=>"a driver crashed (SYSTEM_THREAD_EXCEPTION_NOT_HANDLED)",
        0x3B=>"a driver or system file crashed (SYSTEM_SERVICE_EXCEPTION)",
        0xEF=>"an essential Windows process stopped (CRITICAL_PROCESS_DIED)",
        0x139=>"a driver or system file corrupted data (KERNEL_SECURITY_CHECK_FAILURE)",
        0x7A=>"couldn't read from the drive (KERNEL_DATA_INPAGE_ERROR)",
        0x101=>"processor stopped responding – often CPU tuning (CLOCK_WATCHDOG_TIMEOUT)",
        0x19=>"memory was corrupted (BAD_POOL_HEADER)",
        0x1E=>"a driver crashed (KMODE_EXCEPTION_NOT_HANDLED)",
        _=>null};

    static Insight? UnexpectedShutdowns()
    {
        var list=Shutdowns(30);
        if(list.Count<2)return null;
        var kinds=list.GroupBy(x=>x.Kind).OrderByDescending(g=>g.Count()).ToList();
        string Part(IGrouping<string,Shutdown> g,bool first)
        {
            int n=g.Count();string of=first?$"{n} of {list.Count} were ":$"{n} ";
            return g.Key switch{
                "forced power-off"=>of+(n>1?"forced power-offs":"a forced power-off"),
                "power cut or freeze"=>of+(n>1?"power cuts or freezes":"a power cut or freeze"),
                "stopped during sleep"=>of+"during sleep or wake",
                "unknown"=>of+"without a recorded cause",
                _=>of+g.Key};
        }
        string causes=string.Join("; ",kinds.Select((g,i)=>Part(g,i==0)));
        bool blue=list.Any(x=>x.Kind.StartsWith("blue"));
        var evidence=new List<string>{"Most likely causes: "+causes};
        evidence.AddRange(list.Take(6).Select(x=>$"{x.At:yyyy-MM-dd HH:mm}   {x.Cause}"));
        if(list.Count>6)evidence.Add($"… and {list.Count-6} more in the last 30 days");
        // the Crash analysis page's own cause finder, when it has a clearer answer for the newest ones
        try
        {
            if(lastShutdownEvents is {Count:>0} raw)
                foreach(var f in CrashCause.Shutdowns(raw,3).Where(f=>f.Confidence!=CrashCause.Sure.Unknown))
                    evidence.Add($"Crash analysis, {f.At:yyyy-MM-dd HH:mm}: {f.Cause} ({(f.Confidence==CrashCause.Sure.Clear?"clear":"likely")})");
        }
        catch{}
        return new("shutdowns",$"Windows stopped unexpectedly {list.Count} times this month",
            (blue?"Some were blue screens: the stop code points to the part that failed (often a driver). ":"")+
            "Windows restarted without shutting down cleanly. Save your work often and open Crash analysis for the details and what to try. "+
            "Repeated power cuts can mean a worn battery or charger; repeated freezes or blue screens often follow a driver or tuning change.",
            evidence.ToArray(),"bug","Open Crash analysis","insight","Crash analysis",HueBad,InsightLevel.Important,list[0].At);
    }

    // ---------- an app keeps crashing (Application Error 1000) ----------
    static Insight? AppCrashes()
    {
        var events=WindowsReadings.Events("Application","EventID=1000 and Provider[@Name='Application Error'] and TimeCreated[timediff(@SystemTime) <= 1209600000]",300).ToList();
        static string Name(WindowsReadings.Event e)
        {
            if(e.Get("AppName").Trim() is {Length:>0} n)return n;
            var m=Regex.Match(e.Message,@"[\w.-]+\.exe\b",RegexOptions.IgnoreCase);
            return m.Success?m.Value:"an unnamed app";
        }
        var groups=events.GroupBy(Name,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>=3).OrderByDescending(g=>g.Count()).ToList();
        if(groups.Count==0)return null;
        var evidence=groups.Take(5).Select(g=>{
            var last=g.OrderByDescending(e=>e.At).First();
            string module=last.Get("ModuleName").Trim();
            return $"{g.Key}: {g.Count()} times, last {last.At:yyyy-MM-dd HH:mm}"+(module.Length>0?$"   ·   failing part {module}":"");
        }).ToArray();
        var top=groups[0];
        return new("appcrash",groups.Count==1?$"{top.Key} crashed {top.Count()} times in 2 weeks":$"{groups.Count} apps keep crashing",
            "The same app closed unexpectedly again and again. Updating it usually helps; if the failing part is a driver or a plug-in, update that instead. Crash analysis shows each crash.",
            evidence,"bug","Open Crash analysis","insight","Crash analysis",HueWarn,InsightLevel.Worth,groups.SelectMany(g=>g).Max(e=>e.At));
    }

    // ---------- drive health (the SSD health tool's own reading) ----------
    static Insight? DriveHealth()
    {
        string report=Maintenance.Storage().GetAwaiter().GetResult();
        if(string.IsNullOrWhiteSpace(report))throw new CantCheck("Windows didn't list any drives");
        var flagged=new List<string>();
        foreach(var block in Regex.Split(report.Replace("\r",""),@"\n\s*\n"))
        {
            var lines=block.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            if(lines.Length==0||!lines.Any(l=>l.StartsWith("Back up important files")))continue;
            flagged.Add(lines[0]);
            flagged.AddRange(lines.Where(l=>Regex.IsMatch(l,@"^(Wear|ReadErrorsUncorrected|WriteErrorsUncorrected|Volumes)\b")).Select(l=>"   "+l));
        }
        if(flagged.Count==0)return null;
        return new("ssd","A drive reports a health problem",
            "Windows or the drive itself reports wear or errors. Back up your important files now, then look at SSD health for the details.",
            flagged.Take(8).ToArray(),"drive","Open SSD health","hardware","SSD health",HueBad,InsightLevel.Important,DateTime.Now);
    }

    // ---------- Microsoft Defender ----------
    static object? Prop(ManagementBaseObject o,string name){try{return o[name];}catch{return null;}}
    static Insight? Defender()
    {
        // another antivirus registered with Windows Security takes over from Defender: nothing to say then
        try
        {
            using var sc=new ManagementObjectSearcher(@"root\SecurityCenter2","SELECT displayName FROM AntiVirusProduct");
            foreach(ManagementObject o in sc.Get())
                using(o)
                    if(o["displayName"]?.ToString() is {Length:>0} n&&!n.Contains("Defender",StringComparison.OrdinalIgnoreCase))return null;
        }
        catch{}
        using var s=new ManagementObjectSearcher(@"root\Microsoft\Windows\Defender","SELECT * FROM MSFT_MpComputerStatus");
        ManagementBaseObject? status=null;
        foreach(ManagementBaseObject o in s.Get()){status=o;break;}
        if(status==null)throw new CantCheck("Microsoft Defender didn't report its status");
        using(status)
        {
            string mode=Prop(status,"AMRunningMode")?.ToString()??"";
            if(mode.Length>0&&!mode.Equals("Normal",StringComparison.OrdinalIgnoreCase))return null;   // passive: another antivirus is in charge
            var evidence=new List<string>();
            if(Prop(status,"RealTimeProtectionEnabled") is bool rt&&!rt)evidence.Add("Real-time protection: off");
            if(Prop(status,"AntivirusEnabled") is bool av&&!av)evidence.Add("Microsoft Defender Antivirus: off");
            DateTime? updated=null;
            try{if(Prop(status,"AntivirusSignatureLastUpdated")?.ToString() is {Length:>0} d)updated=ManagementDateTimeConverter.ToDateTime(d);}catch{}
            if(updated is {} u&&u.Year>2000&&DateTime.Now-u>TimeSpan.FromDays(7))
                evidence.Add($"Virus definitions last updated {u:yyyy-MM-dd} ({(DateTime.Now-u).TotalDays:0} days ago)");
            if(evidence.Count==0)return null;
            return new("defender",evidence[0].StartsWith("Virus")?"Virus definitions are out of date":"Virus protection is off",
                "Microsoft Defender protects this PC only while real-time protection is on and its definitions are recent. Windows Security can turn it back on and check for updates; FusionDeck changes nothing here.",
                evidence.ToArray(),"shield","Open Windows Security","protect","uri:windowsdefender://threat",HueBad,InsightLevel.Important,DateTime.Now);
        }
    }

    // ---------- restore points (same source as Maintenance › System Restore) ----------
    static Insight? RestorePoints()
    {
        var points=PerformanceService.GetRestorePoints();
        if(points.Count==0)
            return new("restore","No restore points on this PC",
                "A restore point lets you undo a bad driver or update. There are none, so System Protection may be off for drive C:. System Restore can create one (it asks first).",
                ["Restore points found: 0"],"restore","Open System Restore","care","System Restore",HueWarn,InsightLevel.Worth,DateTime.Now);
        var newest=points.OrderByDescending(p=>p.Created).First();
        if(DateTime.Now-newest.Created<=TimeSpan.FromDays(30))return null;
        return new("restore",$"No restore point for {(DateTime.Now-newest.Created).TotalDays:0} days",
            "A recent restore point lets you undo a bad driver or update. Creating one before big changes is a good habit; System Restore asks before it does anything.",
            [$"Newest restore point: {newest.Created:yyyy-MM-dd HH:mm}   {newest.Description}",$"Restore points on this PC: {points.Count}"],
            "restore","Open System Restore","care","System Restore",HueWarn,InsightLevel.Worth,newest.Created);
    }

    // ---------- devices with problems (Device Manager's yellow marks) ----------
    static string ProblemText(int code)=>code switch{
        1=>"not set up correctly",3=>"driver may be damaged",10=>"can't start",12=>"not enough free resources",14=>"needs a restart",
        18=>"drivers need reinstalling",19=>"settings in the registry are damaged",24=>"not present or not working",28=>"no driver installed",
        31=>"not working properly",37=>"driver failed to start",39=>"driver missing or damaged",43=>"stopped after reporting a problem",
        48=>"driver blocked by Windows",52=>"driver not signed",_=>"problem code "+code};
    static Insight? ProblemDevices()
    {
        var rows=new List<(string Name,int Code)>();
        using(var s=new ManagementObjectSearcher("SELECT Name, PNPDeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0"))
            foreach(ManagementObject o in s.Get())
                using(o)
                {
                    int code=Convert.ToInt32(o["ConfigManagerErrorCode"]??0);
                    if(code is 0 or 21 or 22 or 45)continue;   // fine / being removed / disabled on purpose / unplugged
                    var id=o["PNPDeviceID"]?.ToString()??"";
                    if(id.StartsWith(@"ROOT\",StringComparison.OrdinalIgnoreCase)||id.StartsWith(@"SWD\",StringComparison.OrdinalIgnoreCase))continue;
                    rows.Add((o["Name"]?.ToString()??"Unknown device",code));
                }
        if(rows.Count==0)return null;
        var evidence=rows.Take(6).Select(r=>$"{r.Name}: {ProblemText(r.Code)}").ToList();
        if(rows.Count>6)evidence.Add($"… and {rows.Count-6} more");
        return new("devices",rows.Count==1?$"{rows[0].Name} has a problem":$"{rows.Count} devices have problems",
            "Windows reports these devices aren't working as they should – usually a missing or broken driver. Driver updates shows them with the next step.",
            evidence.ToArray(),"wrench","Open Driver updates","hardware","Driver updates",HueWarn,InsightLevel.Worth,DateTime.Now);
    }

    // ---------- restart pending / long uptime ----------
    static bool RestartPending(out string why)
    {
        why="";
        using var hklm=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using(var k=hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))if(k!=null){why="Windows Update is waiting for a restart";return true;}
        using(var k=hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"))if(k!=null){why="Windows components are waiting for a restart";return true;}
        return false;
    }
    static Insight? PendingRestart()
    {
        bool pending=RestartPending(out var why);
        var seen=InsightWatch.With(d=>{
            if(!pending)d.RestartSeen=null;
            else d.RestartSeen??=DateTime.Now;
            return d.RestartSeen;
        });
        if(!pending||seen is not {} first||DateTime.Now-first<=TimeSpan.FromDays(3))return null;
        var boot=DateTime.Now-TimeSpan.FromMilliseconds(Environment.TickCount64);
        return new("restart",$"A restart has been waiting for {(DateTime.Now-first).TotalDays:0} days",
            "Updates aren't finished until Windows restarts, and some fixes only work after it. Restart when it suits you; Windows Update shows what is waiting.",
            [why,$"First seen waiting by FusionDeck: {first:yyyy-MM-dd HH:mm}",$"Windows started: {boot:yyyy-MM-dd HH:mm}"],
            "power","Open Windows Update","care","uri:ms-settings:windowsupdate",HueWarn,InsightLevel.Worth,first);
    }
    static Insight? LongUptime()
    {
        var up=TimeSpan.FromMilliseconds(Environment.TickCount64);
        if(up<=TimeSpan.FromDays(14))return null;
        var boot=DateTime.Now-up;
        return new("uptime",$"Windows hasn't restarted for {up.TotalDays:0} days",
            "A restart clears memory leaks and finishes updates. Shutting down with Fast Startup doesn't count – use Restart once in a while.",
            [$"Windows started: {boot:yyyy-MM-dd HH:mm}",$"Running for {(int)up.TotalDays} days {up.Hours} h"],
            "clock","Open Boot tracker","insight","Boot tracker",HueInfo,InsightLevel.Info,boot);
    }
}
