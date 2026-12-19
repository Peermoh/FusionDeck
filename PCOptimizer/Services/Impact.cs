using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using System.Windows.Threading;

namespace PCOptimizer.Services;

internal static class Impact
{
    internal record Sample(DateTime At,double Cpu,double? Heat,double Free);
    internal record Entry(string Action,Sample Before,Sample? After,long? BootId,double? Boot,double? NextBoot);
    static readonly string FileName=Path.Combine(AppSettings.Folder,"impact.json");
    static readonly List<Entry> History=new();
    static readonly Queue<Sample> Recent=new();
    static readonly SystemMonitor Monitor=new();
    static readonly DispatcherTimer Timer=new(){Interval=TimeSpan.FromSeconds(3)};
    static DateTime nextBootCheck;
    static long? bootId;
    static double? boot;
    static bool busy,started;
    internal static string Status="";
    internal static void Start()
    {
        if(started)return;
        started=true;
        try
        {
            if(File.Exists(FileName))History.AddRange((JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(FileName))??[]).Take(40));
        }
        catch{Status="Previous history unreadable.";}
        if(AppSettings.Current.TrackImpact)Enable();
    }
    internal static void Enable()
    {
        if(Timer.IsEnabled)return;
        Timer.Tick-=Tick;Timer.Tick+=Tick;
        Monitor.GetCpuUsage();Timer.Start();
        nextBootCheck=DateTime.UtcNow.AddMinutes(3);
        _=ReadBoot();
    }
    internal static void Disable(){Timer.Stop();Recent.Clear();}
    static async Task ReadBoot()
    {
        try
        {
            var info=await Task.Run(()=>{
                using var reader=new EventLogReader(new EventLogQuery("Microsoft-Windows-Diagnostics-Performance/Operational",PathType.LogName,"*[System[EventID=100]]"){ReverseDirection=true});
                using var record=reader.ReadEvent();
                if(record==null||record.TimeCreated is not DateTime logged||logged<DateTime.Now-SystemMonitor.Uptime-TimeSpan.FromMinutes(5))return ((long?)null,0d);
                var data=XDocument.Parse(record.ToXml()).Descendants().First(e=>(string?)e.Attribute("Name")=="BootTime");
                return (record.RecordId,double.Parse(data.Value,System.Globalization.CultureInfo.InvariantCulture)/1000);
            });
            if(info.Item1==null||!AppSettings.Current.TrackImpact)return;
            bootId=info.Item1;boot=info.Item2;
            for(int i=0;i<History.Count;i++)
                if(History[i].BootId is long id&&id<bootId&&History[i].NextBoot==null)
                    History[i]=History[i] with {NextBoot=boot};
            Save();
        }
        catch{Status="Boot timing unavailable from Windows.";}
    }
    static void Save()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            File.WriteAllText(FileName+".tmp",JsonSerializer.Serialize(History));
            File.Move(FileName+".tmp",FileName,true);
        }
        catch{Status="History could not be saved.";}
    }
    static Sample Average(IEnumerable<Sample> samples)
    {
        var list=samples.ToArray();
        return new(list.Last().At,list.Average(x=>x.Cpu),list.All(x=>x.Cpu<=15)?list.Average(x=>x.Heat):null,list.Average(x=>x.Free));
    }
    static async void Tick(object? sender,EventArgs e)
    {
        if(busy)return;
        busy=true;
        try
        {
            var now=DateTime.UtcNow;
            if(now>=nextBootCheck){nextBootCheck=DateTime.MaxValue;_=ReadBoot();}
            double cpu=Monitor.GetCpuUsage();
            var mem=Monitor.GetMemory();
            double? heat=await Task.Run(TemperatureService.ReadCelsius);
            if(!Timer.IsEnabled||mem.total==0)return;
            Recent.Enqueue(new(now,cpu,heat,mem.available/1048576d));
            while(Recent.Count>0&&now-Recent.Peek().At>TimeSpan.FromSeconds(18))Recent.Dequeue();
            bool changed=false;
            for(int i=0;i<History.Count;i++)
            {
                var h=History[i];
                if(h.After!=null||now-h.Before.At>TimeSpan.FromMinutes(1))continue;
                var after=Recent.Where(x=>x.At>h.Before.At.AddSeconds(4)).Take(3).ToArray();
                if(after.Length<3)continue;
                History[i]=h with {After=Average(after)};changed=true;
            }
            if(changed)Save();
        }
        catch{Status="One sample was unavailable.";}
        finally{busy=false;}
    }
    internal static void Record(string category,string message)
    {
        if(!Timer.IsEnabled||category is not ("Cleaner" or "Performance" or "Fans" or "ASUS" or "Network" or "Thermals" or "Startup" or "Windows tweaks" or "Privacy" or "App focus" or "Smart Scan" or "Services" or "Disk tools" or "App profile" or "Reset" or "Gadget" or "App bandwidth" or "Tools" or "Uninstaller" or "Quiet hours"))return;
        if(category=="Smart Scan"&&!message.StartsWith("Fix all")||message.Contains("failed",StringComparison.OrdinalIgnoreCase)||message.Contains("refused",StringComparison.OrdinalIgnoreCase))return;
        if(category is "Windows tweaks" or "Performance" or "Fans" or "ASUS" or "Cleaner" or "Startup" or "Quiet hours")
            category+=" - "+message.Split('\n')[0][..Math.Min(85,message.Split('\n')[0].Length)];
        var now=DateTime.UtcNow;
        var before=Recent.Where(x=>now-x.At<TimeSpan.FromSeconds(12)).TakeLast(3).ToArray();
        if(before.Length<3){Status="Collecting the first 3 readings. Changes during warm-up have no baseline.";return;}
        if(Status.StartsWith("Collecting"))Status="";
        History.Insert(0,new(category,Average(before) with {At=now},null,bootId,boot,null));
        if(History.Count>40)History.RemoveAt(40);
        Save();
    }
    internal static string Describe(Entry h)
    {
        string line=$"{h.Before.At.ToLocalTime():MMM d, HH:mm:ss}   /   {h.Action}";
        if(h.After is not {} a)return line+(DateTime.UtcNow-h.Before.At>TimeSpan.FromMinutes(1)?"   Incomplete":"   Sampling...");
        var b=h.Before;
        double ram=a.Free-b.Free;
        line+=$"\nFree RAM {b.Free:0} to {a.Free:0} MiB ({ram:+0;-0;0})   /   CPU {b.Cpu:0}% to {a.Cpu:0}%";
        line+=b.Heat!=null&&a.Heat!=null?$"\nIdle sensor {b.Heat:0.#} to {a.Heat:0.#} \u00b0C":"\nNo comparable idle temperatures";
        line+=h.Boot==null?"   /   Boot unavailable":h.NextBoot==null?$"   /   Boot {h.Boot:0.#} s, awaiting restart":$"   /   Boot {h.Boot:0.#} to {h.NextBoot:0.#} s";
        return line+"\n"+(Math.Abs(a.Cpu-b.Cpu)>10?"Different CPU loads. Compare again under similar conditions.":ram>64?"More RAM available.":ram< -64?"Less RAM available.":"Little change in free RAM.");
    }
    internal static string Report()=>History.Count==0?"No comparisons yet. Allow 10 seconds to collect a baseline before making a change.":string.Join("\n\n",History.Select(Describe));
}
