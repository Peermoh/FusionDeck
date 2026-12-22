using PCOptimizer.Services;
// Simulated responses only. No driver, firmware or hardware access.
 string cpu="AMD Ryzen 9 5900HX with Radeon Graphics";
 if(!CurveTrial.Matches("ASUS TUF Gaming A15 FA506QM_FA506QM",cpu,25,80)||CurveTrial.Matches("FA506QMX",cpu,25,80)||CurveTrial.Matches("FA506QM",cpu,25,81)||CurveTrial.Matches("FA506QM","other",25,80))throw new Exception("hardware");
 var sent=new List<(uint,uint)>();
 void Send(uint reg,uint value)=>sent.Add((reg,value));
 void Throws<T>(Action work) where T:Exception{try{work();}catch(T){return;}throw new Exception("expected "+typeof(T).Name);}
 Throws<ArgumentOutOfRangeException>(()=>CurveTrial.Encode(-31));
 Throws<ArgumentOutOfRangeException>(()=>CurveTrial.Encode(1));
 CurveTrial.Mailbox(13,()=>1,Send,false,0,null);
 Throws<InvalidOperationException>(()=>CurveTrial.Mailbox(12,()=>1,Send,true,0,null));
 Throws<InvalidOperationException>(()=>CurveTrial.Mailbox(13,()=>1,Send,true,123,null));
 Throws<TimeoutException>(()=>CurveTrial.Mailbox(13,()=>0,Send,true,0,null));
 Throws<OperationCanceledException>(()=>CurveTrial.Mailbox(13,()=>1,Send,true,0,()=>throw new OperationCanceledException()));
 if(sent.Count!=0)throw new Exception("unwanted writes");
 foreach(int step in new[]{-1,-2,-3,-4,-5,-10,-20,-30,0}){
 sent.Clear();
 CurveTrial.Mailbox(13,()=>1,Send,true,CurveTrial.Encode(step),null);
 if(sent.Count!=8||sent[0]!=(0x03B10564u,0u)||sent[1]!=(0x03B10998u,step==0?0u:(uint)(0x100000+step))||sent[^1]!=(0x03B10528u,0x55u))throw new Exception("mailbox");
 }
 int reads=0;
 Throws<System.IO.IOException>(()=>CurveTrial.Mailbox(13,()=>reads++==0?1u:0xFDu,Send,true,0,null));
 Console.WriteLine("PASS model, offset bounds, read-only probe, rejection, timeout, cancellation, all curve steps and zero request (mock)");

var sample=new ElectricalReading().Add("/amdcpu/0","Voltage","Core Voltage",1.23).Add("/amdcpu/0","Power","Package",44);
if(sample!=new ElectricalReading(1.23,44))throw new Exception("CPU readings");
if(sample.Add("/amdcpu/0","Voltage","Core VID",1.5).Add("/gpu/0","Power","Package",100).Add("/amdcpu/0","Power","Package",double.NaN)!=sample)throw new Exception("invalid channel");
var series=Enumerable.Repeat(sample,25).ToList();
var summary=ElectricalSummary.From(series);
if(summary.Watts!=44||!new ElectricalSummary(1.20,40).Compare(summary,1,1).Contains("-4"))throw new Exception("comparison");
series.Add(new(null,45));
if(ElectricalSummary.From(series).Volts!=null||ElectricalSummary.From(series.Take(10).ToList())!=default)throw new Exception("incomplete");
if(!summary.Compare(summary,10,1).Contains("differed"))throw new Exception("load mismatch");
Console.WriteLine("PASS sensor filtering, power delta, incomplete data and mismatched load");
namespace PCOptimizer.Services
{
    static partial class CurveTrial
    {
        static void CacheModule(byte[] bytes)=>throw new InvalidOperationException("Hardware module access in mock test");
        static int kept=>0;
        static bool HasTarget=>false;
        static bool targetBusy=>false;
        internal delegate ulong[] DeviceCall(string name,int count,params ulong[] input);
    }
    static class AppSettings { public static readonly string Folder=Path.Combine(Path.GetTempPath(),"FusionDeckMock-"+Guid.NewGuid().ToString("N")); }
    static class ActivityLog { public static void Add(string category,string text){} }
    static class ArmouryApp { public const string Name="ArmouryCrate"; }
    static class SystemMonitor { public static string CpuName()=>throw new NotSupportedException(); }
    static class StressTest { public static bool Running=>true; }
    class AsusAcpi
    {
        public static AsusAcpi? Instance=>null;
        public int? CpuTempC()=>null;
    }
}
