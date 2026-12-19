using System.Diagnostics.Eventing.Reader;
using System.Xml.Linq;
using System.IO;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using PCOptimizer.Helpers;
using Microsoft.Win32;

namespace PCOptimizer.Services;

internal static class WindowsReadings
{
    internal record Event(DateTime At,int Id,string Source,Dictionary<string,string> Data,string Message)
    {
        internal string Get(string name)=>Data.GetValueOrDefault(name,"");
        internal double Ms(string field)=>double.TryParse(Get(field),out var n)?n/1000:0;
    }
    internal static IEnumerable<Event> Events(string log,string filter,int max)
    {
        using var reader=new EventLogReader(new EventLogQuery(log,PathType.LogName,"*[System["+filter+"]]"){ReverseDirection=true});
        for(int i=0;i<max;i++)
        {
            using var item=reader.ReadEvent();
            if(item==null)yield break;
            var fields=new Dictionary<string,string>();
            foreach(var data in XDocument.Parse(item.ToXml()).Descendants().Where(x=>x.Name.LocalName=="Data"))
                fields[(string?)data.Attribute("Name")??""]=data.Value;
            string msg="";
            try{msg=item.FormatDescription()??"";}catch{}
            yield return new(item.TimeCreated??DateTime.MinValue,item.Id,item.ProviderName??"",fields,msg);
        }
    }
    internal static List<Event> Boots()=>Events("Microsoft-Windows-Diagnostics-Performance/Operational","EventID=100 or EventID=101",350).ToList();
    internal static Event[] Incidents()
    {
        var rows=new List<Event>();
        foreach(var source in new[]{("System","(EventID=41 and Provider[@Name='Microsoft-Windows-Kernel-Power']) or EventID=6008 or (EventID=1001 and Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'])"),
            ("Application","(EventID=1000 and Provider[@Name='Application Error']) or EventID=1002")})
        {
            foreach(var e in Events(source.Item1,source.Item2,20))
            {
                rows.Add(e);
            }
        }
        return rows.OrderByDescending(x=>x.At).Take(30).ToArray();
    }
    internal static async Task<string> Power(string args)
    {
        var r=await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory,"powercfg.exe"),args,20000);
        if(r.ExitCode!=0)throw new IOException(r.Output.Length==0?"Windows rejected the power request.":r.Output);
        return r.Output;
    }
    internal static async Task<string> Wake()
    {
        var text=new List<string>();
        try
        {
            foreach(var ev in Events("System","Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1",8))
            {
                var reason=ev.Get("WakeSourceText");
                if(string.IsNullOrWhiteSpace(reason))reason=ev.Get("WakeTimerOwner");
                text.Add($"{ev.At:g}   /   "+(string.IsNullOrWhiteSpace(reason)?"Wake source unknown":reason));
            }
        }catch{text.Add("Wake history unavailable.");}
        foreach(var (name,arg) in new[]{("Last wake","/lastwake"),("Current sleep blockers","/requests"),("Scheduled wake timers","/waketimers")})
            try{text.Add(name+"\n"+await Power(arg));}catch(Exception ex){text.Add(name+" unavailable. "+ex.Message);}
        return string.Join("\n\n",text);
    }
    static readonly Guid Buttons=new("4f971e89-eebd-4455-a8de-9e59040e7347"),Lid=new("5ca83367-6e45-459f-a27b-476b1d01c936"),
        Sleep=new("238c9fa8-0aad-41ed-83f4-97be242c8f20"),TimeoutId=new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    [DllImport("powrprof.dll")]static extern uint PowerReadACValueIndex(IntPtr key,in Guid plan,in Guid group,in Guid setting,out uint value);
    [DllImport("powrprof.dll")]static extern uint PowerReadDCValueIndex(IntPtr key,in Guid plan,in Guid group,in Guid setting,out uint value);
    internal static uint? Read(Guid plan,bool ac,bool lid)
    {
        var group=lid?Buttons:Sleep;var id=lid?Lid:TimeoutId;
        uint r=ac?PowerReadACValueIndex(0,plan,group,id,out uint v):PowerReadDCValueIndex(0,plan,group,id,out v);
        return r==0?v:null;
    }
    internal static async Task<string> Change(Guid plan,bool ac,bool lid,uint previous,uint value)
    {
        if((lid&&value>3)||(!lid&&value>86400))throw new InvalidOperationException("Out of range.");
        if(!(await PerformanceService.GetPowerPlansAsync()).Any(x=>x.Id==plan&&x.IsActive)||Read(plan,ac,lid)!=previous)
            throw new IOException("Power plan changed. Refresh and try again.");
        var command=$"/set{(ac?"ac":"dc")}valueindex {plan} {(lid?Buttons:Sleep)} {(lid?Lid:TimeoutId)} ";
        await Power(command+value);
        try
        {
            if((await PerformanceService.GetPowerPlansAsync()).Any(x=>x.Id==plan&&x.IsActive))await Power("/setactive "+plan);
            if(Read(plan,ac,lid)!=value)throw new IOException("Windows did not confirm this setting.");
        }
        catch{if(Read(plan,ac,lid)==value)await Power(command+previous);throw;}
        return "Saved and verified.";
    }
    internal static string Hibernate()
    {
        var file=new FileInfo(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!,"hiberfil.sys"));
        return file.Exists?$"Hibernation file   {file.Length/1073741824d:0.00} GiB":"No visible hibernation file.";
    }
    internal static List<(string App,DateTime Start,DateTime? Stop)> Access()
    {
        var rows=new List<(string App,DateTime Start,DateTime? Stop)>();
        foreach(var device in new[]{"webcam","microphone"})
        {
            using var root=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\"+device);
            if(root==null)continue;
            void Collect(RegistryKey parent)
            {
                foreach(var key in parent.GetSubKeyNames())
                try
                {
                    using var child=parent.OpenSubKey(key);
                    if(child==null)continue;
                    if(key=="NonPackaged"){Collect(child);continue;}
                    if(child.GetValue("LastUsedTimeStart") is not long start||start<=0||child.GetValue("LastUsedTimeStop") is not long stop)continue;
                    rows.Add((device+"   /   "+key.Split('#').Last(),DateTime.FromFileTime(start),stop==0?null:DateTime.FromFileTime(stop)));
                }catch{}
            }
            Collect(root);
        }
        return rows.OrderByDescending(x=>x.Start).ToList();
    }
    internal static string WifiAnalysis(string info,string networks)
    {
        var lines=info.Split('\n').Select(x=>x.Trim()).Where(l=>Regex.IsMatch(l,@"^(State|SSID|Signal|Band|Radio type|Channel|Receive rate|Transmit rate)\s*[\(:]",RegexOptions.IgnoreCase)).ToList();
        if(lines.Count==0)return info+"\nAutomatic advice requires English Wi-Fi fields and Windows location access.";
        string Field(string name)=>Regex.Match(info,@"(?im)^\s*"+name+@"\s*:\s*([^\r\n]+)").Groups[1].Value.Trim();
        int.TryParse(Field("Channel"),out var channel);
        string band=Field("Band");
        if(band.Length==0&&channel>0)lines.Add($"Likely {(channel<=14?"2.4":"5")} GHz based on channel. 6 GHz cannot be excluded.");
        var counts=new Dictionary<(string band,int channel),int>();
        string current="";
        foreach(var raw in networks.Split('\n'))
        {
            var line=raw.Trim();
            if(line.StartsWith("BSSID ",StringComparison.OrdinalIgnoreCase))current="";
            if(Regex.IsMatch(line,@"^Band\s*:"))current=line.Split(':').Last().Trim();
            var m=Regex.Match(line,@"^Channel\s*:\s*(\d+)");
            if(m.Success&&int.TryParse(m.Groups[1].Value,out int n))counts[(current,n)]=counts.GetValueOrDefault((current,n))+1;
        }
        lines.Add("\nNearby access points by channel (including yours)");
        foreach(var x in counts.OrderBy(x=>x.Key.band).ThenBy(x=>x.Key.channel))
            lines.Add($"{x.Key.band}   Channel {x.Key.channel}    {x.Value} access point(s)");
        if(counts.Count==0)lines.Add("Channel scan unavailable. Check Wi-Fi and Windows location permission.");
        if(int.TryParse(Field("Signal").TrimEnd('%'),out int signal)&&signal<60)lines.Add("Weak signal. Move nearer the router or try 2.4 GHz for range.");
        if(counts.Any(x=>x.Key.channel==channel&&x.Value>=4&&(band==""||x.Key.band==""||x.Key.band==band)))lines.Add("Several access points share this channel. Try automatic channel selection on your router.");
        return string.Join("\n",lines);
    }
    internal static async Task<string> Wifi()
    {
        string exe=Path.Combine(Environment.SystemDirectory,"netsh.exe");
        var info=await ProcessRunner.RunAsync(exe,"wlan show interfaces");
        var neighbors=await ProcessRunner.RunAsync(exe,"wlan show networks mode=bssid");
        var result=WifiAnalysis(info.Output,neighbors.Output);
        try
        {
            var logs=Events("Microsoft-Windows-WLAN-AutoConfig/Operational","EventID=8001 or EventID=8003",30).ToList();
            result+="\n\nRecent disconnections";
            DateTime? reconnect=null;
            foreach(var ev in logs)
            {
                if(ev.Id==8001){reconnect=ev.At;continue;}
                result+=$"\n{ev.At:g}   {ev.Get("Reason")}"+(reconnect.HasValue?$"   Next connection after {(reconnect.Value-ev.At).TotalSeconds:0} s":"");
                reconnect=null;
            }
            if(logs.All(x=>x.Id!=8003))result+="   None recorded.";
        }catch{result+="\nWi-Fi event history unavailable.";}
        return result;
    }
}
