using System.Windows;
using PCOptimizer.Services;
using PCOptimizer.Windows;

namespace PCOptimizer.Views;

public partial class ThermalView
{
    internal void UpdateMode()=>CurveDetails.IsExpanded=S.AdvancedView;
    bool curveBusy;
    (string Settings,double Peak,double Clock,double Load)? curveBaseline;
    string CurveSettings=>$"{S.AsusFanMode}/{S.CpuBoostOff}/{S.CpuMaxMhz}/{S.AsusSpl}/{S.AsusCustomCurves}";
    bool ConfirmCurve(string message)=>SkinDialog.Show(Window.GetWindow(this),message,"Experimental CPU curve trial",
        MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
    void UpdateCurve()
    {
        var reason=CurveTrial.BlockReason();
        bool idle=!curveBusy&&!CurveTrial.Pending&&!StressTest.Running&&_stressCts==null;
        UvBaseline.Visibility=Visibility.Collapsed;
        UvTest.Visibility=Visibility.Collapsed;
        UvPrepare.Content=curveBusy?"Checking…":!CurveTrial.Ready?"Start guided check":curveBaseline?.Settings!=CurveSettings?"Record baseline":"Review −1 step trial";
        UvPrepare.IsEnabled=idle&&reason==null;
        UvBaseline.IsEnabled=idle&&reason==null&&CurveTrial.Ready;
        UvTest.IsEnabled=UvBaseline.IsEnabled&&curveBaseline!=null;
        UvRestore.IsEnabled=curveBusy||CurveTrial.Pending;
        StressBtn.IsEnabled=!curveBusy&&!CurveTrial.Pending;
        UvState.Text=CurveTrial.Pending?CurveTrial.Status:reason??(CurveTrial.Ready?"Interface verified. "+CurveTrial.Status:"Connect AC power, save your work and close other tuners. The guide checks support and asks before each load test.");
    }
    async void PrepareCurve(object sender,RoutedEventArgs e)
    {
        if(CurveTrial.Ready){RunCurve(curveBaseline?.Settings==CurveSettings?UvTest:UvBaseline,e);return;}
        if(curveBusy||_stressCts!=null||!ConfirmCurve("Download the pinned RyzenSMU module from G-Helper on GitHub into memory and check the installed PawnIO interface? Both files are checked by SHA-256. This check sends no curve adjustment."))return;
        using var source=new CancellationTokenSource();
        _stressCts=source;curveBusy=true;UpdateCurve();
        UvLive.Text="Verifying module and CPU interface...";
        try
        {
            await CurveTrial.Prepare(source.Token);
            UvLive.Text="Support check passed. Next, measure performance at your existing settings.";
        }
        catch(Exception ex){UvLive.Text=ex.Message;}
        finally{_stressCts=null;curveBusy=false;UpdateCurve();}
        if(IsLoaded&&IsVisible&&CurveTrial.Ready&&!source.IsCancellationRequested)RunCurve(UvBaseline,e);
    }
    async void StopCurve(object sender,RoutedEventArgs e)
    {
        _stressCts?.Cancel();
        if(!CurveTrial.Pending)return;
        try{await CurveTrial.Restore();}
        catch(Exception ex){UvLive.Text=ex.Message;}
        UpdateCurve();
    }
    async void RunCurve(object sender,RoutedEventArgs e)
    {
        bool trial=sender==UvTest;
        if(curveBusy||_stressCts!=null||CurveTrial.Pending||StressTest.Running||!CurveTrial.Ready)return;
        int steps=-1;
        var prior=curveBaseline;
        if(trial&&prior?.Settings!=CurveSettings){UvLive.Text="Record a fresh baseline with the current settings.";return;}
        string question=trial
            ?$"Request {steps} all-core curve steps, then run a gradual CPU test for 60 seconds? These are curve steps, not millivolts. FusionDeck will request zero when finished or stopped. It cannot read or restore previous offsets. A crash can prevent reset and cause data loss. Save work first. Restart Windows if reset is unconfirmed."
            :"Record a 60-second baseline with gradual CPU load up to 100%? This can raise temperature and fan noise. No offset will be applied.";
        if(!ConfirmCurve(question+"\n\nContinue only if the current curve is zero and other tuners are closed. Continue?")||!IsLoaded)return;
        using var source=new CancellationTokenSource();
        _stressCts=source;curveBusy=true;UpdateCurve();
        var settings=CurveSettings;
        UvLive.Text="Checking AC power, temperature and tuning tools...";
        try
        {
            if(trial)await CurveTrial.Start(steps,source);
            else await Task.Run(CurveTrial.Preflight,source.Token);
            source.Token.ThrowIfCancellationRequested();
            UpdateCurve();
            var progress=new Progress<StressSample>(sample=>{
                if(_stressCts==source)UvLive.Text=$"{sample.Second} / 60 s   {sample.TempC:0.0} \u00b0C   {sample.Mhz:0} MHz   {sample.Load:0}% load";
            });
            var result=await Task.Run(()=>StressTest.RunAsync(TimeSpan.FromMinutes(1),progress,source.Token,true,true));
            source.Token.ThrowIfCancellationRequested();
            if(!result.Completed){UvLive.Text=result.Verdict+" "+result.Details;return;}
            if(settings!=CurveSettings||!CurveTrial.OnAc||trial&&settings!=prior?.Settings)
            {UvLive.Text="Conditions changed. Repeat the comparison.";return;}
            var samples=result.Samples;
            double peak=samples.Max(x=>x.TempC!.Value),mhz=samples.Average(x=>x.Mhz),load=samples.Average(x=>x.Load);
            if(!trial)curveBaseline=(settings,peak,mhz,load);
            var b=curveBaseline!.Value;
            UvComparison.Text=$"Baseline   {b.Peak:0.0} \u00b0C peak   {b.Clock:0} MHz average   {b.Load:0}% load";
            if(trial)UvComparison.Text+=$"\n{steps} steps   {peak:0.0} \u00b0C ({peak-b.Peak:+0.0;-0.0;0.0})   {mhz:0} MHz ({mhz-b.Clock:+0;-0;0})   {load:0}% load";
            UvLive.Text=result.Verdict+(trial?" Compare the measurements. A short test cannot prove stability.":" Baseline saved. Review the optional one-step trial or stop here.");
        }
        catch(OperationCanceledException){UvLive.Text="Test stopped.";}
        catch(Exception ex){UvLive.Text=ex.Message;}
        finally
        {
            if(trial&&CurveTrial.Pending)
            {
                try{await CurveTrial.Restore();}
                catch(Exception ex){UvLive.Text=ex.Message;}
            }
            _stressCts=null;curveBusy=false;UpdateCurve();
        }
    }
}
