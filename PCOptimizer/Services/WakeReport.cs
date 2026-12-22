using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>
/// Everything Windows records about why the PC woke: resume events (Power-Troubleshooter 1), modern standby
/// enter/exit (Kernel-Power 506/507), sleep entries (Kernel-Power 42), clock changes (Kernel-General 1), the
/// powercfg last-wake record, devices allowed to wake the PC and scheduled wake timers.
/// Nothing is guessed: a field Windows left empty is reported as not recorded.
/// </summary>
internal static class WakeReport
{
    internal record Wake(DateTime At,string Kind,TimeSpan? Asleep,string Source,bool SourceKnown,string SleepReason);
    internal record WakeTimer(string Owner,string Expires,string Reason);
    internal record TimeChange(DateTime At,TimeSpan Shift,string Reason);
    internal record LastWake(int Count,string Type,string Name,string Detail);
    internal sealed class Result
    {
        public List<Wake> Wakes {get;}=[];
        public string? WakesError;
        public List<TimeChange> TimeChanges {get;}=[];
        public LastWake? Last;
        public string? LastError;
        public List<string> Armed {get;}=[];
        public string? ArmedError;
        public List<string> Programmable {get;}=[];
        public string? ProgrammableError;
        public List<WakeTimer> Timers {get;}=[];
        public string? TimersError;
        public string Requests="";
        public string? RequestsError;
        public (uint? Ac,uint? Dc) WakeTimersAllowed;
        public bool ModernStandby;
    }

    static string MessageField(string message,string field){
        var m=Regex.Match(message,@"(?im)^\s*"+Regex.Escape(field)+@"\s*:\s*(.+?)\s*$");
        return m.Success?m.Groups[1].Value.Trim():"";
    }
    static bool Unknown(string s)=>string.IsNullOrWhiteSpace(s)||s.Trim().Equals("Unknown",StringComparison.OrdinalIgnoreCase)||s.Trim()=="0";

    internal static async Task<Result> Read()
    {
        var r=new Result();
        await Task.Run(()=>ReadEvents(r)).ConfigureAwait(false);
        await Task.WhenAll(
            Run("/lastwake",o=>r.Last=ParseLastWake(o),e=>r.LastError=e),
            Run("/devicequery wake_armed",o=>r.Armed.AddRange(DeviceList(o)),e=>r.ArmedError=e),
            Run("/devicequery wake_programmable",o=>r.Programmable.AddRange(DeviceList(o)),e=>r.ProgrammableError=e),
            Run("/waketimers",o=>r.Timers.AddRange(ParseTimers(o)),e=>r.TimersError=e),
            Run("/requests",o=>r.Requests=o,e=>r.RequestsError=e)).ConfigureAwait(false);
        try{r.WakeTimersAllowed=AllowWakeTimers();}catch{}
        return r;
    }
    static async Task Run(string args,Action<string> ok,Action<string> fail)
    {
        try{ok(await WindowsReadings.Power(args).ConfigureAwait(false));}
        catch(Exception ex){fail(ex.Message.Length>240?ex.Message[..240]:ex.Message);}
    }

    static void ReadEvents(Result r)
    {
        var sleeps=new List<(DateTime At,string Reason)>();
        try{
            foreach(var e in WindowsReadings.Events("System","Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=42",80))
                sleeps.Add((e.At,FirstNonEmpty(MessageField(e.Message,"Sleep Reason"),e.Get("Reason") is {Length:>0} code?"Reason code "+code:"")));
        }catch{}
        string SleepReasonNear(DateTime sleptAt)=>sleeps.Where(s=>Math.Abs((s.At-sleptAt).TotalMinutes)<3).Select(s=>s.Reason).FirstOrDefault()??"";
        try{
            foreach(var e in WindowsReadings.Events("System","Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1",40))
            {
                string source=MessageField(e.Message,"Wake Source");
                if(Unknown(source))source=new[]{"WakeSourceText","WakeTimerOwner","WakeTimerContext"}.Select(e.Get).FirstOrDefault(x=>!Unknown(x))??"";
                TimeSpan? asleep=null;DateTime? slept=null;
                if(DateTimeOffset.TryParse(e.Get("SleepTime"),out var s)&&DateTimeOffset.TryParse(e.Get("WakeTime"),out var w)&&w>=s){asleep=w-s;slept=s.LocalDateTime;}
                string kind=e.Get("TargetState") switch{"5"=>"Hibernate","4" or "3" or "2"=>"Sleep",_=>"Sleep or hibernate"};
                r.Wakes.Add(new(e.At,kind,asleep,Unknown(source)?"":source.Trim(),!Unknown(source),slept is {} at?SleepReasonNear(at):""));
            }
        }catch(Exception ex){r.WakesError=ex.Message;}
        try{
            var ms=WindowsReadings.Events("System","Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=506 or EventID=507)",160).OrderBy(x=>x.At).ToList();
            r.ModernStandby=ms.Count>0;
            DateTime? entered=null;string enterReason="";
            foreach(var e in ms)
            {
                string reason=FirstNonEmpty(MessageField(e.Message,"Exit Reason"),MessageField(e.Message,"Reason"),MessageField(e.Message,"Entry Reason"));
                if(reason.Length==0&&e.Get("Reason") is {Length:>0} code)reason="Reason code "+code+" (Windows gave no description)";
                if(e.Id==506){entered=e.At;enterReason=reason;continue;}
                TimeSpan? asleep=entered is {} start&&e.At>=start?e.At-start:null;
                // Very short standby sessions (< 10 s) are screen-off blips, not wakes worth reporting.
                if(asleep is {} a&&a<TimeSpan.FromSeconds(10)){entered=null;continue;}
                r.Wakes.Add(new(e.At,"Modern standby",asleep,reason,reason.Length>0&&!reason.StartsWith("Reason code"),enterReason));
                entered=null;
            }
        }catch{}
        try{
            foreach(var e in WindowsReadings.Events("System","Provider[@Name='Microsoft-Windows-Kernel-General'] and EventID=1",60))
            {
                if(!DateTime.TryParse(e.Get("NewTime"),null,System.Globalization.DateTimeStyles.RoundtripKind,out var n)||!DateTime.TryParse(e.Get("OldTime"),null,System.Globalization.DateTimeStyles.RoundtripKind,out var o))continue;
                var shift=n-o;
                if(Math.Abs(shift.TotalSeconds)<60)continue;
                r.TimeChanges.Add(new(e.At,shift,FirstNonEmpty(MessageField(e.Message,"Change Reason"),"Not recorded")));
            }
        }catch{}
        var ordered=r.Wakes.OrderByDescending(x=>x.At).Take(80).ToList();
        r.Wakes.Clear();r.Wakes.AddRange(ordered);
    }
    static string FirstNonEmpty(params string[] values)=>values.FirstOrDefault(v=>!string.IsNullOrWhiteSpace(v))??"";

    internal static LastWake ParseLastWake(string text)
    {
        int count=int.TryParse(Regex.Match(text,@"Wake History Count\s*-\s*(\d+)").Groups[1].Value,out var c)?c:0;
        string F(string name)=>MessageField(text,name);
        return new(count,F("Type"),FirstNonEmpty(F("Friendly Name"),F("Description")),FirstNonEmpty(F("Instance Path"),F("Description")));
    }
    internal static List<string> DeviceList(string text)=>text.Replace("\r","").Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
        .Where(x=>!x.Equals("NONE",StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    internal static List<WakeTimer> ParseTimers(string text)
    {
        var list=new List<WakeTimer>();
        var lines=text.Replace("\r","").Split('\n');
        for(int i=0;i<lines.Length;i++)
        {
            var m=Regex.Match(lines[i].Trim(),@"^Timer set by (.+?) expires at (.+?)\.?$",RegexOptions.IgnoreCase);
            if(!m.Success)continue;
            string reason="";
            for(int j=i+1;j<lines.Length&&j<i+4;j++){var t=lines[j].Trim();if(t.StartsWith("Reason:",StringComparison.OrdinalIgnoreCase)){reason=t[7..].Trim();break;}if(t.StartsWith("Timer set by",StringComparison.OrdinalIgnoreCase))break;}
            list.Add(new(Owner(m.Groups[1].Value),m.Groups[2].Value.Trim(),reason));
        }
        return list;
    }
    /// <summary>"[SERVICE] \Device\HarddiskVolume3\Windows\System32\svchost.exe (SystemEventsBroker)" → "svchost.exe (SystemEventsBroker) · service".</summary>
    static string Owner(string raw)
    {
        raw=raw.Trim();
        string kind="";
        var k=Regex.Match(raw,@"^\[(\w+)\]\s*");
        if(k.Success){kind=k.Groups[1].Value.ToLowerInvariant();raw=raw[k.Length..];}
        var file=Regex.Match(raw,@"([^\\]+\.exe)(.*)$",RegexOptions.IgnoreCase);
        string name=file.Success?(file.Groups[1].Value+file.Groups[2].Value).Trim():raw;
        return kind.Length>0?$"{name} · {kind}":name;
    }

    // ---- "Allow wake timers" in the active plan (read only) --------------------------------------------------
    static readonly Guid SleepGroup=new("238c9fa8-0aad-41ed-83f4-97be242c8f20"),RtcWake=new("bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d");
    [DllImport("powrprof.dll")]static extern uint PowerGetActiveScheme(IntPtr root,out IntPtr scheme);
    [DllImport("powrprof.dll")]static extern uint PowerReadACValueIndex(IntPtr key,in Guid plan,in Guid group,in Guid setting,out uint value);
    [DllImport("powrprof.dll")]static extern uint PowerReadDCValueIndex(IntPtr key,in Guid plan,in Guid group,in Guid setting,out uint value);
    [DllImport("kernel32.dll")]static extern IntPtr LocalFree(IntPtr mem);
    static (uint? Ac,uint? Dc) AllowWakeTimers()
    {
        if(PowerGetActiveScheme(IntPtr.Zero,out var ptr)!=0||ptr==IntPtr.Zero)return (null,null);
        try{
            var plan=Marshal.PtrToStructure<Guid>(ptr);
            uint? ac=PowerReadACValueIndex(IntPtr.Zero,plan,SleepGroup,RtcWake,out var a)==0?a:null;
            uint? dc=PowerReadDCValueIndex(IntPtr.Zero,plan,SleepGroup,RtcWake,out var d)==0?d:null;
            return (ac,dc);
        }finally{LocalFree(ptr);}
    }
    internal static string WakeTimerSetting(uint? v)=>v switch{0=>"Disabled",1=>"Enabled",2=>"Important timers only",null=>"Not reported",_=>"Value "+v};

    // ---- devices FusionDeck stopped from waking the PC (so they can be allowed again) ------------------------
    static string DisabledFile=>Path.Combine(AppSettings.Folder,"wake-devices-disabled.json");
    internal static List<string> DisabledByUs()
    {
        try{return File.Exists(DisabledFile)?JsonSerializer.Deserialize<List<string>>(File.ReadAllText(DisabledFile))??[]:[];}catch{return [];}
    }
    static void SaveDisabled(List<string> list)
    {
        try{Directory.CreateDirectory(AppSettings.Folder);File.WriteAllText(DisabledFile,JsonSerializer.Serialize(list.Distinct(StringComparer.OrdinalIgnoreCase).ToList()));}catch{}
    }
    static void CheckName(string device)
    {
        if(string.IsNullOrWhiteSpace(device)||device.Contains('"')||device.Length>260||device.Any(char.IsControl))
            throw new InvalidOperationException("This device name cannot be passed to Windows safely.");
    }
    /// <summary>powercfg /devicedisablewake, verified by re-reading the armed list.</summary>
    internal static async Task StopWaking(string device)
    {
        CheckName(device);
        await WindowsReadings.Power($"/devicedisablewake \"{device}\"").ConfigureAwait(false);
        var armed=DeviceList(await WindowsReadings.Power("/devicequery wake_armed").ConfigureAwait(false));
        if(armed.Contains(device,StringComparer.OrdinalIgnoreCase))throw new IOException("Windows did not confirm the change. The device can still wake the PC.");
        var list=DisabledByUs();list.Add(device);SaveDisabled(list);
    }
    /// <summary>Undo: powercfg /deviceenablewake.</summary>
    internal static async Task AllowWaking(string device)
    {
        CheckName(device);
        await WindowsReadings.Power($"/deviceenablewake \"{device}\"").ConfigureAwait(false);
        var armed=DeviceList(await WindowsReadings.Power("/devicequery wake_armed").ConfigureAwait(false));
        if(!armed.Contains(device,StringComparer.OrdinalIgnoreCase))throw new IOException("Windows did not confirm the change.");
        var list=DisabledByUs();list.RemoveAll(x=>x.Equals(device,StringComparison.OrdinalIgnoreCase));SaveDisabled(list);
    }
    internal static void Forget(string device)
    {
        var list=DisabledByUs();list.RemoveAll(x=>x.Equals(device,StringComparison.OrdinalIgnoreCase));SaveDisabled(list);
    }
}
