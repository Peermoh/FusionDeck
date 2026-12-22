using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;
using PCOptimizer.Windows;

namespace PCOptimizer.Views;

public partial class ThermalView
{
    internal void UpdateMode()=>CurveDetails.IsExpanded=S.AdvancedView;
    bool curveBusy;
    (string Settings,double Peak,double Clock,double Load,ElectricalSummary Power)? curveBaseline;
    string CurveSettings=>$"{S.ThermalGuardEnabled}/{S.ThermalThreshold}/{S.AsusFanMode}/{S.CpuBoostOff}/{S.CpuMaxMhz}/{S.AsusSpl}/{S.AsusSppt}/{S.AsusFppt}/{S.AsusCustomCurves}";
    bool ConfirmCurve(string message)=>SkinDialog.Show(Window.GetWindow(this),message,"Experimental CPU curve trial",
        MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
    void UpdateCurve()
    {
        var reason=CurveTrial.BlockReason();
        bool idle=armouryClear&&!closingArmoury&&!curveBusy&&!CurveTrial.Pending&&!StressTest.Running&&_stressCts==null;
        ArmouryClose.IsEnabled=armouryTarget!=null&&!closingArmoury&&!curveBusy&&!CurveTrial.Pending&&!StressTest.Running&&_stressCts==null;
        ArmouryEnd.IsEnabled=ArmouryClose.IsEnabled;
        UpdateArmouryButtons();
        UvBaseline.Visibility=Visibility.Collapsed;
        UvTest.Visibility=Visibility.Collapsed;
        UvPrepare.Content=curveBusy?"Checking…":!CurveTrial.Ready?"Start guided check":curveBaseline?.Settings!=CurveSettings?"Record baseline":$"Test offset {TuneSteps.Value:0} (60 s)";
        UvPrepare.IsEnabled=idle&&reason==null;
        UvAuto.IsEnabled=idle&&reason==null;
        UpdateKept();
        UvAuto.Visibility=reason==null?Visibility.Visible:Visibility.Collapsed;
        TuneSteps.IsEnabled=reason==null&&!curveBusy&&!CurveTrial.Pending;
        ClearCurve.IsEnabled=!curveBusy&&!CurveTrial.Pending;
        UvBaseline.IsEnabled=idle&&reason==null&&CurveTrial.Ready;
        UvTest.IsEnabled=UvBaseline.IsEnabled&&curveBaseline!=null;
        UvRestore.IsEnabled=curveBusy||CurveTrial.Pending;
        StressBtn.IsEnabled=!curveBusy&&!CurveTrial.Pending;
        UvState.Text=CurveTrial.Pending?CurveTrial.Status:curveBusy?"Checking or measuring CPU performance. You can stop at any time.":reason??(CurveTrial.Ready?"Interface verified. "+CurveTrial.Status:"Connect AC power, save your work and close other tuners. The guide checks support and asks before each load test.");
    }
    async void PrepareCurve(object sender,RoutedEventArgs e)
    {
        if(closingArmoury||!armouryClear)return;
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
    (int Steps,TrialRun Baseline,TrialRun Trial,List<string[]> Rows)? pendingVerdict;
    string lastTrialReport="";
    void ShowVerdict(int steps,TrialVerdict.Answer a,List<string[]> rows)
    {
        var panel=new StackPanel();
        panel.Children.Add(ToolkitView.ReportTable(["Test","Peak","Clock","Load","Voltage","Power"],[18,16,19,13,17,17],rows));
        var title=new TextBlock{Text=a.Measurable?"What this means   ·   measurable improvement":"What this means   ·   no measurable change",FontWeight=FontWeights.SemiBold,FontSize=15,Margin=new Thickness(0,12,0,4)};
        title.SetResourceReference(TextBlock.ForegroundProperty,"AccentLightBrush");
        panel.Children.Add(title);
        foreach(var (q,ans) in new[]{("Is the undervolt active now?",a.Active),("How much did it change?",a.Amount),("Any benefit?",a.Benefit),("Is it safe?",a.Safety),("What next?",a.Next)})
        {
            var line=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,3)};
            line.Inlines.Add(new System.Windows.Documents.Run(q+"  "){FontWeight=FontWeights.SemiBold});
            line.Inlines.Add(new System.Windows.Documents.Run(ans));
            panel.Children.Add(line);
        }
        var export=new Button{Content="Export results",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,8,0,0)};
        Helpers.Icon.SetGlyph(export,"\uEDE1");
        export.Click+=(_,_)=>ExportTrial();
        panel.Children.Add(export);
        UvComparison.Content=panel;
        var (maker,model)=DeviceInfo.Current.Value;
        string cpu="";try{cpu=SystemMonitor.CpuName();}catch{}
        var t=new System.Text.StringBuilder();
        t.AppendLine("FusionDeck undervolt trial");
        t.AppendLine($"Created   {DateTime.Now:yyyy-MM-dd HH:mm:ss}   ·   {BuildInfo.Label}");
        t.AppendLine($"PC        {maker} {model}");
        t.AppendLine($"CPU       {cpu}");
        t.AppendLine($"Offset    {steps} curve steps (all cores), 60 seconds");
        t.AppendLine();
        t.AppendLine(string.Join("\t",["Test","Peak","Clock","Load","Voltage","Power"]));
        foreach(var r in rows)t.AppendLine(string.Join("\t",r));
        t.AppendLine();
        t.AppendLine("Is the undervolt active now?  "+a.Active);
        t.AppendLine("How much did it change?       "+a.Amount);
        t.AppendLine("Any benefit?                  "+a.Benefit);
        t.AppendLine("Is it safe?                   "+a.Safety);
        t.AppendLine("What next?                    "+a.Next);
        t.AppendLine();
        t.AppendLine("Firmware status: "+CurveTrial.Status);
        t.AppendLine("Test result:     "+UvLive.Text);
        t.AppendLine("Voltage is the average requested core voltage (VID) when the CPU does not report a measured value.");
        lastTrialReport=t.ToString();
        UndervoltHistory.Add("Single trial",$"Offset {steps}   ·   {a.Amount.Split('(')[0].Trim()}   ·   {(a.Measurable?"measurable gain":"no measurable change")}",lastTrialReport);
        RefreshHistory();
    }
    /// <summary>Lists earlier runs under "History of runs"; each opens to its full report.</summary>
    void RefreshHistory()
    {
        UvHistory.Children.Clear();
        var list=UndervoltHistory.Load();
        if(list.Count==0){UvHistory.Children.Add(new TextBlock{Text="No runs yet. Each finished trial or automatic run is saved here.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,0)});return;}
        foreach(var entry in list)
        {
            var text=new TextBox{Text=entry.Report,IsReadOnly=true,TextWrapping=TextWrapping.NoWrap,FontFamily=new System.Windows.Media.FontFamily("Consolas"),
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=320,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(0,4,0,4)};
            var save=new Button{Content="Export this run",HorizontalAlignment=HorizontalAlignment.Left};
            Helpers.Icon.SetGlyph(save,"\uEDE1");
            save.Click+=(_,_)=>{lastTrialReport=entry.Report;ExportTrial();};
            var body=new StackPanel();body.Children.Add(text);body.Children.Add(save);
            UvHistory.Children.Add(new Expander{Header=$"{entry.At:yyyy-MM-dd HH:mm}   ·   {entry.Kind}   ·   {entry.Title}",Content=body,Margin=new Thickness(0,4,0,0)});
        }
        var clear=new Button{Content="Clear history",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,8,0,0)};
        clear.Click+=(_,_)=>{if(ConfirmCurve("Delete the saved history of undervolt runs? Exported files are not affected.")){UndervoltHistory.Clear();RefreshHistory();}};
        UvHistory.Children.Add(clear);
    }
    void ExportTrial()
    {
        if(lastTrialReport.Length==0)return;
        var dialog=new Microsoft.Win32.SaveFileDialog{FileName=$"FusionDeck-undervolt-{DateTime.Now:yyyyMMdd-HHmm}.txt",Filter="Text report|*.txt",Title="Export undervolt results"};
        if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
        try{System.IO.File.WriteAllText(dialog.FileName,lastTrialReport);UvLive.Text="Results saved to "+dialog.FileName;}
        catch(Exception ex){UvLive.Text="Export failed. "+ex.Message;}
    }
    async void RunCurve(object sender,RoutedEventArgs e)
    {
        if(closingArmoury||!armouryClear)return;
        if(CurveTrial.TargetBusy||CurveTrial.HasTarget){UvLive.Text="Restore the AMD temperature target before CPU efficiency testing.";return;}
        if(CurveTrial.KeptOffset!=0){UvLive.Text=$"Offset {CurveTrial.KeptOffset} is applied. Use Revert to 0 before testing.";return;}
        bool trial=sender==UvTest;
        if(curveBusy||_stressCts!=null||CurveTrial.Pending||StressTest.Running||!CurveTrial.Ready)return;
        if(ThermalGuard.Active){UvLive.Text="Wait for the temperature guard to release its limits before testing.";return;}
        int steps=(int)TuneSteps.Value;
        var prior=curveBaseline;
        if(trial&&prior?.Settings!=CurveSettings){UvLive.Text="Record a fresh baseline with the current settings.";return;}
        string question=trial
            ?$"Request {steps} all-core curve steps, then run a gradual CPU test for 60 seconds? These are curve steps, not millivolts. FusionDeck will request zero when finished or stopped. It cannot read or restore previous offsets. A crash can prevent reset and cause data loss. Save work first. Restart Windows if reset is unconfirmed."
            :"Record a 60-second baseline with gradual CPU load up to 100%? This can raise temperature and fan noise. No offset will be applied.";
        if(!ConfirmCurve(question+$"\nStops on a reading of {StressTest.StopLimit(true):0} °C or higher."+"\n\nContinue only if the current curve is zero and other tuners are closed. Continue?")||!IsLoaded)return;
        using var source=new CancellationTokenSource();
        _stressCts=source;curveBusy=true;UpdateCurve();
        var settings=CurveSettings;
        UvLive.Text="Checking AC power, temperature and tuning tools...";
        try
        {
            CurveProgress.Visibility=Visibility.Visible;
            CurveProgress.Value=0;
            CurveProgress.IsIndeterminate=true;
            await StressTest.CheckSensor("ASUS temperature and tuning checks",()=>{CurveTrial.Preflight();return true;},TimeSpan.FromSeconds(5),source.Token);
            double preparedClock=await StressTest.PrepareClock(source.Token,text=>UvLive.Text=text);
            source.Token.ThrowIfCancellationRequested();
            if(ThermalGuard.Active || settings!=CurveSettings){UvLive.Text="Settings changed. Repeat the check.";return;}
            UvLive.Text="Verifying temperature and charger before starting...";
            if(trial)await CurveTrial.Start(steps,source);
            else await StressTest.CheckSensor("ASUS temperature and tuning checks",()=>{CurveTrial.Preflight();return true;},TimeSpan.FromSeconds(5),source.Token);
            source.Token.ThrowIfCancellationRequested();
            UpdateCurve();
            trialReadings=new();
            var progress=new Progress<StressSample>(sample=>{
                if(_stressCts!=source)return;
                if(ArmouryApp.IsPresent()){source.Cancel();return;}
                CurveProgress.IsIndeterminate=false;
                CurveProgress.Value=Math.Min(60,sample.Second);
                UvLive.Text=$"{(trial?"Trial":"Baseline")} running  ·  {Math.Max(0,60-sample.Second)} s left   {sample.TempC:0.0} \u00b0C   {sample.Mhz:0} MHz   {sample.Load:0}% load";
            });
            var result=await Task.Run(()=>StressTest.RunAsync(TimeSpan.FromMinutes(1),progress,source.Token,true,true,preparedClock));
            source.Token.ThrowIfCancellationRequested();
            if(!result.Completed){curveBaseline=null;UvComparison.Content="";UvLive.Text=result.Verdict+" — "+result.Details;return;}
            if(ThermalGuard.Active||settings!=CurveSettings||!CurveTrial.OnAc||trial&&settings!=prior?.Settings)
            {UvLive.Text="Conditions changed. Repeat the comparison.";return;}
            var samples=result.Samples;
            double peak=samples.Max(x=>x.TempC!.Value),mhz=samples.Average(x=>x.Mhz),load=samples.Average(x=>x.Load);
            var power=ElectricalSummary.From(trialReadings);
            if(!trial)curveBaseline=(settings,peak,mhz,load,power);
            var b=curveBaseline!.Value;
            static string[] Metrics(string label,double peak,double clock,double load,ElectricalSummary sample)=>
                [label,$"{peak:0.0} °C",$"{clock:0} MHz",$"{load:0}%",sample.Volts is double v?$"{v:0.000} V":"—",sample.Watts is double w?$"{w:0.0} W":"—"];
            var rows=new List<string[]>{Metrics("Baseline",b.Peak,b.Clock,b.Load,b.Power)};
            if(trial)rows.Add(Metrics($"{steps} trial",peak,mhz,load,power));
            UvComparison.Content=ToolkitView.ReportTable(["Test","Peak","Clock","Load","Voltage","Power"],[18,16,19,13,17,17],rows);
            // The plain-language summary is shown after the reset to zero, below.
            if(trial)pendingVerdict=(steps,new TrialRun(b.Peak,b.Clock,b.Load,b.Power.Volts,b.Power.Watts),new TrialRun(peak,mhz,load,power.Volts,power.Watts),rows);
            UvLive.Text=result.Verdict+(trial?" "+power.Compare(b.Power,load-b.Load,mhz/b.Clock)+" A short test cannot prove stability.":" Baseline saved. Review the selected curve trial or stop here.");
        }
        catch(OperationCanceledException){UvLive.Text=ArmouryApp.IsPresent()?"Test stopped. Check Armoury Crate before retrying.":"Test stopped.";}
        catch(Exception ex){UvLive.Text=ex.Message;}
        finally
        {
            trialReadings=null;
            CurveProgress.IsIndeterminate=false;
            CurveProgress.Visibility=Visibility.Collapsed;
            if(trial&&CurveTrial.Pending)
            {
                try{await CurveTrial.Restore();}
                catch(Exception ex){UvLive.Text=ex.Message;}
            }
            if(pendingVerdict is var (vs,vb,vt,vrows))
            {
                pendingVerdict=null;
                bool reset=!CurveTrial.Pending&&CurveTrial.Status.StartsWith("Reset acknowledged",StringComparison.Ordinal);
                ShowVerdict(vs,TrialVerdict.Explain(vs,vb,vt,reset),vrows);
            }
            _stressCts=null;curveBusy=false;UpdateCurve();
        }
    }
}
