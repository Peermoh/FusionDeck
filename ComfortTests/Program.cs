using PCOptimizer.Services;

// Never start the real power listener. Sync only calls the mocks below.
static void Require(bool condition){if(!condition)throw new Exception("Check failed");}
Require(Comfort.InRange(1380,1320,420)&&Comfort.InRange(0,1320,420)&&!Comfort.InRange(420,1320,420));
Require(!Comfort.InRange(12,45,45)&&Comfort.InRange(20,10,30));
Require(Comfort.CanSleep(true,true,85,3,false));
Require(!Comfort.CanSleep(true,true,85,2,false)&&!Comfort.CanSleep(true,null,99,3,false)&&
 !Comfort.CanSleep(true,false,90,3,false)&&!Comfort.CanSleep(true,true,null,3,false)&&
 !Comfort.CanSleep(true,true,90,3,true)&&!Comfort.CanSleep(false,true,90,3,false));
var s=AppSettings.Current;
var now=(int)DateTime.Now.TimeOfDay.TotalMinutes;
s.QuietFrom=(now+1430)%1440;s.QuietTo=(now+10)%1440;
s.QuietEnabled=true;
ThermalGuard.Level=1;
await Comfort.Sync();
Require(AsusAcpi.Instance.Mode==0);
ThermalGuard.Level=0;
await Comfort.Sync();
Require(AsusAcpi.Instance.Mode==2);
if(System.Windows.Forms.Screen.AllScreens.Length==1)Require(DisplayRate.Hz==60&&AsusControl.Gpu==AsusControl.GpuMode.Eco);
s.QuietEnabled=false;
await Comfort.Sync();
Require(AsusAcpi.Instance.Mode==0&&DisplayRate.Hz==144&&AsusControl.Gpu==AsusControl.GpuMode.Standard);
s.QuietEnabled=true;PCOptimizer.Helpers.ProcessRunner.Usage=65;
await Comfort.Sync();
Require(AsusControl.Gpu==AsusControl.GpuMode.Standard);
AsusAcpi.Instance.Mode=1;DisplayRate.Hz=120;
s.QuietEnabled=false;await Comfort.Sync();
Require(AsusAcpi.Instance.Mode==1&&DisplayRate.Hz==120);
Console.WriteLine("PASS schedule boundaries, lid safety, thermal guard, restore, busy GPU and manual overrides");
namespace PCOptimizer.Helpers
{
 static class ProcessRunner
 {
    internal static int Usage=0;
    public static Task<(int ExitCode,string Output)> RunAsync(string path,string args,int timeout)=>Task.FromResult((0,Usage.ToString()));
 }
}
namespace PCOptimizer.Services
{
 class AppSettings
 {
    public static readonly AppSettings Current=new();
    public bool BagEnabled=>false;
    public bool QuietEnabled,QuietRestoreGpu;
    public bool AsusRefreshAuto=>false;
    public bool AsusGpuAuto=>false;
    public bool AsusCustomCurves=>false;
    public int AsusSpl=>0;
    public int AsusSppt=>0;
    public int AsusFppt=>0;
    public int QuietFrom,QuietTo,QuietRestoreFan=-1,QuietRestoreHz;
    public void Save(){}
    public bool TrySave()=>true;
 }
 static class ActivityLog{public static void Add(string cat,string msg){}}
 static class TemperatureService{public static double? ReadCelsius()=>null;}
 static class DeviceTools{public static string Conflict()=>"";}
 static class DirectFan{public static bool Running=>false;}
 static class FanSettings{public static string Method=>"modes";}
 static class ThermalGuard{public static int Level=0;}
 static class StressTest{public static bool Running=>false;}
 static class CurveTrial{public static bool Pending=>false;}
 static class NvidiaGpu{public static string SmiPath=>"stub";}
 class AsusAcpi
 {
    public static AsusAcpi Instance=new();
    public const int PerformanceMode=0,ModeSilent=2;
    public int Mode=0;
    public int Get(int id)=>Mode;
    public bool SetMode(int m){Mode=m;return true;}
 }
 static class DisplayRate
 {
    public static int Hz=144;
    public static int Current()=>Hz;
    public static int[] Rates()=>[60,120,144];
    public static bool Set(int hz,string? display,bool temporary){Hz=hz;return true;}
 }
 static class AsusControl
 {
    public enum GpuMode {Standard,Eco,Ultimate}
    public static GpuMode Gpu=GpuMode.Standard;
    public static GpuMode CurrentGpuMode()=>Gpu;
    public static (bool ok,bool restart) SetGpuMode(GpuMode mode){Gpu=mode;return (true,false);}
 }
}
