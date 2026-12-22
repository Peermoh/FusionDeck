using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>
/// Look only, for the speed-limit and stress-test tools: which preset card matches what is applied (green "✓ Active")
/// or only previewed (dashed "Preview"), an amber "not applied" pill next to Apply, the GPU's own state pills, and the
/// last stress test's summary in the tiles. Applying still goes only through CpuApply_Click / GpuApply_Click, which ask first.
/// </summary>
public partial class ThermalView
{
    // what LoadLimits read back from the power plan and the saved GPU settings
    int appliedCpuMax;
    bool appliedBoostOff, limitsRead, gpuHasTemp, gpuHasBoost, gpuHasClock;

    void LimitInput_Changed(object sender,RoutedEventArgs e)=>MarkLimitState();

    /// <summary>The GPU quick choices, picked only from the values the GPU rows already offer.</summary>
    static (int Temp,int Boost,int Clock) GpuPreset(string tag)
    {
        int Pick(int[] choices,int want,bool lowest)=>choices.Contains(want)?want:choices.Length==0?0:lowest?choices.Min():choices.OrderBy(c=>Math.Abs(c-want)).First();
        return tag switch
        {
            "gcool"=>(Pick(GpuLimits.TempChoices,75,true),Pick(GpuLimits.BoostChoices,5,true),Pick(GpuLimits.ClockChoices,1200,false)),
            "gbal"=>(Pick(GpuLimits.TempChoices,83,false),Pick(GpuLimits.BoostChoices,15,false),Pick(GpuLimits.ClockChoices,1600,false)),
            _=>(0,0,0),
        };
    }

    /// <summary>Fills in the GPU rows from a quick choice. Nothing is applied: "Apply GPU limits" asks first.</summary>
    void PreviewGpu(object sender,RoutedEventArgs e)
    {
        if(sender is not Button{Tag:string tag})return;
        var p=GpuPreset(tag);
        if(GpuTemp.IsEnabled&&AsusGpuRow.Visibility==Visibility.Visible)Select(GpuTemp,p.Temp);
        if(GpuBoost.IsEnabled&&AsusGpuRow.Visibility==Visibility.Visible)Select(GpuBoost,p.Boost);
        if(NvClockRow.Visibility==Visibility.Visible)Select(GpuClock,p.Clock);
        GpuPreviewNote.Text="Preview only. Select Apply GPU limits to review the change.";
        MarkLimitState();
    }

    (int Temp,int Boost,int Clock) GpuSelected()=>(
        GpuTemp.IsEnabled&&AsusGpuRow.Visibility==Visibility.Visible?TagOf(GpuTemp):S.GpuTempTarget,
        GpuBoost.IsEnabled&&AsusGpuRow.Visibility==Visibility.Visible?TagOf(GpuBoost):S.GpuDynamicBoost,
        NvClockRow.Visibility==Visibility.Visible?TagOf(GpuClock):S.GpuMaxClock);

    /// <summary>Active / preview marks on the preset cards and the "not applied" pills next to the two Apply buttons.</summary>
    void MarkLimitState()
    {
        if(!limitsRead||CpuPendingHost==null)return;

        // CPU
        int coolTarget=CpuMax.Items.OfType<ComboBoxItem>().Select(i=>i.Tag).OfType<int>().Where(n=>n is >0 and <=2500).DefaultIfEmpty(0).Max();
        bool Cpu(string tag,int max,bool off)=>tag switch{"cool"=>coolTarget>0&&max==coolTarget&&off,"balanced"=>max==0&&off,"fast"=>max==0&&!off,_=>false};
        int selMax=TagOf(CpuMax);bool selOff=TagOf(CpuBoost)==1;
        var cpuPending=new List<string>();
        if(selMax!=appliedCpuMax)cpuPending.Add("max speed");
        if(selOff!=appliedBoostOff)cpuPending.Add("turbo");
        if((StateAssist.IsChecked==true)!=S.CpuStateAssist)cpuPending.Add("processor state");
        foreach(var tag in new[]{"cool","balanced","fast"})
            MarkPreset(tag,Cpu(tag,appliedCpuMax,appliedBoostOff),cpuPending.Count>0&&Cpu(tag,selMax,selOff));
        CpuPendingHost.Child=cpuPending.Count>0?ListUi.Pill("● Not applied: "+string.Join(", ",cpuPending),ListUi.Tone.Warn,12)
            :ListUi.Pill("✓ Matches what's applied",ListUi.Tone.Good,12);
        if(cpuPending.Count==0&&PreviewNote.Text.StartsWith("Preview only"))PreviewNote.Text="Choose a preset or adjust the settings below. Review your choices before applying.";

        // GPU: only the rows this PC offers count
        bool anyGpu=gpuHasTemp||gpuHasBoost||gpuHasClock;
        var sel=GpuSelected();
        bool Gpu(string tag,(int Temp,int Boost,int Clock) v)
        {
            if(!anyGpu)return false;
            var p=GpuPreset(tag);
            return (!gpuHasTemp||v.Temp==p.Temp)&&(!gpuHasBoost||v.Boost==p.Boost)&&(!gpuHasClock||v.Clock==p.Clock);
        }
        var applied=(S.GpuTempTarget,S.GpuDynamicBoost,S.GpuMaxClock);
        var gpuPending=new List<string>();
        if(gpuHasTemp&&sel.Temp!=S.GpuTempTarget)gpuPending.Add("temperature target");
        if(gpuHasBoost&&sel.Boost!=S.GpuDynamicBoost)gpuPending.Add("dynamic boost");
        if(gpuHasClock&&sel.Clock!=S.GpuMaxClock)gpuPending.Add("max clock");
        foreach(var tag in new[]{"gcool","gbal","gfull"})
            MarkPreset(tag,Gpu(tag,applied),gpuPending.Count>0&&Gpu(tag,sel));
        GpuPendingHost.Child=!anyGpu?null:gpuPending.Count>0?ListUi.Pill("● Not applied: "+string.Join(", ",gpuPending),ListUi.Tone.Warn,12)
            :ListUi.Pill("✓ Matches what's applied",ListUi.Tone.Good,12);
        if(gpuPending.Count==0&&GpuPreviewNote.Text.StartsWith("Preview only"))GpuPreviewNote.Text="A choice only fills in the settings below – nothing changes until you press Apply GPU limits.";
    }

    /// <summary>"Turbo is off" becomes a warning card with an icon and a short pulse (once per visit).</summary>
    void ShowTurboWarning(bool on)
    {
        CpuTopIcon.Visibility=on?Visibility.Visible:Visibility.Collapsed;
        CpuTopBox.Padding=on?new Thickness(14,10,14,10):new Thickness(0);
        CpuTopBox.BorderThickness=new Thickness(on?1:0);
        CpuTopBox.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty,"WarnBrush");
        CpuTopBox.Background=on?Wash("WarnBrush",0x1E):null;
        CpuTop.FontSize=on?13.5:12.5;
        if(on)Attention(CpuTopBox,"turbo-off");
    }

    /// <summary>The GPU header pill, one pill per GPU setting in "Right now", and what this PC offers.</summary>
    void ShowGpuState()
    {
        bool anyGpu=gpuHasTemp||gpuHasBoost||gpuHasClock;
        GpuPresets.Visibility=GpuPreviewNote.Visibility=anyGpu?Visibility.Visible:Visibility.Collapsed;
        bool limited=gpuHasClock&&S.GpuMaxClock>0||gpuHasTemp&&S.GpuTempTarget>0||gpuHasBoost&&S.GpuDynamicBoost>0;
        GpuPillHost.Child=!anyGpu?ListUi.Pill("No GPU controls here",ListUi.Tone.Neutral)
            :limited?ListUi.Pill(gpuHasClock&&S.GpuMaxClock>0?$"● GPU capped at {S.GpuMaxClock} MHz":"● GPU limits on",ListUi.Tone.Accent)
            :ListUi.Pill("✓ No GPU limit · full speed",ListUi.Tone.Good);

        GpuActivePills.Children.Clear();
        void Add(string text,bool on)
        {
            var p=ListUi.Pill((on?"● ":"○ ")+text,on?ListUi.Tone.Accent:ListUi.Tone.Neutral,12);
            p.Margin=new Thickness(0,0,6,4);GpuActivePills.Children.Add(p);
        }
        if(gpuHasClock)Add("Top clock: "+(S.GpuMaxClock>0?$"{S.GpuMaxClock} MHz":"no limit"),S.GpuMaxClock>0);
        if(gpuHasTemp)Add("Temperature target: "+(S.GpuTempTarget>0?$"{S.GpuTempTarget} °C":"laptop default"),S.GpuTempTarget>0);
        if(gpuHasBoost)Add("Dynamic boost: "+(S.GpuDynamicBoost>0?$"{S.GpuDynamicBoost} W":"laptop default"),S.GpuDynamicBoost>0);

        var offers=new List<string>();var missing=new List<string>();
        (gpuHasClock?offers:missing).Add(gpuHasClock?$"top clock {GpuLimits.ClockChoices.Min()}–{GpuLimits.ClockChoices.Max()} MHz (NVIDIA driver)":"top clock (needs the NVIDIA driver's nvidia-smi)");
        (gpuHasTemp?offers:missing).Add(gpuHasTemp?$"temperature target {GpuLimits.TempChoices.Min()}–{GpuLimits.TempChoices.Max()} °C (laptop firmware)":"temperature target");
        (gpuHasBoost?offers:missing).Add(gpuHasBoost?$"dynamic boost {GpuLimits.BoostChoices.Min()}–{GpuLimits.BoostChoices.Max()} W (laptop firmware)":"dynamic boost");
        GpuSupport.Text=(offers.Count>0?"This PC offers: "+string.Join(" · ",offers)+".":"This PC offers no GPU limits.")+
            (missing.Count>0?"  Not available here: "+string.Join(", ",missing)+".":"");
    }

    // ---------- stress test: the last run's summary in the tiles ----------

    record StressSummary(DateTime At,int Seconds,double AvgLoad,double AvgMhz,double? Peak,double MinPerf,bool Throttled,bool Completed,string Verdict);
    /// <summary>Kept while FusionDeck runs (the stress test itself saves nothing to disk).</summary>
    static StressSummary? lastStress;

    void RememberStress(StressResult r)
    {
        var s=r.Samples;
        if(s.Count==0)return;
        var temps=s.Where(x=>x.TempC!=null).Select(x=>x.TempC!.Value).ToList();
        lastStress=new(DateTime.Now,s[^1].Second,s.Average(x=>x.Load),s.Average(x=>x.Mhz),temps.Count>0?temps.Max():null,s.Min(x=>x.PerfLimit),r.Throttled,r.Completed,r.Verdict);
    }

    /// <summary>Between runs the tiles show the last run (this session); before the first run they say so.</summary>
    void ShowLastStress()
    {
        if(StressTilesNote==null||_stressCts!=null)return;
        if(lastStress is not {} l)
        {
            StressTilesNote.Text="NO RUN YET – the results of your next test appear here";
            StressPillHost.Child=null;
            return;
        }
        string day=l.At.Date==DateTime.Today?"today":l.At.ToString("d MMM");
        StressTilesNote.Text=$"LAST RUN · {day} {l.At:HH:mm}"+(l.Completed?"":" · stopped early");
        StressPillHost.Child=l.Throttled?ListUi.Pill("⚠ CPU was limited",ListUi.Tone.Warn,12):ListUi.Pill("✓ No limits hit",ListUi.Tone.Good,12);
        StressTime.Text=$"{l.Seconds/60}:{l.Seconds%60:00}";StressTimeLbl.Text="test length";
        StressLoad.Text=$"{l.AvgLoad:0} %";StressLoadLbl.Text="average load";
        StressClock.Text=$"{l.AvgMhz/1000:0.00} GHz";StressClockLbl.Text="average clock";
        StressTemp.Text=l.Peak is double p?$"{p:0} °C":"no reading";StressPeak.Text="peak temperature";
        StressTemp.SetResourceReference(TextBlock.ForegroundProperty,ToneKey(l.Peak is double pk?(int)Math.Round(pk):null));
        StressPerf.Text=$"{l.MinPerf:0} %";StressPerfLbl.Text="lowest performance limit";
        StressPerf.SetResourceReference(TextBlock.ForegroundProperty,l.Throttled?"WarnBrush":"TextBrush");
        if(StressVerdict.Text.Length==0)StressVerdict.Text=l.Verdict;
    }
}
