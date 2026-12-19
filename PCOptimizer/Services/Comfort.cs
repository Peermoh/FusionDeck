using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

internal static class Comfort
{
    static AppSettings S=>AppSettings.Current;
    static readonly Guid Lid=new("BA3E0F4D-B817-4094-A2D1-D56379E6A0F3");
    [DllImport("user32.dll",SetLastError=true)] static extern IntPtr RegisterPowerSettingNotification(IntPtr window,ref Guid setting,int flags);
    [DllImport("user32.dll")] static extern bool UnregisterPowerSettingNotification(IntPtr subscription);
    static HwndSource? window;
    static IntPtr subscription;
    static readonly DispatcherTimer Timer=new(){Interval=TimeSpan.FromSeconds(5)};
    static readonly SemaphoreSlim Changes=new(1,1);
    static bool? closed;
    static bool triggered,checking,sleeping,entered;
    static volatile bool quitting;
    static int hot,epoch;
    static DateTime next;
    static Action<string>? notify;
    internal static string QuietStatus="Waiting for schedule.";
    internal static string BagStatus="Waiting for lid information.";
    internal static bool HasLid=>closed.HasValue;
    internal static bool InRange(int now,int start,int end)=>start is >=0 and <1440&&end is >=0 and <1440&&
        (start<end?now>=start&&now<end:start>end&&(now>=start||now<end));
    internal static bool Due=>S.QuietEnabled&&InRange((int)DateTime.Now.TimeOfDay.TotalMinutes,S.QuietFrom,S.QuietTo);
    internal static bool CanSleep(bool enabled,bool? shut,double? degrees,int count,bool fired)=>
        enabled&&shut==true&&degrees is >=85 and <120&&count>=3&&!fired;
    internal static void Start(Action<string> message)
    {
        notify=message;
        try
        {
            window=new HwndSource(new HwndSourceParameters("FusionDeck power notifications"){WindowStyle=0,Width=0,Height=0});
            window.AddHook(Hook);
            var id=Lid;
            subscription=RegisterPowerSettingNotification(window.Handle,ref id,0);
            if(subscription==IntPtr.Zero)BagStatus="Lid notifications unavailable.";
        }
        catch{BagStatus="Lid notifications unavailable.";}
        Timer.Tick+=Tick;Timer.Start();
        next=DateTime.Now.AddSeconds(12);
        if(HasRestore){entered=true;QuietStatus="Previous scheduled changes pending restoration.";}
    }
    static IntPtr Hook(IntPtr hwnd,int msg,IntPtr wp,IntPtr lp,ref bool handled)
    {
        if(msg!=0x218)return IntPtr.Zero;
        if(wp==0x8013&&lp!=IntPtr.Zero&&Marshal.PtrToStructure<Guid>(lp)==Lid&&Marshal.ReadInt32(lp,16)==4)
        {
            int state=Marshal.ReadInt32(lp,20);
            closed=state is 0 or 1?state==0:null;
            epoch++;hot=0;
            if(closed==false)triggered=false;
            BagStatus=closed switch{true=>"Lid closed.",false=>"Lid open.",_=>"Unknown lid state."};
        }
        if(wp==0x12||wp==7)
        {
            epoch++;hot=0;next=DateTime.Now.AddSeconds(10);
            if(sleeping)
            {
                sleeping=false;
                window?.Dispatcher.BeginInvoke(new Action(()=>Notice("Bag mode requested sleep after three hot readings with the lid closed. Check ventilation.")));
            }
        }
        return IntPtr.Zero;
    }
    static void Notice(string text)
    {
        BagStatus=text;
        ActivityLog.Add("Bag mode",text);
        try{notify?.Invoke(text);}catch{}
    }
    internal static void ResetReadings(){epoch++;hot=0;}
    static async void Tick(object? sender,EventArgs e)
    {
        if(quitting)return;
        try
        {
            if(!checking&&S.BagEnabled&&closed==true&&!triggered)
            {
                checking=true;
                try
                {
                    var id=epoch;
                    var t=await Task.Run(TemperatureService.ReadCelsius).WaitAsync(TimeSpan.FromSeconds(4));
                    if(quitting||id!=epoch||!S.BagEnabled)return;
                    hot=t is >=85 and <120?hot+1:0;
                    BagStatus=t==null?"No temperature reading. Sleep protection inactive.":$"Lid closed   {t:0} \u00b0C   /   {hot} of 3 hot samples";
                    if(CanSleep(S.BagEnabled,closed,t,hot,triggered))
                    {
                        sleeping=triggered=true;
                        ActivityLog.Add("Bag mode",$"Closed lid at {t:0} C. Requesting sleep.");
                        bool ok=false;
                        try
                        {
                            ok=System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend,false,false);
                        }
                        finally
                        {
                            if(!ok){sleeping=false;Notice("Windows did not accept sleep. Check the laptop immediately.");}
                        }
                    }
                }
                catch{hot=0;BagStatus="Temperature check or sleep failed.";}
                finally{checking=false;}
            }
            if(DateTime.Now>=next)
            {
                next=DateTime.Now.AddSeconds(20);
                if(Changes.CurrentCount>0&&(Due!=entered||!Due&&HasRestore))await Sync();
            }
        }
        catch(Exception ex){QuietStatus=ex.Message;}
    }
    static bool HasRestore=>S.QuietRestoreFan>=0||S.QuietRestoreHz>0||S.QuietRestoreGpu;
    static bool SafeFan=>!DirectFan.Running&&FanSettings.Method=="modes"&&!S.AsusCustomCurves&&S.AsusSpl==0&&S.AsusSppt==0&&S.AsusFppt==0;
    static bool Busy=>ThermalGuard.Level>0||StressTest.Running||CurveTrial.Pending;
    static bool Single=>System.Windows.Forms.Screen.AllScreens.Length==1;
    internal static async Task Sync(bool stop=false)
    {
        await Changes.WaitAsync();
        try
        {
            if(stop||!Due||quitting)
            {
                entered=false;
                if(HasRestore)await Task.Run(Restore);
                QuietStatus=HasRestore?"Restore incomplete. Retrying when available.":S.QuietEnabled?"Outside quiet hours.":"Quiet hours off.";
                return;
            }
            if(entered)return;
            if(Busy){QuietStatus="Deferred during thermal protection or testing.";return;}
            string conflict=await Task.Run(DeviceTools.Conflict);
            if(conflict.Length!=0){QuietStatus=conflict;return;}
            if(!Due||quitting)return;
            var status=await Task.Run(Apply);
            entered=true;QuietStatus=status;
            ActivityLog.Add("Quiet hours",status);
        }
        catch(Exception ex){QuietStatus="Quiet hours error. "+ex.Message;}
        finally{Changes.Release();}
    }
    static void Remember()
    {
        if(!S.TrySave())throw new InvalidOperationException("Could not save the previous setting. Change skipped.");
    }
    static async Task<string> Apply()
    {
        var notes=new List<string>();
        var a=AsusAcpi.Instance;
        if(!quitting&&Due&&!Busy&&SafeFan&&a!=null&&a.Get(AsusAcpi.PerformanceMode) is int fan&&fan is 0 or 1)
        {
            S.QuietRestoreFan=fan;Remember();
            notes.Add(a.SetMode(AsusAcpi.ModeSilent)?"Silent":"Fan change unconfirmed");
        }
        else notes.Add("Fans unchanged");
        int hz=DisplayRate.Current();
        if(!quitting&&Due&&!Busy&&Single&&!S.AsusRefreshAuto&&hz>60&&DisplayRate.Rates().Contains(60))
        {
            S.QuietRestoreHz=hz;Remember();
            notes.Add(DisplayRate.Set(60,null,true)?"60 Hz":"Refresh change failed");
        }
        else notes.Add("Display unchanged");
        if(!quitting&&Due&&!Busy&&Single&&!S.AsusGpuAuto&&AsusControl.CurrentGpuMode()==AsusControl.GpuMode.Standard&&NvidiaGpu.SmiPath is {} smi)
        {
            var r=await ProcessRunner.RunAsync(smi,"--query-gpu=utilization.gpu --format=csv,noheader,nounits",4000);
            if(!quitting&&Due&&!Busy&&Single&&r.ExitCode==0&&int.TryParse(r.Output.Trim(),out int usage)&&usage==0&&AsusControl.CurrentGpuMode()==AsusControl.GpuMode.Standard)
            {
                S.QuietRestoreGpu=true;Remember();
                notes.Add(AsusControl.SetGpuMode(AsusControl.GpuMode.Eco).ok?"GPU Eco":"Eco unconfirmed");
            }
            else notes.Add("GPU busy or unknown");
        }
        else notes.Add("GPU unchanged");
        return string.Join("   /   ",notes);
    }
    static void Restore()
    {
        if(Busy)return;
        if(S.QuietRestoreGpu)
        {
            var gpu=AsusControl.CurrentGpuMode();
            if(gpu is AsusControl.GpuMode.Standard or AsusControl.GpuMode.Ultimate||
                gpu==AsusControl.GpuMode.Eco&&AsusControl.SetGpuMode(AsusControl.GpuMode.Standard).ok)S.QuietRestoreGpu=false;
        }
        if(S.QuietRestoreHz>0&&Single&&DisplayRate.Current() is int current&&current>0&&
            (current!=60||DisplayRate.Set(S.QuietRestoreHz,null,true)))S.QuietRestoreHz=0;
        if(S.QuietRestoreFan is 0 or 1&&AsusAcpi.Instance is {} a&&a.Get(AsusAcpi.PerformanceMode) is int mode&&mode>=0&&
           (mode!=AsusAcpi.ModeSilent||!SafeFan||a.SetMode(S.QuietRestoreFan)))S.QuietRestoreFan=-1;
        S.Save();
    }
    internal static async Task Stop()
    {
        quitting=true;Timer.Stop();
        if(subscription!=IntPtr.Zero)UnregisterPowerSettingNotification(subscription);
        window?.Dispose();
        await Sync(true);
    }
}
