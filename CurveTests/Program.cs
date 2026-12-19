using PCOptimizer.Services;
// Simulated responses only. No driver, firmware or hardware access.
 string cpu="AMD Ryzen 9 5900HX with Radeon Graphics";
 if(!CurveTrial.Matches("ASUS TUF Gaming A15 FA506QM_FA506QM",cpu,25,80)||CurveTrial.Matches("FA506QMX",cpu,25,80)||CurveTrial.Matches("FA506QM",cpu,25,81)||CurveTrial.Matches("FA506QM","other",25,80))throw new Exception("hardware");
 var sent=new List<(uint,uint)>();
 void Send(uint reg,uint value)=>sent.Add((reg,value));
 void Throws<T>(Action work) where T:Exception{try{work();}catch(T){return;}throw new Exception("expected "+typeof(T).Name);}
 Throws<ArgumentOutOfRangeException>(()=>CurveTrial.Encode(-6));
 Throws<ArgumentOutOfRangeException>(()=>CurveTrial.Encode(1));
 CurveTrial.Mailbox(13,()=>1,Send,false,0,null);
 Throws<InvalidOperationException>(()=>CurveTrial.Mailbox(12,()=>1,Send,true,0,null));
 Throws<InvalidOperationException>(()=>CurveTrial.Mailbox(13,()=>1,Send,true,123,null));
 Throws<TimeoutException>(()=>CurveTrial.Mailbox(13,()=>0,Send,true,0,null));
 Throws<OperationCanceledException>(()=>CurveTrial.Mailbox(13,()=>1,Send,true,0,()=>throw new OperationCanceledException()));
 if(sent.Count!=0)throw new Exception("unwanted writes");
 foreach(int step in new[]{-1,-2,-3,-4,-5,0}){
 sent.Clear();
 CurveTrial.Mailbox(13,()=>1,Send,true,CurveTrial.Encode(step),null);
 if(sent.Count!=8||sent[0]!=(0x03B10564u,0u)||sent[1]!=(0x03B10998u,step==0?0u:(uint)(0x100000+step))||sent[^1]!=(0x03B10528u,0x55u))throw new Exception("mailbox");
 }
 int reads=0;
 Throws<System.IO.IOException>(()=>CurveTrial.Mailbox(13,()=>reads++==0?1u:0xFDu,Send,true,0,null));
 Console.WriteLine("PASS model, offset bounds, read-only probe, rejection, timeout, cancellation, all curve steps and zero request (mock)");

namespace PCOptimizer.Services
{
    static class SystemMonitor { public static string CpuName()=>throw new NotSupportedException(); }
    static class StressTest { public static bool Running=>true; }
    class AsusAcpi
    {
        public static AsusAcpi? Instance=>null;
        public int? CpuTempC()=>null;
    }
}
