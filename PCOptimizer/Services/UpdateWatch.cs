using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PCOptimizer.Services;

/// <summary>
/// Opt-in background check for app updates. When the PC has been idle (no keyboard or mouse input for 10 minutes),
/// is on mains power and the CPU is quiet, it runs the same WinGet check as the App updates page, at most once
/// every 6 hours, and keeps the list so the page can show it straight away. It never installs anything.
/// The preference and the last result are stored in %LocalAppData%\PCOptimizer\update-check.json.
/// </summary>
internal static class UpdateWatch
{
    internal sealed class State
    {
        public bool Enabled {get;set;}
        public DateTime LastCheckUtc {get;set;}
        public bool LastCheckWasIdle {get;set;}
        public string? Error {get;set;}
        public List<Maintenance.Package> Packages {get;set;}=[];
    }
    internal static readonly TimeSpan MinGap=TimeSpan.FromHours(6),IdleNeeded=TimeSpan.FromMinutes(10);
    static string FilePath=>Path.Combine(AppSettings.Folder,"update-check.json");
    static State? state;
    static readonly object Gate=new();
    internal static event Action? Changed;
    internal static bool Running {get;private set;}

    internal static State Current
    {
        get{
            lock(Gate){
                if(state!=null)return state;
                try{state=File.Exists(FilePath)?JsonSerializer.Deserialize<State>(File.ReadAllText(FilePath)):null;}catch{}
                return state??=new State();
            }
        }
    }
    static void Save()
    {
        try{
            Directory.CreateDirectory(AppSettings.Folder);
            lock(Gate)File.WriteAllText(FilePath,JsonSerializer.Serialize(Current));
        }catch{}
    }
    internal static void SetEnabled(bool on)
    {
        Current.Enabled=on;Save();
        if(on)Start();
        Changed?.Invoke();
    }
    /// <summary>Remember a result from a manual check too, so the page and the idle check share it.</summary>
    internal static void Remember(List<Maintenance.Package> packages,bool idle)
    {
        var s=Current;
        s.Packages=packages;s.LastCheckUtc=DateTime.UtcNow;s.LastCheckWasIdle=idle;s.Error=null;Save();
        Changed?.Invoke();
    }

    [StructLayout(LayoutKind.Sequential)]struct LastInput{public uint Size,Time;}
    [DllImport("user32.dll")]static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("kernel32.dll")]static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    internal static TimeSpan? IdleFor()
    {
        var info=new LastInput{Size=(uint)Marshal.SizeOf<LastInput>()};
        return GetLastInputInfo(ref info)?TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount-info.Time)):null;
    }
    static bool OnMains()=>System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus==System.Windows.Forms.PowerLineStatus.Online;
    static async Task<double?> CpuPercent()
    {
        if(!GetSystemTimes(out var i1,out var k1,out var u1))return null;
        await Task.Delay(1500).ConfigureAwait(false);
        if(!GetSystemTimes(out var i2,out var k2,out var u2))return null;
        double total=(k2-k1)+(u2-u1);
        return total<=0?null:100*(1-(i2-i1)/total);
    }
    /// <summary>Plain-English reason the idle check is waiting, or null if it may run now.</summary>
    internal static string? Waiting()
    {
        var s=Current;
        if(!s.Enabled)return "Off";
        if(DateTime.UtcNow-s.LastCheckUtc<MinGap)return $"Next check after {(s.LastCheckUtc+MinGap).ToLocalTime():t}";
        if(!OnMains())return "Waiting for the charger to be connected";
        if(IdleFor() is not {} idle||idle<IdleNeeded)return "Waiting for the PC to be idle for 10 minutes";
        return null;
    }

    static System.Windows.Threading.DispatcherTimer? timer;
    /// <summary>Starts the once-a-minute idle test (UI thread). Does nothing until the user turns the check on.</summary>
    internal static void Start()
    {
        if(timer!=null)return;
        timer=new(){Interval=TimeSpan.FromMinutes(1)};
        timer.Tick+=async (_,_)=>{try{await Tick();}catch{}};
        timer.Start();
    }
    static async Task Tick()
    {
        if(Running||Waiting()!=null)return;
        if(await CpuPercent() is not {} cpu||cpu>20)return;
        Running=true;Changed?.Invoke();
        try{
            var list=await Task.Run(Maintenance.Updates);
            Remember(list,true);
            if(list.Count>0)ActivityLog.Add("App updates",$"Idle check found {list.Count} app update{(list.Count==1?"":"s")}. Nothing was installed.");
        }catch(Exception ex){
            var s=Current;s.LastCheckUtc=DateTime.UtcNow;s.Error=ex.Message.Length>240?ex.Message[..240]:ex.Message;Save();
        }finally{Running=false;Changed?.Invoke();}
    }
}
