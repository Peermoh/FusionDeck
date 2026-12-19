using System.IO;
using System.Windows.Threading;
namespace PCOptimizer.Services;

internal static class Reports
{
    static readonly DispatcherTimer clock = new(){Interval=TimeSpan.FromSeconds(1)};
    static DateTime next;
    static readonly Dictionary<(int,string),Stats> games=new();
    public static bool Recording {get;private set;}
    internal record Point(DateTime At,double? Charge,double? Health,long Capacity,int? Cycles);
    public static Point[] History()=>Read("ChargeTrend").Select(line=>{
        try{return System.Text.Json.JsonSerializer.Deserialize<Point>(line);}catch{return null;}
    }).OfType<Point>().Reverse().ToArray();
    public static string Status="Waiting for battery data";
    public static string Error="";
    public static event Action? Changed;
    public static string Live => string.Join("\n",games.Values.Select(s=>s.ToString()));
    internal class Stats(string name)
    {
        readonly DateTime start=DateTime.Now;
        readonly List<double> frames=new();
        double sum,min=double.MaxValue,max,peak;
        int n;
        public void Add(FpsSample f){
            frames.Add(f.Fps);n++;sum+=f.Fps;min=Math.Min(min,f.Fps);max=Math.Max(max,f.Fps);
            peak=Math.Max(peak,f.CpuTemp??0);
        }
        public string Curve()=>System.Text.Json.JsonSerializer.Serialize(frames.TakeLast(1800));
        public override string ToString()=>$"{start:g}   {name}   {TimeSpan.FromSeconds(n):hh\\:mm\\:ss} sampled   FPS {sum/n:0.0} avg / {min:0} min / {max:0} max"+(peak>0?$"   CPU peak {peak:0} °C":"");
    }
    static string FileFor(string kind)=>Path.Combine(AppSettings.Folder,kind+".txt");
    public static string[] Read(string kind){
        try{return File.Exists(FileFor(kind))?File.ReadAllLines(FileFor(kind)):[];}
        catch(Exception ex){Error=ex.Message;return [];}
    }
    internal static void Append(string kind,string row,int limit){
        try{
            Directory.CreateDirectory(AppSettings.Folder);
            string path=FileFor(kind);
            var lines=File.Exists(path)?File.ReadAllLines(path):Array.Empty<string>();
            File.WriteAllLines(path+".tmp",lines.Prepend(row).Take(limit));
            File.Move(path+".tmp",path,true);
        }catch(Exception ex){Error=ex.Message;}
    }
    public static void Start(){
        clock.Tick+=Tick;clock.Start();Tick(null,EventArgs.Empty);
    }
    static async void Tick(object? sender,EventArgs e){
        if(Recording && FpsMonitor.Current is { Fps:>0 } f){
            var key=(f.ProcessId,f.Game);
            if(!games.TryGetValue(key,out var stats))games[key]=stats=new Stats(f.Game);
            stats.Add(f);Changed?.Invoke();
        }
        if(DateTime.UtcNow<next)return;
        next=DateTime.UtcNow.AddMinutes(15);
        try{
            var b=await Task.Run(BatteryHealth.Read);
            Status=b.Present?b.Summary:"No battery data available";
            if(b.Present&&b.FullMWh>0){
                var last=Observations.Load<Point>("MonthlyCapacity").LastOrDefault();
                if(last==null||last.At.Month!=DateTime.Now.Month||last.At.Year!=DateTime.Now.Year)
                    Append("MonthlyCapacity",System.Text.Json.JsonSerializer.Serialize(new Point(DateTime.Now,b.ChargePercent,b.HealthPercent,b.FullMWh,b.Cycles)),24);
            }
            if(b.Present)Append("ChargeTrend",System.Text.Json.JsonSerializer.Serialize(new Point(DateTime.Now,b.ChargePercent,b.HealthPercent,b.FullMWh,b.Cycles)),2880);
            if(b.Present)Append("Battery", $"{DateTime.Now:g}   {(b.OnAc?"Plugged in":"Battery")}   {b.ChargePercent?.ToString("0'%'")??"Charge unavailable"}   {Status}",2880);
        }catch(Exception ex){Status=ex.Message;}
        Changed?.Invoke();
    }
    public static void Record(){if(Recording)return;games.Clear();Error="";FpsMonitor.Acquire();if(FpsMonitor.Problem is string issue){Error=issue;FpsMonitor.Release();}else Recording=true;Changed?.Invoke();}
    public static void Stop(){
        if(!Recording)return;
        Recording=false;FpsMonitor.Release();
        foreach(var s in games.Values){
            Append("Games",s.ToString(),100);
            Append("FrameTrend",s.Curve(),100);
        }
        Error=games.Count==0?"No supported game frames detected.":Error;
        games.Clear();Changed?.Invoke();
    }
}
