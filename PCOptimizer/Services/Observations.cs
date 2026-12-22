using System.Management;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PCOptimizer.Services;
internal static class Observations
{
    internal record Frame(DateTime At,double Cpu,uint Ram,double? Temp,double? Mbps,int? Rpm,int Mode,bool Ac,double? Charge);
    internal record Week(DateTime Start,int Load,int Heat,int Mode,bool Ac,int Count,double Rpm);
    internal record Device(string Id,string Name,string Status);
    internal static T[] Load<T>(string name) where T:class=>Reports.Read(name).Select(s=>{
        try{return JsonSerializer.Deserialize<T>(s);}catch{return null;}
    }).OfType<T>().Reverse().ToArray();
    static readonly DispatcherTimer Timer=new(){Interval=TimeSpan.FromSeconds(5)};
    static AppSettings S=>AppSettings.Current;
    static readonly SystemMonitor Monitor=new();
    static DateTime next,usbNext,peakNext;
    static (DateTime At,long Bytes)? last;
    static List<Device>? previous;
    static HashSet<string> active=new();
    static bool busy,primed;
    static Action<string>? notice;
    internal static string Error="";
    internal static void Start(Action<string> notify)
    {
        notice=notify;
        Timer.Tick+=Tick;
        try{SystemEvents.PowerModeChanged+=Power;}catch{}
        Configure();
    }
    internal static void Stop()
    {
        Timer.Stop();
        try{SystemEvents.PowerModeChanged-=Power;}catch{}
    }
    internal static void Configure()
    {
        Timer.IsEnabled=S.HistoryEnabled||S.AccessAlerts||CpuLimits.TopMhz==null;
        if(!S.HistoryEnabled){previous=null;last=null;primed=false;}
        if(!S.AccessAlerts)active.Clear();
        if(S.HistoryEnabled&&!primed){Monitor.GetCpuUsage();next=DateTime.UtcNow.AddSeconds(5);primed=true;}
    }
    static void Power(object sender,PowerModeChangedEventArgs e)
    {
        if(!S.HistoryEnabled)return;
        var status=System.Windows.Forms.SystemInformation.PowerStatus;
        var level=status.BatteryLifePercent;
        var line=$"{DateTime.Now:g}   {e.Mode}   /   AC {status.PowerLineStatus}"+(level is >=0 and <=1?$"   {level:P0}":"");
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(()=>{
            if(!S.HistoryEnabled)return;
            Reports.Append("Supply",line,240);
            if(e.Mode==PowerModes.Resume){last=null;next=DateTime.MinValue;}
        });
    }
    internal static List<Device> Usb()
    {
        using var q=new ManagementObjectSearcher("SELECT Name,DeviceID,Status,PowerManagementSupported,PowerManagementCapabilities FROM Win32_PnPEntity WHERE Present=TRUE");
        using var items=q.Get();
        var list=new List<Device>();
        foreach(ManagementObject x in items)using(x)
        {
            var id=x["DeviceID"]?.ToString()??"";
            if(id.StartsWith(@"USB\",StringComparison.OrdinalIgnoreCase)){
                var flags=x["PowerManagementCapabilities"] as ushort[]??[];
                string mode=flags.Contains((ushort)4)?"automatic power saving":flags.Contains((ushort)3)?"power saving enabled":flags.Contains((ushort)2)?"power saving disabled":x["PowerManagementSupported"] is true?"power management supported":"no power data";
                list.Add(new(id,x["Name"]?.ToString()??"USB device",(x["Status"]?.ToString()??"Unknown")+"   /   "+mode));
            }
        }
        return list;
    }
    static Frame Read()
    {
        var now=DateTime.UtcNow;
        var b=BatteryHealth.Read();
        var a=AsusAcpi.Instance;
        double? mbps=null;
        try
        {
            long bytes=NetworkInterface.GetAllNetworkInterfaces().Where(x=>x.OperationalStatus==OperationalStatus.Up&&x.NetworkInterfaceType!=NetworkInterfaceType.Loopback).Sum(x=>{
                var v=x.GetIPStatistics();return v.BytesReceived+v.BytesSent;});
            if(last is {} old&&bytes>=old.Bytes&&(now-old.At).TotalSeconds is >1 and <100)mbps=(bytes-old.Bytes)*8.0/1e6/(now-old.At).TotalSeconds;
            last=(now,bytes);
        }catch{}
        return new(DateTime.Now,Monitor.GetCpuUsage(),Monitor.GetMemory().loadPercent,TemperatureService.ReadCelsius(),mbps,
            a?.FanRpm(AsusAcpi.CpuFan),a?.EffectiveMode().Mode??-1,b.OnAc,b.ChargePercent);
    }
    internal static Week? Aggregate(Frame x,IEnumerable<Week> history)
    {
        if(x.Rpm is not >0||x.Temp is not (>0 and <120)||x.Mode is <0 or >2)return null;
        var start=x.At.Date.AddDays(-((int)x.At.DayOfWeek+6)%7);
        int load=(int)x.Cpu/10*10,heat=(int)x.Temp.Value/5*5;
        var w=history.LastOrDefault(y=>y.Start==start&&y.Load==load&&y.Heat==heat&&x.Ac==y.Ac&&x.Mode==y.Mode);
        int count=(w?.Count??0)+1;
        return new(start,load,heat,x.Mode,x.Ac,count,((w?.Rpm??0)*(count-1)+x.Rpm.Value)/count);
    }
    internal static string Cooling(IEnumerable<Week> data)
    {
        var lines=new List<string>();
        foreach(var g in data.GroupBy(x=>(x.Mode,x.Ac,x.Load,x.Heat)).OrderByDescending(g=>g.Sum(x=>x.Count)))
        {
            var pair=g.OrderBy(x=>x.Start).TakeLast(2).ToArray();
            if(pair.Length!=2||pair.Any(x=>x.Count<10||x.Rpm<=0))continue;
            var a=pair[0];var b=pair[1];var delta=(b.Rpm/a.Rpm-1)*100;
            lines.Add($"{a.Start:MMM d} to {b.Start:MMM d}   /   {AsusAcpi.ModeName(b.Mode)}   {(b.Ac?"AC":"Battery")}   /   CPU {b.Load}-{Math.Min(100,b.Load+9)}%   {b.Heat}-{b.Heat+4} \u00b0C\n{a.Rpm:0} to {b.Rpm:0} RPM   ({delta:+0;-0;0}%)"+(delta>=20?"\nHigher fan demand. Check for blocked vents, dust and a warmer room. If it persists, ask a technician to inspect the cooling system.":""));
        }
        return lines.Count==0?"Waiting for at least 10 matched readings in each of two weeks.":string.Join("\n\n",lines.Take(10));
    }
    static void Record(Frame f)
    {
        Reports.Append("PcTimeline",JsonSerializer.Serialize(f),1440);
        if(DirectFan.Running||S.AsusCustomCurves||ThermalGuard.Level!=0)return;
        var weeks=Load<Week>("CoolingWeeks").Where(w=>w.Start>=f.At.AddDays(-100)).ToList();
        if(Aggregate(f,weeks) is not {} item)return;
        weeks.RemoveAll(w=>w.Start==item.Start&&w.Mode==item.Mode&&w.Ac==item.Ac&&w.Load==item.Load&&w.Heat==item.Heat);
        weeks.Add(item);
        var path=System.IO.Path.Combine(AppSettings.Folder,"CoolingWeeks.txt");
        System.IO.File.WriteAllLines(path+".tmp",weeks.Select(x=>JsonSerializer.Serialize(x)));
        System.IO.File.Move(path+".tmp",path,true);
    }
    internal static string Overnight(IEnumerable<Frame> frames,DateTime now)
    {
        var start=now.Date.AddHours(-2);
        var samples=frames.Where(f=>f.At>=start&&f.At<=start.AddHours(10)&&f.Charge!=null).OrderBy(f=>f.At).ToArray();
        if(samples.Length<2||samples[^1].At-samples[0].At<TimeSpan.FromHours(1))return "Insufficient overnight samples. Enable device history before bed.";
        var a=samples[0];var b=samples[^1];
        return $"{a.At:g} to {b.At:g}   /   {a.Charge:0.#}% to {b.Charge:0.#}%   /   net change {b.Charge-a.Charge:+0.#;-0.#;0} points"+
            (samples.Any(f=>f.Ac)?"   /   AC was observed.":"")+"\nIncludes awake time between readings. No samples are taken while asleep.";
    }
    static async void Tick(object? sender,EventArgs e)
    {
        if(busy)return;
        busy=true;
        try
        {
            // Learn the CPU's real top speed during normal use (only while turbo is allowed), so speed limits it can't reach are hidden.
            if(DateTime.UtcNow>=peakNext)
            {
                peakNext=DateTime.UtcNow.AddSeconds(15);
                if(!S.CpuBoostOff&&S.CpuMaxMhz==0)try{await Task.Run(StressTest.SampleClock);}catch{}
            }
            if(S.AccessAlerts)
            {
                List<(string App,DateTime Start,DateTime? Stop)>? rows=null;
                try{rows=await Task.Run(WindowsReadings.Access);}catch{Error="Windows access records unavailable.";}
                if(S.AccessAlerts&&rows!=null)
                {
                    var names=rows.Where(x=>x.Stop==null).Select(x=>x.App).ToHashSet();
                    foreach(var name in names.Except(active))
                    {
                        Reports.Append("AccessEvents",$"{DateTime.Now:g}   Windows indicates use   {name}",200);
                        notice?.Invoke(name);
                    }
                    foreach(var name in active.Except(names))Reports.Append("AccessEvents",$"{DateTime.Now:g}   No longer reported active   {name}",200);
                    active=names;
                }
            }
            if(!S.HistoryEnabled)return;
            if(DateTime.UtcNow>=usbNext)
            {
                usbNext=DateTime.UtcNow.AddSeconds(20);
                List<Device>? devices=null;
                try{devices=await Task.Run(Usb);}catch(Exception ex){Error="USB readings unavailable. "+ex.Message;}
                if(devices!=null)
                {
                if(!S.HistoryEnabled)return;
                if(previous!=null)
                {
                    foreach(var x in devices.ExceptBy(previous.Select(p=>p.Id),p=>p.Id))Reports.Append("UsbEvents",$"{DateTime.Now:g}   Connected   {x.Name}",200);
                    foreach(var x in previous.ExceptBy(devices.Select(p=>p.Id),p=>p.Id))Reports.Append("UsbEvents",$"{DateTime.Now:g}   Disconnected   {x.Name}",200);
                }
                previous=devices;
                }
            }
            if(DateTime.UtcNow>=next)
            {
                next=DateTime.UtcNow.AddMinutes(1);
                var frame=await Task.Run(Read);
                if(S.HistoryEnabled)await Task.Run(()=>Record(frame));
            }
        }
        catch(Exception ex){Error=ex.Message;}
        finally{busy=false;}
    }
}
