using System.IO;

namespace PCOptimizer.Services;

// Only the validated FA506QM / 5900HX interface used by CurveTrial.
// Tctl is a firmware threshold, separate from the current temperature and voltage curve.
internal static partial class CurveTrial
{
    internal delegate ulong[] DeviceCall(string name,int count,params ulong[] input);
    internal enum TargetAction { Read, Apply, Restore }
    internal sealed record TargetLease(int Original,int Requested);
    static volatile TargetLease? lease;
    static byte[]? targetModule;
    static volatile bool targetBusy;
    static volatile bool targetClosing;
    static readonly SemaphoreSlim targetGate=new(1,1);
    internal static bool HasTarget=>lease!=null;
    internal static bool TargetBusy=>targetBusy;
    internal static int? PreviousTarget=>lease?.Original;
    internal static int? LastTarget {get;private set;}
    internal static string TargetStatus {get;private set;}="Check support to read the firmware target. No settings change during this check.";

    // RyzenAdj get_tctl_temp: offset 0x40, low float of cell 8. Reject unknown layouts.
    internal static string TableInfo { get; private set; } = "";
    internal static bool KnownTable(ulong version) => version is
        0x003F0000 or >=0x00370000 and <=0x00370005 or >=0x00400001 and <=0x00400005;

    static void RequireKnownTable(ulong version)
    {
        if(!KnownTable(version))
            throw new IOException($"Unsupported AMD power table 0x{version:X6}. Firmware changes blocked.");
    }

    internal static int DecodeTarget(ulong version,ulong[] cells)
    {
        RequireKnownTable(version);
        if(cells.Length<9)throw new IOException($"Incomplete power table 0x{version:X6}. Firmware changes blocked.");
        float value=BitConverter.UInt32BitsToSingle((uint)cells[8]);
        if(!float.IsFinite(value)||value<60||value>105||value!=MathF.Truncate(value))
            throw new IOException("Firmware target unreadable. Use the software guard.");
        return (int)value;
    }

    internal static int ReadTarget(DeviceCall call)
    {
        if(call("ioctl_get_code_name",1)[0]!=13)throw new IOException("Cezanne processor required.");
        var table=call("ioctl_resolve_pm_table",2);
        TableInfo=$"Cezanne · AMD power table 0x{table[0]:X6}";
        RequireKnownTable(table[0]);
        if(table[1]==0)throw new IOException("AMD power table unavailable.");
        // A first refresh after sleep can fail. Always require a successful fresh transfer.
        try { call("ioctl_update_pm_table",0); } catch(IOException) { }
        Thread.Sleep(100);
        call("ioctl_update_pm_table",0);
        Thread.Sleep(200);
        return DecodeTarget(table[0],call("ioctl_read_pm_table",64));
    }

    internal static int? DecideTarget(TargetAction action,int current,int wanted,TargetLease? saved)
    {
        if(action==TargetAction.Read)return null;
        if(action==TargetAction.Restore)
        {
            if(saved==null||current==saved.Original)return null;
            if(current!=saved.Requested)throw new IOException("Another profile changed the target. Leaving its value untouched.");
            return saved.Original;
        }
        if(saved!=null || wanted is <70 or >95 || wanted>=current)
            throw new IOException("Choose a lower trigger between 70 and 95 °C. Restore any active target first.");
        return wanted;
    }

    internal static int TransferTarget(DeviceCall call,TargetAction action,int wanted,ref TargetLease? saved,Action check)
    {
        int current=ReadTarget(call);
        if(action==TargetAction.Read)return current;
        if(action==TargetAction.Restore && saved!=null && current!=saved.Requested)
        {
            saved=null; // No longer ours. Never overwrite a different profile.
            return current;
        }
        int? next=DecideTarget(action,current,wanted,saved);
        if(next==null)return current;
        if(next is <60 or >105)throw new IOException("Invalid temperature request.");
        check();
        if(action==TargetAction.Apply)saved=new(current,next.Value);
        SendRequest(()=>call("ioctl_read_smu_register",1,0x03B10564)[0],
            (address,data)=>call("ioctl_write_smu_register",0,address,data),true,(uint)next.Value,null,true);
        int actual=ReadTarget(call);
        if(actual!=next.Value)throw new IOException($"Readback was {actual} °C instead of {next} °C. Use Restore to check the previous target.");
        if(action==TargetAction.Restore)saved=null;
        return actual;
    }

    internal static async Task TargetAsync(TargetAction action,int wanted=0,bool exit=false)
    {
        if(exit)targetClosing=true;
        await targetGate.WaitAsync().ConfigureAwait(false);
        try
        {
            targetBusy=true;
            TableInfo="";
            if(action==TargetAction.Restore && lease==null)return;
            if(BlockReason() is string reason)throw new IOException(reason);
            if(action!=TargetAction.Restore&&targetClosing)throw new IOException("FusionDeck is closing.");
            if(action!=TargetAction.Read&&targetModule==null)throw new IOException("Check support first.");
            targetModule??=module??await FetchModule(CancellationToken.None).ConfigureAwait(false);
            int? previous=lease?.Original;
            int result=await Task.Run(()=>{
                lock(Gate)
                {
                    if(pending || StressTest.Running && action!=TargetAction.Restore)
                        throw new IOException("Finish the active test first.");
                    void CheckChange()
                    {
                        CheckTuners();
                        if(action!=TargetAction.Apply)return;
                        var settings=AppSettings.Current;
                        if(targetClosing||closing||!settings.ThermalGuardEnabled||wanted!=settings.ThermalThreshold||
                           ThermalGuard.Active||StressTest.Running)
                            throw new IOException("Enable Heat Guard, wait for it to release any limits and retry.");
                        if(!OnAc||AsusAcpi.Instance?.CpuTempC() is not (>0 and <75))
                            throw new IOException("Connect AC power and let the CPU cool below 75 °C.");
                    }
                    if(action!=TargetAction.Restore)CheckTuners();
                    int actual=0;
                    var saved=lease;
                    try
                    {
                        WithDevice(targetModule,false,0,temperature:call=>
                            actual=TransferTarget(call,action,wanted,ref saved,CheckChange));
                    }
                    finally { lease=saved; }
                    return actual;
                }
            }).ConfigureAwait(false);
            LastTarget=result;
            TargetStatus=action switch
            {
                TargetAction.Apply=>$"Verified {result} °C. Previous target {PreviousTarget} °C. Restore before changing profiles.",
                TargetAction.Restore when result==previous=>$"Restored and verified {result} °C.",
                TargetAction.Restore=>$"Firmware changed to {result} °C. Left that setting untouched.",
                _ when lease!=null&&result!=lease.Requested=>$"Target changed to {result} °C. Select Restore to release the old request.",
                _=>$"Firmware reported {result} °C at {DateTime.Now:T}. Check again after switching profiles."
            };
            if(action!=TargetAction.Read)ActivityLog.Add("AMD temperature",TargetStatus);
        }
        catch(Exception ex)
        {
            LastTarget=null;
            TargetStatus=ex.Message+(HasTarget?" Previous target saved. Retry Restore or restart Windows and recheck.":"");
            throw;
        }
        finally{targetBusy=false;targetGate.Release();}
    }
}
