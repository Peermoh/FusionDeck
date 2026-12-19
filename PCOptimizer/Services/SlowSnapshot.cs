using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;

namespace PCOptimizer.Services;

internal static class SlowSnapshot
{
    [StructLayout(LayoutKind.Sequential)]
    struct Io { public ulong Reads,Writes,Other,ReadBytes,WriteBytes,OtherBytes; }
    [DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(IntPtr h,out Io value);
    // Optional x64 SystemFullProcessInformation. Unsupported layouts or access denial fall back to general I/O.
    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int kind,[Out] byte[] data,int size,out int used);
    internal static Dictionary<int,ulong> ParseDisk(ReadOnlySpan<byte> data)
    {
        var rows=new Dictionary<int,ulong>();
        while(data.Length>=256)
        {
            int next=BitConverter.ToInt32(data),count=BitConverter.ToInt32(data[4..]);
            int length=next==0?data.Length:next;
            if(length<296||length>data.Length||count<0||count>(length-296)/136)return new();
            int offset=256+136*count;
            long pid=BitConverter.ToInt64(data[80..]);
            ulong read=BitConverter.ToUInt64(data[offset..]),written=BitConverter.ToUInt64(data[(offset+8)..]);
            if(pid<0||pid>int.MaxValue||written>ulong.MaxValue-read)return new();
            rows[(int)pid]=read+written;
            if(next==0)return rows;
            data=data[next..];
        }
        return new();
    }
    static Dictionary<int,ulong> DiskUsers()
    {
        if(RuntimeInformation.ProcessArchitecture!=Architecture.X64||!OperatingSystem.IsWindowsVersionAtLeast(10))return new();
        try
        {
            int size=2<<20;
            while(size<=32<<20)
            {
                byte[] buffer=new byte[size];
                int status=NtQuerySystemInformation(0x94,buffer,size,out int used);
                if(status==0&&used>0&&used<=size)return ParseDisk(buffer.AsSpan(0,used));
                if(status!=unchecked((int)0xC0000004))break;
                size*=2;
            }
        }
        catch{}
        return new();
    }
    record Row(string Name,double Cpu,long Mb,ulong? Io);
    static Dictionary<(int,long),Row> Processes()
    {
        var rows=new Dictionary<(int,long),Row>();
        foreach(var p in Process.GetProcesses())
        using(p)
        {
            try
            {
                if(p.Id==0)continue;
                var key=(p.Id,p.StartTime.ToUniversalTime().Ticks);
                rows[key]=new(p.ProcessName,p.TotalProcessorTime.TotalSeconds,p.WorkingSet64/1048576,
                    GetProcessIoCounters(p.Handle,out var io)?io.ReadBytes+io.WriteBytes:null);
            }
            catch { /* protected or exited */ }
        }
        return rows;
    }
    static (ulong bytes,ulong idle,ulong time)? Disk()
    {
        try
        {
            using var q=new ManagementObjectSearcher("SELECT DiskBytesPersec,PercentIdleTime,Timestamp_Sys100NS FROM Win32_PerfRawData_PerfDisk_PhysicalDisk WHERE Name='_Total'");
            using var results=q.Get();
            foreach(ManagementObject x in results)using(x)
                return (Convert.ToUInt64(x["DiskBytesPersec"]),Convert.ToUInt64(x["PercentIdleTime"]),Convert.ToUInt64(x["Timestamp_Sys100NS"]));
        }
        catch{}
        return null;
    }
    internal static string Summary(double cpu,uint memory,double? busy,double? temp,string topCpu,string topRam)
    {
        var reasons=new List<string>();
        if(cpu>=80)reasons.Add($"The CPU averaged {cpu:0}% usage. {topCpu} used the most processing time.");
        if(memory>=85)reasons.Add($"Memory is {memory}% full. {topRam} has the largest working set.");
        if(busy>=85)reasons.Add($"Storage was busy {busy:0}% of the time. File transfers may be slowing other apps.");
        if(temp>=85)reasons.Add($"The sensor reached {temp:0} \u00b0C. Check cooling if this continues.");
        return reasons.Count==0?"No sustained CPU, memory or disk pressure detected in the available readings. Try again during the slowdown.":string.Join(" ",reasons);
    }
    internal record Metric(string Name,string Value,double? Percent,bool Review,string Hint,string[][] Rows);
    internal record Result(string Summary,string Power,string Heat,bool Hot,Metric[] Metrics,string Details);
    public static async Task<string> Capture(IProgress<int> progress,CancellationToken token)=>(await Measure(progress,token)).Details;
    internal static async Task<Result> Measure(IProgress<int> progress,CancellationToken token)
    {
        var monitor=new SystemMonitor();
        using var tcp=new AppTraffic();
        var network=new Dictionary<string,double>();
        bool tcpOk=true;
        void SampleNet(double seconds)
        {
            try{foreach(var x in tcp.Sample())network[x.Name]=network.GetValueOrDefault(x.Name)+(x.Up+x.Down)*seconds;}
            catch{tcpOk=false;}
        }
        var diskStart=Task.Run(Disk);
        var tempStart=Task.Run(TemperatureService.ReadCelsius);
        var start=Processes();
        var initialDisk=DiskUsers();
        monitor.GetCpuUsage();
        SampleNet(0);
        var timer=Stopwatch.StartNew();
        double prev=0;
        for(int i=1;i<=10;i++)
        {
            await Task.Delay(Math.Max(1,i*1000-(int)timer.ElapsedMilliseconds),token);
            var now=timer.Elapsed.TotalSeconds;
            SampleNet(now-prev);prev=now;
            progress.Report(i);
        }
        double cpu=monitor.GetCpuUsage();
        var mem=monitor.GetMemory();
        var end=Processes();
        var finalDisk=DiskUsers();
        double elapsed=timer.Elapsed.TotalSeconds;
        var diskEnd=Task.Run(Disk);
        var tempEnd=Task.Run(TemperatureService.ReadCelsius);
        await Task.WhenAny(Task.WhenAll(new Task[]{diskStart,diskEnd,tempStart,tempEnd}),Task.Delay(2500,token));
        token.ThrowIfCancellationRequested();
        double? busy=null;
        string disk="Physical disk counters unavailable";
        if(diskStart.IsCompletedSuccessfully&&diskEnd.IsCompletedSuccessfully&&diskStart.Result is {} a&&diskEnd.Result is {} b&&b.time>a.time&&b.idle>=a.idle&&b.bytes>=a.bytes)
        {
            busy=Math.Clamp(100.0-100.0*(b.idle-a.idle)/(b.time-a.time),0,100);
            disk=$"Disk   {busy:0}% busy   {(b.bytes-a.bytes)*1e7/(b.time-a.time)/1048576:0.0} MiB/s";
        }
        double? temp=new[]{tempStart,tempEnd}.Where(t=>t.IsCompletedSuccessfully).Select(t=>t.Result).DefaultIfEmpty(null).Max();
        var app=end.GroupBy(p=>p.Value.Name).Select(g=>new {
            Name=g.Key,Ram=g.Sum(x=>x.Value.Mb),
            Cpu=g.Sum(x=>start.TryGetValue(x.Key,out var old)?Math.Max(0,x.Value.Cpu-old.Cpu):0)*100/elapsed/Environment.ProcessorCount,
            Disk=g.Sum(x=>start.ContainsKey(x.Key)&&initialDisk.TryGetValue(x.Key.Item1,out var old)&&finalDisk.TryGetValue(x.Key.Item1,out var n)&&n>=old?(double)(n-old):0)/1048576/elapsed,
            Io=g.Sum(x=>start.TryGetValue(x.Key,out var old)&&x.Value.Io is ulong n&&old.Io is ulong o&&n>=o?(double)(n-o):0)/1048576/elapsed
        }).ToArray();
        string Top(IEnumerable<(string name,double value)> rows,string unit)
        {
            var parts=rows.Where(r=>r.value>0).OrderByDescending(r=>r.value).Take(3).Select(r=>$"{r.name} {r.value:0.#}{unit}").ToArray();
            return parts.Length==0?"No activity measured":string.Join("    /    ",parts);
        }
        var mode=PerformanceService.GetPowerMode()??"Mode unavailable";
        string source=System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus switch
        {
            System.Windows.Forms.PowerLineStatus.Online=>"Plugged in",
            System.Windows.Forms.PowerLineStatus.Offline=>"On battery",
            _=>"Power source unknown"
        };
        string heat=temp is {} t?$"Thermal sensor {t:0} \u00b0C":"Temperature unavailable";
        var gpu=AsusAcpi.Instance?.GpuTempC();
        if(gpu!=null)heat+=$"   GPU {gpu} \u00b0C";
        var prime=app.MaxBy(x=>x.Cpu);
        string summary=Summary(cpu,mem.loadPercent,busy,temp,prime?.Name??"An app",app.MaxBy(x=>x.Ram)?.Name??"An app");
        if(cpu>=80&&prime is {Cpu:<=0})summary=summary.Replace($"{prime.Name} used the most processing time.","The top CPU user could not be identified.");
        var details=summary+
            $"\n\nCPU   {cpu:0}%    |    "+Top(app.Select(x=>(x.Name,x.Cpu)),"%")+
            $"\nMemory   {mem.loadPercent}%    |    "+Top(app.Select(x=>(x.Name,(double)x.Ram))," MiB")+
            "\n"+disk+(app.Any(x=>x.Disk>0)?"\nDisk users    "+Top(app.Select(x=>(x.Name,x.Disk))," MiB/s"):"\nNo per-app disk transfers recorded.")+
            "\nApp I/O (includes network and device traffic)    "+Top(app.Select(x=>(x.Name,x.Io))," MiB/s")+
            "\nTCP up + down    "+Top(network.Select(x=>(x.Key,x.Value/elapsed))," KiB/s")+(tcpOk?"":" (limited access)")+
            $"\n{heat}    /    {source}    /    {mode}"+
            "\nProtected and short-lived apps, UDP and QUIC may be missing.";
        string[][] Rows(IEnumerable<(string Name,double Value)> values,string suffix)=>values.Where(x=>x.Value>0)
            .OrderByDescending(x=>x.Value).Take(3).Select(x=>new[]{x.Name,x.Value<0.1?"<0.1"+suffix:x.Value.ToString("N1")+suffix}).ToArray();
        var tcpRows=network.Select(x=>(x.Key,x.Value/elapsed)).ToArray();
        return new(summary,$"{source}  ·  {mode}",heat,temp>=85,[
            new("CPU",$"{cpu:0}%",cpu,cpu>=80,cpu>=80?"Check the busiest app before starting another task.":"Average CPU use",Rows(app.Select(x=>(x.Name,x.Cpu)),"%")),
            new("Memory",$"{mem.loadPercent}%",mem.loadPercent,mem.loadPercent>=85,mem.loadPercent>=85?"Save your work and close unused apps.":"Memory in use at the end of the check",Rows(app.Select(x=>(x.Name,(double)x.Ram))," MiB")),
            new("Disk",busy.HasValue?$"{busy:0}% busy":"Unavailable",busy,busy>=85,busy>=85?"Wait for file transfers to finish and check again.":busy.HasValue?disk.Replace("Disk   ",""):"Physical drive counters could not be read.",Rows(app.Select(x=>(x.Name,x.Disk))," MiB/s")),
            new("TCP traffic",tcpOk||tcpRows.Length>0?$"{tcpRows.Sum(x=>x.Item2):N1} KiB/s":"Unavailable",null,false,tcpOk?"Upload + download · observed TCP connections only":"Some connections were inaccessible",Rows(tcpRows," KiB/s"))
        ],details);
    }
}
