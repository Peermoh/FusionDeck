using PCOptimizer.Helpers;
using System.IO;
using System.Management;

namespace PCOptimizer.Services;

/// <summary>
/// Soundbar / speaker dropout check. Windows cannot hear a glitch, so the person presses "I heard a glitch";
/// every second FusionDeck records what could cause one (Wi-Fi traffic and band, CPU, driver latency,
/// whether the speaker is still connected) and afterwards says which cause lines up with the marks.
/// Read-only: nothing is changed.
/// </summary>
internal static class BluetoothAudioCheck
{
    internal record Sample(DateTime At,double Cpu,double Dpc,double Irq,double NetMBps,bool? Connected,int? WifiSignal);
    internal record Mark(DateTime At,Sample[] Window);
    static readonly List<Sample> samples=new();
    static readonly List<Mark> marks=new();
    static readonly List<(DateTime At,bool Connected)> changes=new();
    internal static string Device{get;private set;}="";
    internal static string WifiBand{get;private set;}="";
    internal static DateTime Started{get;private set;}
    internal static DateTime Ends{get;private set;}
    internal static bool Running=>cts!=null;
    static CancellationTokenSource? cts;

    internal static Sample[] Samples(){lock(samples)return samples.ToArray();}
    internal static Mark[] Marks(){lock(samples)return marks.ToArray();}
    internal static (DateTime At,bool Connected)[] Changes(){lock(samples)return changes.ToArray();}

    internal static void Start(string device,TimeSpan length)
    {
        Stop();
        lock(samples){samples.Clear();marks.Clear();changes.Clear();events=new();}
        Device=device;Started=DateTime.Now;Ends=Started+length;
        var c=cts=new CancellationTokenSource();
        _=Task.Run(()=>Loop(c));
    }
    internal static void Stop(){cts?.Cancel();cts=null;}
    internal static void MarkGlitch()
    {
        var now=DateTime.Now;
        lock(samples)marks.Add(new(now,samples.Where(s=>s.At>=now.AddSeconds(-8)&&s.At<=now.AddSeconds(1)).ToArray()));
    }

    static async Task Loop(CancellationTokenSource source)
    {
        var token=source.Token;
        bool? last=null;int? wifi=null;int tick=0;
        try
        {
            while(!token.IsCancellationRequested&&DateTime.Now<Ends)
            {
                var (cpu,dpc,irq)=Processor();
                double net=NetworkMBps();
                bool? connected=tick%2==0||last==null?Connected(Device):last;
                if(tick%10==0){var w=await Wifi();wifi=w.Signal;if(w.Band.Length>0)WifiBand=w.Band;}
                lock(samples)
                {
                    samples.Add(new(DateTime.Now,cpu,dpc,irq,net,connected,wifi));
                    if(connected!=null&&last!=null&&connected!=last)changes.Add((DateTime.Now,connected.Value));
                }
                last=connected??last;tick++;
                await Task.Delay(1000,token);
            }
        }
        catch(OperationCanceledException){}
        catch{}
        finally{Interlocked.CompareExchange(ref cts,null,source);}  // a newer check keeps its own state
    }

    static (double Cpu,double Dpc,double Irq) Processor()
    {
        try
        {
            using var q=new ManagementObjectSearcher("SELECT PercentProcessorTime,PercentDPCTime,PercentInterruptTime FROM Win32_PerfFormattedData_PerfOS_Processor WHERE Name='_Total'");
            foreach(ManagementObject o in q.Get())using(o)
                return (Convert.ToDouble(o["PercentProcessorTime"]),Convert.ToDouble(o["PercentDPCTime"]),Convert.ToDouble(o["PercentInterruptTime"]));
        }catch{}
        return (0,0,0);
    }
    static double NetworkMBps()
    {
        try
        {
            double total=0;
            using var q=new ManagementObjectSearcher("SELECT BytesTotalPersec FROM Win32_PerfFormattedData_Tcpip_NetworkInterface");
            foreach(ManagementObject o in q.Get())using(o)total+=Convert.ToDouble(o["BytesTotalPersec"]);
            return total/1048576;
        }catch{return 0;}
    }
    /// <summary>A playback device: its name, its endpoint id, whether it belongs to a paired Bluetooth device, and whether it's connected now.</summary>
    internal record Speaker(string Name,string Id,bool Bluetooth,bool Connected)
    {
        public override string ToString()=>Name+(Bluetooth?"  ·  Bluetooth":"")+(Connected?"":"  ·  not connected");
    }
    static readonly System.Text.RegularExpressions.Regex SafeId=new(@"\A[A-Za-z0-9\\&_#{}.\-]{3,260}\z");
    /// <summary>Is the playback endpoint present and working? A Bluetooth speaker's endpoint goes away when the link drops.</summary>
    internal static bool? Connected(string id)
    {
        if(id.Length==0||!SafeId.IsMatch(id))return null;
        try
        {
            using var q=new ManagementObjectSearcher($"SELECT ConfigManagerErrorCode FROM Win32_PnPEntity WHERE DeviceID='{id.Replace("\\","\\\\")}'");
            foreach(ManagementObject o in q.Get())using(o)return Convert.ToInt32(o["ConfigManagerErrorCode"]??0)==0;
            return false;
        }catch{return null;}
    }
    /// <summary>
    /// Every playback endpoint, Bluetooth ones first. A Bluetooth soundbar is recognised by its container id
    /// (the endpoint and the paired Bluetooth device share one) instead of by name, because Windows often
    /// renames the endpoint ("Speakers (2- Soundbar)", "Headphones", the brand only…).
    /// </summary>
    internal static async Task<List<Speaker>> Speakers()
    {
        const string script="""
$bt=@{}
$ids=@(Get-PnpDevice -EA 0 | ?{ $_.InstanceId -match '^(BTHENUM|BTHLE|BTHLEDEVICE|BTHHFENUM)\\' } | %{ $_.InstanceId })
if($ids.Count){ Get-PnpDeviceProperty -InstanceId $ids -KeyName DEVPKEY_Device_ContainerId -EA 0 | %{ if($_.Data){ $bt["$($_.Data)"]=1 } } }
$ep=@(Get-PnpDevice -Class AudioEndpoint -EA 0 | ?{ $_.InstanceId -like 'SWD\MMDEVAPI\{0.0.0.*' })
$cid=@{}
if($ep.Count){ Get-PnpDeviceProperty -InstanceId ($ep | %{ $_.InstanceId }) -KeyName DEVPKEY_Device_ContainerId -EA 0 | %{ $cid[$_.InstanceId]="$($_.Data)" } }
$ep | %{ ($_.FriendlyName,$_.InstanceId,[int]$bt.ContainsKey($cid[$_.InstanceId]),$_.Status) -join "`t" }
""";
        var list=new List<Speaker>();
        try
        {
            foreach(var line in (await Maintenance.PS(script,30000)).Split('\n'))
            {
                var f=line.TrimEnd('\r').Split('\t');
                if(f.Length<4||f[0].Length==0)continue;
                list.Add(new(f[0],f[1],f[2]=="1",f[3].Equals("OK",StringComparison.OrdinalIgnoreCase)));
            }
        }catch{}
        return list.OrderByDescending(x=>x.Bluetooth&&x.Connected).ThenByDescending(x=>x.Bluetooth).ThenByDescending(x=>x.Connected).ThenBy(x=>x.Name).ToList();
    }
    /// <summary>Times of Bluetooth driver events (errors, warnings and link events) since the check started.</summary>
    internal static List<DateTime> BluetoothEventTimes(DateTime from)
    {
        var list=new List<DateTime>();
        long ms=Math.Max(1000,(long)(DateTime.Now-from).TotalMilliseconds+5000);
        const string providers="Provider[@Name='BTHUSB' or @Name='BTHMINI' or @Name='BTHPORT' or @Name='BthEnum' or @Name='BthA2dp' or @Name='Microsoft-Windows-BTH-BTHPORT' or @Name='Microsoft-Windows-BTH-BTHUSB']";
        try
        {
            using var reader=new System.Diagnostics.Eventing.Reader.EventLogReader(new System.Diagnostics.Eventing.Reader.EventLogQuery("System",System.Diagnostics.Eventing.Reader.PathType.LogName,
                $"*[System[{providers} and TimeCreated[timediff(@SystemTime) <= {ms}]]]"));
            for(int i=0;i<500;i++){using var e=reader.ReadEvent();if(e==null)break;if(e.TimeCreated is DateTime t)list.Add(t);}
        }catch{}
        return list;
    }
    internal static async Task<(string Band,int? Signal,int? Channel)> Wifi()
    {
        try
        {
            var r=await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory,"netsh.exe"),"wlan show interfaces",8000);
            string F(string name)=>r.Output.Split('\n').Select(l=>l.Split(':',2)).Where(p=>p.Length==2&&p[0].Trim().Equals(name,StringComparison.OrdinalIgnoreCase)).Select(p=>p[1].Trim()).FirstOrDefault()??"";
            if(!F("State").StartsWith("connected",StringComparison.OrdinalIgnoreCase))return ("",null,null);
            int? signal=int.TryParse(F("Signal").TrimEnd('%'),out var s)?s:null;
            int? channel=int.TryParse(F("Channel"),out var c)?c:null;
            string band=F("Band");
            if(band.Length==0&&channel is int ch)band=ch<=14?"2.4 GHz":"5 GHz";
            return (band,signal,channel);
        }catch{return ("",null,null);}
    }

    static List<DateTime> events=new();
    /// <summary>Call once the check ends, so Bluetooth driver events during the check count as a cause too.</summary>
    internal static void LoadEvents(){var e=BluetoothEventTimes(Started);lock(samples)events=e;}

    /// <summary>What was going on at one glitch: each flag is a possible cause seen in the seconds before it.</summary>
    internal record Cause(bool Network,bool Driver,bool Cpu,bool Disconnect,bool Event);
    static double Median(IEnumerable<double> v){var a=v.OrderBy(x=>x).ToArray();return a.Length==0?0:a[a.Length/2];}
    static double NetLimit(Sample[] all)=>Math.Max(2,Median(all.Select(s=>s.NetMBps))*4);   // well above this check's normal traffic
    static Cause Flags(Sample[] w,DateTime at,Sample[] all,DateTime[] drops,List<DateTime> ev)=>new(
        w.Any(s=>s.NetMBps>=NetLimit(all)),
        w.Any(s=>s.Dpc+s.Irq>=5),
        w.Any(s=>s.Cpu>=90),
        w.Any(s=>s.Connected==false)||drops.Any(d=>Math.Abs((d-at).TotalSeconds)<=10),
        ev.Any(t=>(at-t).TotalSeconds is >=-3 and <=12));
    internal static Cause CauseAt(Mark m)
    {
        var all=Samples();List<DateTime> ev;lock(samples)ev=events;
        return Flags(m.Window,m.At,all,Changes().Where(c=>!c.Connected).Select(c=>c.At).ToArray(),ev);
    }
    internal static string Describe(Cause c)
    {
        var p=new List<string>();
        if(c.Disconnect)p.Add("speaker dropped");
        if(c.Event)p.Add("Bluetooth driver event");
        if(c.Driver)p.Add("driver delay");
        if(c.Network)p.Add("network burst");
        if(c.Cpu)p.Add("CPU full");
        return p.Count==0?"nothing on the PC":string.Join(", ",p);
    }

    /// <summary>
    /// Which cause explains the glitches. A cause counts only if it was there at most of the marked glitches
    /// AND clearly more often than during the rest of the check – a download that happened to overlap one
    /// glitch is reported as a coincidence, not as the answer.
    /// </summary>
    internal static List<(bool Warn,string Text)> Verdict()
    {
        var all=Samples();var m=Marks();
        var list=new List<(bool,string)>();
        if(all.Length<10){list.Add((false,"Too short to judge – run the check for at least two minutes while the sound plays."));return list;}
        var drops=Changes().Where(c=>!c.Connected).ToArray();
        if(drops.Length>0)list.Add((true,$"The speaker disconnected {drops.Length}× ({string.Join(", ",drops.Select(c=>c.At.ToString("T")))}). That's a lost link, not just noise: move the laptop closer or into line of sight, and turn on “Keep Bluetooth always powered” above."));
        if(m.Length==0)
        {
            list.Add((false,"No glitch was marked. Run it again and press “I heard a glitch” the moment it happens – that's what lets FusionDeck line the causes up."));
            if(WifiBand.StartsWith("2.4"))list.Add((true,"Wi-Fi is on 2.4 GHz, which shares airwaves with Bluetooth. If your router has 5 GHz, use it."));
            return list;
        }
        // one glitch heard twice within a few seconds is one event
        var distinct=new List<Mark>();
        foreach(var x in m.OrderBy(x=>x.At))if(distinct.Count==0||(x.At-distinct[^1].At).TotalSeconds>6)distinct.Add(x);
        var causes=distinct.Select(CauseAt).ToList();
        int n=causes.Count;
        // how often each cause shows up in an ordinary 9-second stretch without a glitch, for comparison
        List<DateTime> ev;lock(samples)ev=events;
        var dropTimes=drops.Select(d=>d.At).ToArray();
        var baseline=new List<Cause>();
        for(int i=8;i<all.Length;i+=3)
        {
            var at=all[i].At;
            if(m.Any(x=>Math.Abs((x.At-at).TotalSeconds)<15))continue;
            baseline.Add(Flags(all[(i-8)..(i+1)],at,all,dropTimes,ev));
        }
        string Share(int k)=>k==n?(n==1?"the glitch":$"all {n} glitches"):$"{k} of {n} glitches";
        var found=new List<string>();
        void Judge(Func<Cause,bool> pick,string name,string fix)
        {
            int k=causes.Count(pick);if(k==0)return;
            double inGlitch=(double)k/n,normal=baseline.Count==0?0:(double)baseline.Count(pick)/baseline.Count;
            if(inGlitch>=0.5&&inGlitch>=normal*2+0.15){list.Add((true,$"{name} at {Share(k)} (only {normal:P0} of the time otherwise). {fix}"));found.Add(name);}
            else list.Add((false,$"{name} at {Share(k)}, but also {normal:P0} of the time when the sound was fine – a coincidence, not the cause."));
        }
        Judge(c=>c.Disconnect,"The speaker dropped","Bring the laptop closer or into line of sight of the soundbar; turn on “Keep Bluetooth always powered”.");
        Judge(c=>c.Event,"Bluetooth driver events","Open the Bluetooth log above for those times, then update the Bluetooth driver from the laptop maker (AMD/MediaTek/Intel/Realtek) and try “Reset adapter”.");
        Judge(c=>c.Driver,"Driver delay (DPC/interrupts over 5%)","A busy driver starves the audio stream – update the Wi-Fi, Bluetooth and graphics drivers; LatencyMon (free) names the driver.");
        Judge(c=>c.Network,$"Network bursts (over {NetLimit(all):0.#} MB/s)",WifiBand.StartsWith("2.4")?"Bluetooth and 2.4 GHz Wi-Fi share airwaves – connect to the router's 5 GHz network.":"The Wi-Fi card and Bluetooth share one antenna on most laptops – pause big downloads, cloud sync or game updates while listening.");
        Judge(c=>c.Cpu,"CPU at 90 %+","Close heavy apps or use Balanced mode while listening.");
        int none=causes.Count(c=>c==new Cause(false,false,false,false,false));
        if(found.Count==0)
            list.Insert(0,(true,$"Nothing on the PC explains it: {Share(none)} came while the laptop was calm (no download, low CPU, no driver delay, link up). "+
                "That points at the radio path or the soundbar: distance, walls, the laptop lid or a body between them, a phone/TV also connected to the soundbar, or 2.4 GHz devices nearby (microwave, wireless mouse dongle, USB 3 drive next to the laptop). "+
                "Test: play the same music from a phone at the same spot – if the phone also crackles, it's the soundbar or the room; if not, try the laptop on the other side of the room or with a USB Bluetooth adapter on an extension cable."));
        else list.Insert(0,(true,"Most likely cause: "+string.Join(" + ",found)+"."));
        if(WifiBand.StartsWith("2.4")&&!found.Any(f=>f.StartsWith("Network")))list.Add((false,"Wi-Fi is on 2.4 GHz, which shares airwaves with Bluetooth – 5 GHz is worth trying anyway."));
        return list;
    }
    internal static IEnumerable<string> Csv()
    {
        yield return "Time,CPU %,DPC %,Interrupt %,Network MB/s,Speaker connected,Wi-Fi signal %,Glitch marked";
        var m=Marks().Select(x=>x.At).ToArray();
        foreach(var s in Samples())
            yield return string.Join(",",s.At.ToString("HH:mm:ss"),s.Cpu.ToString("0"),s.Dpc.ToString("0.0"),s.Irq.ToString("0.0"),s.NetMBps.ToString("0.00"),
                s.Connected switch{true=>"yes",false=>"no",_=>""},s.WifiSignal?.ToString()??"",m.Any(t=>Math.Abs((t-s.At).TotalSeconds)<1)?"yes":"");
    }
}
