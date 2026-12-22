using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace PCOptimizer.Services;

/// <summary>
/// Built-in hardware sensors through LibreHardwareMonitorLib (MPL-2.0), so the separate
/// LibreHardwareMonitor app is no longer needed. Works on any Windows PC: GPU, battery and
/// some board sensors need no driver; CPU temperature, voltage, package power and most fan
/// readings need the signed PawnIO driver, which the user installs separately.
/// The library is not thread-safe, so every call into it runs on one background thread.
/// </summary>
internal static class HardwareSensors
{
    internal readonly record struct Reading(string Hardware,string HardwareType,string Parent,string Type,string Name,double Value);

    static readonly object gate=new();
    static Thread? worker;
    static volatile bool stopping;
    static DateTime demandedUtc=DateTime.MinValue;
    static IReadOnlyList<Reading> latest=[];
    static DateTime latestUtc=DateTime.MinValue;
    static string status="Not started";
    static readonly ManualResetEventSlim wake=new(false);

    /// <summary>Readings from the last update. Calling this keeps the sensors running for 30 s.</summary>
    internal static IReadOnlyList<Reading> Latest{get{Demand();return latest;}}
    internal static DateTime UpdatedUtc=>latestUtc;
    internal static string Status=>status;
    internal static bool Fresh=>DateTime.UtcNow-latestUtc<TimeSpan.FromSeconds(10);

    /// <summary>PawnIO registers this uninstall key; the library itself checks the same key.</summary>
    internal static bool PawnIoInstalled
    {
        get
        {
            try
            {
                using var key=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64)
                    .OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
                return key!=null;
            }
            catch{return false;}
        }
    }

    internal static void Demand()
    {
        demandedUtc=DateTime.UtcNow;
        lock(gate)
        {
            if(stopping)return;
            if(worker==null)
            {
                status="Starting built-in sensors";
                worker=new Thread(Loop){IsBackground=true,Priority=ThreadPriority.BelowNormal,Name="FusionDeck sensors"};
                worker.Start();
            }
        }
        wake.Set();
    }

    /// <summary>Waits up to <paramref name="timeout"/> for the first set of readings.</summary>
    internal static async Task<IReadOnlyList<Reading>> WaitAsync(TimeSpan timeout)
    {
        Demand();
        var until=DateTime.UtcNow+timeout;
        while(!Fresh&&DateTime.UtcNow<until&&!stopping)await Task.Delay(200);
        return latest;
    }

    internal static void Stop()
    {
        Thread? t;
        lock(gate){stopping=true;t=worker;}
        wake.Set();
        t?.Join(TimeSpan.FromSeconds(3));
    }

    static void Loop()
    {
        Computer? computer=null;
        try
        {
            while(!stopping)
            {
                if(DateTime.UtcNow-demandedUtc>TimeSpan.FromSeconds(30))
                {
                    // Idle: release the drivers so nothing polls while no page shows sensors.
                    if(computer!=null){try{computer.Close();}catch{}computer=null;status="Paused while no page shows sensors";}
                    wake.Reset();
                    // Re-check after Reset so a request that arrived in between is not missed.
                    if(DateTime.UtcNow-demandedUtc>TimeSpan.FromSeconds(30))wake.Wait(TimeSpan.FromSeconds(30));
                    continue;
                }
                if(computer==null)
                {
                    computer=new Computer{IsCpuEnabled=true,IsGpuEnabled=true,IsMotherboardEnabled=true,IsBatteryEnabled=true};
                    try{computer.Open();}
                    catch(Exception ex){status="Sensors could not start · "+ex.Message;try{computer.Close();}catch{}computer=null;Sleep(30);continue;}
                }
                var list=new List<Reading>();
                foreach(var hw in computer.Hardware)Collect(hw,list);
                latest=list;
                latestUtc=DateTime.UtcNow;
                status=list.Count==0?"No sensors reported":"Built-in sensors";
                Sleep(2);
            }
        }
        catch(Exception ex){status="Sensors stopped · "+ex.Message;ActivityLog.Add("Sensors",ex.Message);}
        finally{try{computer?.Close();}catch{}}
    }

    static void Sleep(int seconds){wake.Reset();wake.Wait(TimeSpan.FromSeconds(seconds));}

    static void Collect(IHardware hw,List<Reading> list)
    {
        try{hw.Update();}catch{return;}
        foreach(var s in hw.Sensors)
            if(s.Value is float v&&float.IsFinite(v))
                list.Add(new(hw.Name,hw.HardwareType.ToString(),hw.Identifier.ToString(),s.SensorType.ToString(),s.Name,v));
        foreach(var sub in hw.SubHardware)Collect(sub,list);
    }

    static bool IsCpu(Reading r)=>r.HardwareType=="Cpu";

    internal static double? CpuTemperature()
    {
        var temps=Latest.Where(r=>IsCpu(r)&&r.Type=="Temperature"&&r.Value is >0 and <125).ToList();
        if(temps.Count==0)return null;
        // Prefer the package/Tctl/Tdie style sensor; fall back to the hottest core.
        var main=temps.FirstOrDefault(r=>r.Name is "Core (Tctl/Tdie)" or "CPU Package" or "Core (Tctl)" or "Core (Tdie)" or "Package");
        return main!=default?main.Value:temps.Max(r=>r.Value);
    }

    internal static ElectricalReading Electrical()
    {
        ElectricalReading result=default;
        foreach(var r in Latest.Where(IsCpu))
        {
            // The library names the parent "/amdcpu/0" or "/intelcpu/0" like the WMI provider did.
            string parent=r.Parent.StartsWith("/amdcpu")?"/amdcpu/0":r.Parent.StartsWith("/intelcpu")?"/intelcpu/0":"/cpu/0";
            // Voltage is chosen below: some names the library uses are unreliable on mobile Ryzen.
            if(r.Type!="Voltage")result=result.Add(parent,r.Type,r.Name,r.Value);
        }
        var (volts,kind)=CoreVoltage(Latest.Where(IsCpu).Where(r=>r.Type=="Voltage").ToList());
        VoltageKind=kind;
        return result with {Volts=volts};
    }

    /// <summary>How the last CPU voltage was obtained, for the page's source line.</summary>
    internal static string VoltageKind{get;private set;}="";

    /// <summary>
    /// Measured SVI2 telemetry when it is believable, otherwise the average requested voltage (VID) of the cores.
    /// On Ryzen 5000 mobile (Cezanne) the library reads the SVI2 planes from desktop addresses and reports the
    /// same impossible value (about 1.55 V at idle) for Core and SoC, so that pair is rejected.
    /// The Curve Optimizer lowers VID at a given clock, so VID still shows the effect of a trial.
    /// </summary>
    internal static (double? Volts,string Kind) CoreVoltage(IReadOnlyList<Reading> voltages)
    {
        double? Named(params string[] names)=>voltages.Where(r=>names.Contains(r.Name)).Select(r=>(double?)r.Value).FirstOrDefault();
        var core=Named("Core (SVI2 TFN)","CPU Core (SVI2 TFN)","CPU Core","Core Voltage","CPU Core Voltage","CPU VCore","Vcore");
        var soc=Named("SoC (SVI2 TFN)");
        bool believable=core is >0.2 and <1.5&&!(soc is double so&&Math.Abs(so-core.Value)<0.005);
        if(believable)return (core,"measured");
        var vid=voltages.Where(r=>System.Text.RegularExpressions.Regex.IsMatch(r.Name,@"^Core #\d+ VID$")&&r.Value is >0.2 and <1.6).Select(r=>r.Value).ToList();
        if(vid.Count>0)return (vid.Average(),"average core VID (requested voltage)");
        return (null,"");
    }

    internal static int Count(string type)=>latest.Count(r=>r.Type==type);

    /// <summary>One plain sentence on why CPU readings are missing, for "Unavailable" values.</summary>
    internal static string MissingCpuReason()
    {
        if(!PawnIoInstalled)return "Install the free PawnIO driver to read CPU temperature, voltage and package power.";
        if(!Fresh)return status;
        if(!latest.Any(IsCpu))return "This CPU is not supported by the built-in sensor library.";
        return "This CPU does not report that value.";
    }
}
