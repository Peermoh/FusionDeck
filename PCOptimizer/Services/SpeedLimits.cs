using System.Management;
using System.Text.RegularExpressions;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>
/// CPU top-speed cap and turbo on/off through Windows' own (hidden) power-plan settings:
/// PROCFREQMAX = "Maximum processor frequency" in MHz (0 = no limit; PROCFREQMAX1 is the second core class
/// on hybrid Intel CPUs), PERFBOOSTMODE = "Processor performance boost mode" (0 = turbo off).
/// They belong to the active power plan, for plugged in (AC) and battery (DC) separately.
/// </summary>
public static class CpuLimits
{
    public static readonly int[] SpeedChoicesMhz = { 1500, 2000, 2500, 3000, 3500, 4000, 4500, 5000 };

    /// <summary>(plugged in, on battery) or null if Windows doesn't know the setting.</summary>
    public static async Task<(int ac, int dc)?> ReadAsync(string alias)
    {
        return await ReadOnceAsync(alias);
    }
    private static async Task<(int ac, int dc)?> ReadOnceAsync(string alias,string plan="SCHEME_CURRENT")
    {
        var r = await ProcessRunner.RunAsync("powercfg", $"/qh {plan} SUB_PROCESSOR {alias}", 8000);
        if(r.ExitCode!=0)r=await ProcessRunner.RunAsync("powercfg",$"/query {plan} SUB_PROCESSOR {alias}",8000);
        if (r.ExitCode != 0) return null;
        // The labels are translated on non-English Windows; the last two hex values are always AC then DC.
        var m = Regex.Matches(r.Output, @":\s*0x([0-9a-fA-F]+)\s*$", RegexOptions.Multiline);
        if (m.Count < 2) return null;
        int ac = Convert.ToInt32(m[^2].Groups[1].Value, 16), dc = Convert.ToInt32(m[^1].Groups[1].Value, 16);
        return (ac, dc);
    }

    public static Task ActivateAsync() => ProcessRunner.RunAsync("powercfg", "/setactive SCHEME_CURRENT", 8000);

    public static async Task<bool> WriteAsync(string alias, int ac, int dc)
    {
        var a = await ProcessRunner.RunAsync("powercfg", $"/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR {alias} {ac}", 8000);
        var d = await ProcessRunner.RunAsync("powercfg", $"/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR {alias} {dc}", 8000);
        return a.ExitCode == 0 && d.ExitCode == 0;
    }

    /// <summary>The CPU's base (non-turbo) speed in MHz from WMI, or null.</summary>
    public static readonly Lazy<int?> BaseMhz = new(() =>
    {
        try
        {
            using var s = new ManagementObjectSearcher("SELECT MaxClockSpeed FROM Win32_Processor");
            foreach (ManagementObject o in s.Get())
                using (o) if (o["MaxClockSpeed"] is uint v && v > 0) return (int)v;
        }
        catch { }
        return null;
    });

    public static readonly Lazy<bool> IsAmd = new(() =>
    {
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Manufacturer FROM Win32_Processor");
            foreach (ManagementObject o in s.Get())
                using (o) return (o["Manufacturer"] as string ?? "").Contains("AMD", StringComparison.OrdinalIgnoreCase);
        }
        catch { }
        return false;
    });

    static readonly SemaphoreSlim Gate=new(1,1);
    static readonly string[] Keys={"PROCFREQMAX","PROCFREQMAX1","PERFBOOSTMODE","PROCTHROTTLEMIN","PROCTHROTTLEMAX"};
    static async Task<Guid?> Plan()=> (await PerformanceService.GetPowerPlansAsync()).FirstOrDefault(p=>p.IsActive)?.Id;
    internal static int? StateLimit(int target,int? nominal)=>nominal is >0 && target>0&&target<nominal.Value
        ?Math.Clamp((int)Math.Floor(target*100d/nominal.Value),1,99):null;
    internal static int[] Desired(int[] original,int mhz,bool off,int? percent){
        int[] result=(int[])original.Clone();
        result[0]=result[1]=mhz;
        if(original[2]>=0)result[2]=result[3]=mhz;
        for(int i=0;i<2;i++){
            result[4+i]=off?0:original[4+i]>0?original[4+i]:2;
            if(percent is int p&&original.Length==10){
                result[8+i]=Math.Min(original[8+i],p);
                result[6+i]=Math.Min(original[6+i],result[8+i]);
            }
        }
        return result;
    }
    static async Task<int[]> Snapshot(Guid plan,bool state){
        var data=new List<int>();
        foreach(var key in Keys.Take(state?5:3)){
            var pair=await ReadOnceAsync(key,plan.ToString());
            data.Add(pair?.ac??-1);data.Add(pair?.dc??-1);
        }
        return data.ToArray();
    }
    static bool Valid(int[] input)=>input.Length is 6 or 10 && input.Where((_,i)=>i!=2&&i!=3).All(v=>v>=0);
    static int[] Saved(){
        var raw=AppSettings.Current.CpuLimitOriginal;
        return raw.Split(',',StringSplitOptions.RemoveEmptyEntries).Select(x=>int.TryParse(x,out int n)?n:-1).ToArray();
    }
    static async Task<bool> WritePlan(Guid plan,int[] desired){
        var current=await Snapshot(plan,desired.Length==10);
        if(!Valid(current)||await Plan()!=plan)return false;
        for(int i=0;i<desired.Length;i++){
            if(desired[i]<0||current[i]==desired[i])continue;
            var command=i%2==0?"/setacvalueindex":"/setdcvalueindex";
            var r=await ProcessRunner.RunAsync("powercfg",$"{command} {plan} SUB_PROCESSOR {Keys[i/2]} {desired[i]}",8000);
            if(r.ExitCode!=0)return false;
        }
        if(await Plan()!=plan)return false;
        var activation=await ProcessRunner.RunAsync("powercfg",$"/setactive {plan}",8000);
        var check=await Snapshot(plan,desired.Length==10);
        return activation.ExitCode==0 && await Plan()==plan && desired.Select((v,i)=>v<0||check[i]==v).All(v=>v);
    }
    public static async Task<(int maxMhz,bool? boostOn,string summary)> CurrentAsync(){
        var plan=(await PerformanceService.GetPowerPlansAsync()).FirstOrDefault(p=>p.IsActive);
        if(plan==null)return (0,null,"Active power plan unavailable");
        var id=plan.Id.ToString();
        var f=await ReadOnceAsync(Keys[0],id);var b=await ReadOnceAsync(Keys[2],id);
        var min=await ReadOnceAsync(Keys[3],id);var max=await ReadOnceAsync(Keys[4],id);
        bool ac=System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus!=System.Windows.Forms.PowerLineStatus.Offline;
        int mhz=(ac?f?.ac:f?.dc)??0;
        bool? boost=b is {} v?(ac?v.ac:v.dc)!=0:null;
        string state=min is {} lo&&max is {} hi?$"{(ac?lo.ac:lo.dc)}–{(ac?hi.ac:hi.dc)}%":"unknown";
        string cap=f==null?"MHz limit unknown":mhz==0?"No MHz limit":$"{mhz/1000.0:0.00} GHz requested";
        return (mhz,boost,$"{plan.Name}  ·  {(ac?"Plugged in":"Battery")}  ·  {cap}  ·  Processor state {state}  ·  Turbo {(boost==null?"unknown":boost.Value?"on":"off")}");
    }
    public static async Task<(bool ok,string message)> ApplyAsync(int maxMhz,bool boostOff,bool assist=false){
        if(!await Gate.WaitAsync(0))return(false,"Another CPU change is in progress.");
        try{
            var s=AppSettings.Current;
            if(!string.IsNullOrEmpty(s.GuardCpuOriginal))return(false,"Wait for thermal protection to release its limits.");
            if(await Plan() is not Guid plan)return(false,"Could not identify the active power plan.");
            if(s.CpuLimitPlan!=Guid.Empty&&s.CpuLimitPlan!=plan)return(false,"Switch back to the original plan and undo its CPU settings first.");
            int? pct=assist?StateLimit(maxMhz,BaseMhz.Value):null;
            int[] original=Saved();
            var before=await Snapshot(plan,pct!=null||original.Length==10);
            if(!Valid(before))return(false,"Could not read the current processor settings. No changes made.");
            if(original.Length==0)original=before;
            if(!Valid(original))return(false,"The saved CPU settings are incomplete. No changes made.");
            if(original.Length==6&&before.Length==10)original=original.Concat(before.Skip(6)).ToArray();
            var wanted=Desired(original,maxMhz,boostOff,pct);
            var previous=s.CpuLimitOriginal;var previousPlan=s.CpuLimitPlan;
            s.CpuLimitOriginal=string.Join(",",original);s.CpuLimitPlan=plan;s.Save();
            if(!await WritePlan(plan,wanted)){
                bool restored=await WritePlan(plan,before);
                if(restored){s.CpuLimitOriginal=previous;s.CpuLimitPlan=previousPlan;s.Save();}
                return(false,restored?"Windows did not confirm the settings. Previous values restored.":"Could not verify or restore all settings. Check the original plan and use Undo.");
            }
            s.CpuMaxMhz=maxMhz;s.CpuBoostOff=boostOff;s.CpuStateAssist=pct.HasValue;s.Save();
            string message="Verified the AC and battery plan settings."+(pct.HasValue?$" Maximum processor state up to {pct}%.":"");
            ActivityLog.Add("Thermals",message);return(true,message);
        }finally{Gate.Release();}
    }
    public static async Task<string> UndoAsync(){
        if(!await Gate.WaitAsync(0))return "CPU settings are busy.";
        try{
            var s=AppSettings.Current;var original=Saved();
            if(!Valid(original))return "No complete CPU backup to restore.";
            if(!string.IsNullOrEmpty(s.GuardCpuOriginal))return "Thermal protection is active. Retry after it releases the CPU.";
            if(await Plan() is not Guid plan||s.CpuLimitPlan!=Guid.Empty&&s.CpuLimitPlan!=plan)return "Switch to the original power plan before undoing CPU limits.";
            if(!await WritePlan(plan,original))return "Windows did not verify the restore. CPU backup retained.";
            s.CpuMaxMhz=0;s.CpuBoostOff=false;s.CpuLimitOriginal="";s.CpuLimitPlan=Guid.Empty;s.CpuStateAssist=false;s.Save();
            return "Original processor settings restored and verified.";
        }finally{Gate.Release();}
    }
    // Windows persists each plan. Never transfer a saved cap to a different plan at startup.
    public static Task ReapplyAsync()=>Task.CompletedTask;
    internal static string Reading(int target,double[] samples){
        if(samples.Length==0)return "Clock samples unavailable. The hardware limit is unverified.";
        var avg=samples.Average();
        string result=$"Windows clock estimate {avg/1000:0.00} GHz average, {samples.Max()/1000:0.00} GHz peak.";
        if(target<=0)return result;
        return result+(avg>target*1.05?" Above the requested limit. Try the processor-state option.":samples.Max()>target*1.05?" Some samples exceeded the request.":" Within tolerance during this sample only.");
    }
    internal static async Task<string> Sample(int target){
        var samples=new List<double>();
        for(int i=0;i<4;i++){
            if(i>0)await Task.Delay(700);
            var mhz=await Task.Run(()=>StressTest.SampleClock());
            if(mhz>0)samples.Add(mhz);
        }
        return Reading(target,samples.ToArray());
    }

}

/// <summary>
/// GPU limits: on ASUS laptops the NVIDIA temperature target and dynamic boost (firmware settings, the same ones
/// Armoury Crate offers), and on any NVIDIA GPU a top graphics clock through nvidia-smi.
/// </summary>
public static class GpuLimits
{
    public const uint NvDynamicBoost = 0x00120098, NvTempTarget = 0x00120099;
    public static readonly int[] TempChoices = { 87, 85, 83, 80, 78, 75 };
    public static readonly int[] BoostChoices = { 25, 20, 15, 10, 5 };
    public static readonly int[] ClockChoices = { 1800, 1600, 1400, 1200, 1000, 800 };

    public static bool AsusTempSupported => AsusAcpi.Instance is { } a && a.Get(NvTempTarget) >= 0;
    public static bool AsusBoostSupported => AsusAcpi.Instance is { } a && a.Get(NvDynamicBoost) >= 0;
    public static bool NvidiaPresent => NvidiaGpu.SmiPath != null;

    /// <summary>Re-send the ASUS values; the firmware puts its own back whenever the fan mode changes.</summary>
    public static void ApplyAsus(AsusAcpi a)
    {
        var s = AppSettings.Current;
        if (s.GpuTempTarget > 0) a.Set(NvTempTarget, s.GpuTempTarget);
        if (s.GpuDynamicBoost > 0) a.Set(NvDynamicBoost, s.GpuDynamicBoost);
    }

    public static async Task<(bool ok, string message)> ApplyAsync(int tempTarget, int dynBoost, int maxClock)
    {
        var s = AppSettings.Current;
        var parts = new List<string>();
        bool ok = true;
        if(maxClock!=s.GpuMaxClock && NvidiaGpu.SmiPath==null)return(false,"NVIDIA clock control unavailable. Saved limits unchanged.");
        bool asusChanged = tempTarget != s.GpuTempTarget || dynBoost != s.GpuDynamicBoost;
        s.GpuTempTarget = tempTarget; s.GpuDynamicBoost = dynBoost;
        if (AsusAcpi.Instance is { } a && asusChanged)
        {
            await Task.Run(() =>
            {
                if (tempTarget == 0 || dynBoost == 0)
                    a.SetMode(s.AsusFanMode >= 0 ? s.AsusFanMode : Math.Max(0, a.Get(AsusAcpi.PerformanceMode))); // reload the mode's defaults
                FanSettings.ApplyAsus(a); // mode + curves + our GPU values
            });
            parts.Add("temperature target " + (tempTarget > 0 ? $"{tempTarget} °C" : "laptop default"));
            parts.Add("dynamic boost " + (dynBoost > 0 ? $"{dynBoost} W" : "laptop default"));
        }
        if (maxClock != s.GpuMaxClock && NvidiaGpu.SmiPath is { } smi)
        {
            var r = maxClock > 0
                ? await ProcessRunner.RunAsync(smi, $"--lock-gpu-clocks=0,{maxClock}", 15000)
                : await ProcessRunner.RunAsync(smi, "--reset-gpu-clocks", 15000);
            if (r.ExitCode == 0) { s.GpuMaxClock = maxClock; parts.Add("top clock " + (maxClock > 0 ? $"{maxClock} MHz" : "no limit")); }
            else
            {
                ok = false;
                parts.Add("the clock limit was refused by the NVIDIA driver (" + r.Output.Split('\n')[0].Trim() + ")");
            }
        }
        s.Save();
        if (parts.Count == 0) return (true, "Nothing changed.");
        ActivityLog.Add("Thermals", "GPU limits → " + string.Join(", ", parts));
        return (ok, (ok ? "Applied: " : "Partly applied: ") + string.Join(", ", parts) + ".");
    }

    /// <summary>At start-up: clock locks don't survive a restart, and the firmware may have reset its values.</summary>
    public static async Task ReapplyAsync()
    {
        var s = AppSettings.Current;
        if (s.GpuMaxClock > 0 && NvidiaGpu.SmiPath is { } smi)
            await ProcessRunner.RunAsync(smi, $"--lock-gpu-clocks=0,{s.GpuMaxClock}", 15000);
    }

    public static async Task<string> UndoAsync()
    {
        var r = await ApplyAsync(0, 0, 0);
        return r.ok ? "GPU temperature target, dynamic boost and clock are back to the laptop's defaults." : r.message;
    }
}

