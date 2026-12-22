using System.Diagnostics.Eventing.Reader;
using System.IO;
using Microsoft.Win32;

namespace PCOptimizer.Services;

/// <summary>
/// Keeping a tested offset applied while FusionDeck runs. The firmware forgets the offset at every restart,
/// so FusionDeck re-applies it at start and after sleep. A marker file exists while an offset is kept:
/// if Windows stops unexpectedly with it present, the offset is NOT re-applied and is made 5 steps milder.
/// Exiting FusionDeck sets the CPU back to 0.
/// </summary>
internal static partial class CurveTrial
{
    static int kept;
    internal static int KeptOffset=>kept;
    /// <summary>When the kept offset was last applied (UTC); used for "applied … ago" and the hardware-error check.</summary>
    internal static DateTime KeptSince {get;private set;}
    static string KeptMarker=>Path.Combine(AppSettings.Folder,"curve-kept.txt");
    static string ModuleCache=>Path.Combine(AppSettings.Folder,"RyzenSMU.bin");
    static bool hooked;

    /// <summary>Stores the verified module so the offset can be re-applied at start without downloading again.</summary>
    static void CacheModule(byte[] bytes){try{Directory.CreateDirectory(AppSettings.Folder);File.WriteAllBytes(ModuleCache,bytes);}catch{}}
    static bool LoadCachedModule()
    {
        if(module!=null)return true;
        try{var b=File.ReadAllBytes(ModuleCache);if(Valid(b)){module=b;return true;}}catch{}
        return false;
    }

    internal static void ApplyKept(int steps)
    {
        lock(Gate)
        {
            if(steps>=0||steps<-30)throw new ArgumentOutOfRangeException(nameof(steps));
            if(pending||StressTest.Running||module==null)throw new InvalidOperationException("Finish or stop the current test first.");
            if(BlockReason() is string reason)throw new InvalidOperationException(reason);
            CheckTuners();
            try{Directory.CreateDirectory(AppSettings.Folder);File.WriteAllText(KeptMarker,steps+"|"+DateTime.UtcNow.Ticks);}catch{}
            WithDevice(module,true,Encode(steps));
            kept=steps;
            KeptSince=DateTime.UtcNow;
            Status=$"Offset {steps} is applied and kept while FusionDeck runs.";
            Hook();
        }
    }

    /// <summary>Sets the CPU back to 0. Safe to call when nothing is kept.</summary>
    internal static void RevertKept(bool forget=true)
    {
        lock(Gate)
        {
            if(kept!=0&&module!=null&&!pending)
            {
                WithDevice(module,true,0);
                Status="Offset set back to 0 (stock).";
            }
            kept=0;
            try{File.Delete(KeptMarker);}catch{}
            if(forget){AppSettings.Current.CurveKeptOffset=0;AppSettings.Current.Save();}
        }
    }

    static void Hook()
    {
        if(hooked)return;
        hooked=true;
        SystemEvents.PowerModeChanged+=(_,e)=>{
            if(e.Mode==PowerModes.Resume&&kept!=0)
                Task.Run(async()=>{await Task.Delay(5000);try{lock(Gate){if(kept!=0&&!pending&&module!=null)WithDevice(module,true,Encode(kept));}}catch(Exception ex){ActivityLog.Add("CPU offset","Re-apply after sleep failed. "+ex.Message);}});
        };
        // Signing out or shutting down: the firmware resets anyway, so this is a clean end, not a crash.
        SystemEvents.SessionEnding+=(_,_)=>{try{File.Delete(KeptMarker);}catch{}};
    }

    /// <summary>Remembers whether CPU boost was on while an undervolt test or check ran.</summary>
    internal static async Task RecordTestBoost()
    {
        try{var(_,on,_)=await CpuLimits.CurrentAsync();if(on is bool b){AppSettings.Current.CurveTestBoost=b?1:0;AppSettings.Current.Save();}}catch{}
    }

    /// <summary>
    /// Null when the CPU boost setting is the same as when the undervolt was tested (or it can't be told).
    /// Otherwise the reason not to apply it: a test at base speed doesn't prove the offset at boost speed, and the other way round.
    /// </summary>
    internal static async Task<string?> BoostChangedSinceTest()
    {
        int tested=AppSettings.Current.CurveTestBoost;
        if(tested<0)
        {   // tests before 1.4.44 didn't record it: tell from the clock speed the test measured
            var clock=UndervoltSummary.Latest()?.Baseline.Clock;
            if(clock is double c&&CpuLimits.BaseMhz.Value is int b&&b>0)tested=c>b+150?1:0;
            else return null;
        }
        bool? now=null;
        try{(_,now,_)=await CpuLimits.CurrentAsync();}catch{}
        if(now is not bool on||on==(tested==1))return null;
        return tested==1
            ? "CPU boost was ON when this undervolt was tested and is OFF now. Run “Find best offset” again so the offset is checked the way you use the PC now."
            : "CPU boost was OFF when this undervolt was tested and is ON now. At boost speeds the CPU needs more voltage, so the tested offset isn't proven safe. Run “Find best offset” again with boost on before applying it.";
    }

    /// <summary>At FusionDeck start: re-apply the kept offset, unless Windows crashed while it was active.</summary>
    internal static string? StartKept()
    {
        int wanted=AppSettings.Current.CurveKeptOffset;
        string? note=null;
        try
        {
            if(File.Exists(KeptMarker))
            {
                var parts=File.ReadAllText(KeptMarker).Split('|');
                File.Delete(KeptMarker);
                var bootUtc=DateTime.UtcNow-TimeSpan.FromMilliseconds(Environment.TickCount64);
                if(parts.Length==2&&long.TryParse(parts[1],out long ticks)&&new DateTime(ticks,DateTimeKind.Utc)<bootUtc&&UnexpectedShutdownSince(new DateTime(ticks,DateTimeKind.Utc)))
                {
                    int milder=Math.Min(0,wanted+5);
                    AppSettings.Current.CurveKeptOffset=milder;AppSettings.Current.Save();
                    ActivityLog.Add("CPU offset",$"Windows stopped unexpectedly while offset {wanted} was applied. Changed to {milder}; not applied.");
                    return $"Windows stopped unexpectedly while CPU offset {wanted} was applied. It was NOT re-applied. "+
                        (milder<0?$"The saved offset is now {milder} (5 steps milder). Apply it again from Fans & Thermals › CPU undervolting when you are ready.":"The saved offset is now 0 (stock).");
                }
            }
        }
        catch{}
        if(wanted>=0)return note;
        if(!LoadCachedModule()){return "The saved CPU offset was not applied: run the guided check on Fans & Thermals › CPU undervolting once.";}
        try
        {
            if(Task.Run(BoostChangedSinceTest).GetAwaiter().GetResult() is string changed)
            {
                ActivityLog.Add("CPU offset",$"Offset {wanted} not applied at start: CPU boost changed since the test.");
                return $"The saved CPU offset {wanted} was not applied. "+changed;
            }
        }
        catch{}
        try{ApplyKept(wanted);ActivityLog.Add("CPU offset",$"Offset {wanted} applied at start.");}
        catch(Exception ex){note=$"The saved CPU offset {wanted} was not applied: {ex.Message}";}
        return note;
    }

    static bool UnexpectedShutdownSince(DateTime sinceUtc)
    {
        try
        {
            string since=sinceUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            // Kernel-Power 41: rebooted without a clean shutdown. EventLog 6008: previous shutdown was unexpected.
            var q=new EventLogQuery("System",PathType.LogName,$"*[System[(EventID=41 or EventID=6008 or EventID=1001) and TimeCreated[@SystemTime>='{since}']]]");
            using var reader=new EventLogReader(q);
            using var e=reader.ReadEvent();
            return e!=null;
        }
        catch{return true;}   // cannot tell: assume the worst and do not re-apply
    }
}
