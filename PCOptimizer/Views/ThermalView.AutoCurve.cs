using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>
/// "Find my best offset": baseline, then -5, -10 ... -30, one 60-second trial each with a cool-down in between.
/// Every trial resets to zero before the next. Stops at the first clock drop, hardware error, overheating
/// or failed reset, then recommends an offset with a safety margin. Nothing is kept applied.
/// </summary>
public partial class ThermalView
{
    const int CoolBelowC=65;
    void HistoryOpened(object sender,RoutedEventArgs e)=>RefreshHistory();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);
    const uint EsContinuous=0x80000000,EsSystemRequired=0x1,EsDisplayRequired=0x2;

    /// <summary>
    /// One 60-second run. Returns null (with a reason) when it could not be measured; throws only when the
    /// run must stop (cancelled, reset not acknowledged). Power and voltage are sampled here, independent of
    /// which page is visible, so leaving the page or minimising does not lose them.
    /// </summary>
    async Task<TrialRun?> MeasureOnce(int? offset,CancellationTokenSource source,string label,Action<string> fail)
    {
        await CoolDown(source.Token,label);
        double preparedClock;
        try
        {
            // Everything before the offset is applied: a failure here changes nothing and can simply be retried.
            await StressTest.CheckSensor("ASUS temperature and tuning checks",()=>{CurveTrial.Preflight();return true;},TimeSpan.FromSeconds(5),source.Token);
            preparedClock=await StressTest.PrepareClock(source.Token,text=>UvLive.Text=label+"   ·   "+text);
        }
        catch(Exception ex) when(ex is TimeoutException or InvalidOperationException or System.IO.IOException){fail(ex.Message);return null;}
        source.Token.ThrowIfCancellationRequested();
        await HardwareSensors.WaitAsync(TimeSpan.FromSeconds(5));
        // A trial's own token: the firmware reset cancels it, which must not cancel the whole run.
        using var step=CancellationTokenSource.CreateLinkedTokenSource(source.Token);
        using var samplerStop=new CancellationTokenSource();
        var electrical=new List<ElectricalReading>();
        Task? sampler=null;
        try
        {
            if(offset is int o)await CurveTrial.Start(o,step);
            sampler=Task.Run(async()=>{
                while(!samplerStop.IsCancellationRequested)
                {
                    var reading=HardwareSensors.Electrical();
                    if(reading!=default)lock(electrical)electrical.Add(reading);
                    try{await Task.Delay(2000,samplerStop.Token);}catch(OperationCanceledException){}
                }
            });
            CurveProgress.IsIndeterminate=false;
            var progress=new Progress<StressSample>(sample=>{
                if(ArmouryApp.IsPresent()){source.Cancel();return;}
                CurveProgress.Value=Math.Min(60,sample.Second);
                UvLive.Text=$"{label}   ·   {Math.Max(0,60-sample.Second)} s left   {sample.TempC:0.0} °C   {sample.Mhz:0} MHz   {sample.Load:0}% load";
            });
            var result=await Task.Run(()=>StressTest.RunAsync(TimeSpan.FromMinutes(1),progress,step.Token,true,true,preparedClock));
            source.Token.ThrowIfCancellationRequested();
            if(!result.Completed){fail(result.Throttled?"the CPU reached the temperature limit":result.Verdict+" "+result.Details);return null;}
            var s=result.Samples.Where(x=>x.TempC.HasValue).ToList();
            if(s.Count<30){fail($"only {s.Count} readings were collected");return null;}
            List<ElectricalReading> e;lock(electrical)e=electrical.ToList();
            var volts=e.Where(x=>x.Volts.HasValue).Select(x=>x.Volts!.Value).ToList();
            var watts=e.Where(x=>x.Watts.HasValue).Select(x=>x.Watts!.Value).ToList();
            return new TrialRun(s.Max(x=>x.TempC!.Value),s.Average(x=>x.Mhz),s.Average(x=>x.Load),
                volts.Count>=15?volts.Average():null,watts.Count>=15?watts.Average():null);
        }
        finally
        {
            samplerStop.Cancel();
            if(sampler!=null)try{await sampler;}catch{}
            if(CurveTrial.Pending)await CurveTrial.Restore();   // throws if the reset is not acknowledged: the run stops
        }
    }

    async Task CoolDown(CancellationToken token,string label)
    {
        var until=DateTime.UtcNow.AddMinutes(5);
        CurveProgress.IsIndeterminate=true;
        while(DateTime.UtcNow<until)
        {
            int? t=null;try{t=AsusAcpi.Instance?.CpuTempC();}catch{}
            if(t is int c&&c<CoolBelowC)return;
            UvLive.Text=$"{label}   ·   cooling down to {CoolBelowC} °C before the next run ({(t is int x?x+" °C":"reading")})";
            await Task.Delay(3000,token);
        }
    }

    /// <summary>Runs one offset, retrying once after a measurement problem (not after a hardware error).</summary>
    async Task<(TrialRun? Run,string? Why)> MeasureWithRetry(int? offset,CancellationTokenSource source,string label,DateTime started)
    {
        string? why=null;
        for(int attempt=1;attempt<=2;attempt++)
        {
            var run=await MeasureOnce(offset,source,label+(attempt>1?"   ·   retry":""),r=>why=r);
            if(run!=null)return (run,null);
            if(offset!=null&&await Task.Run(()=>AutoTune.WheaErrorsSince(started))>0)break;
        }
        return (null,why);
    }

    async void AutoFind(object sender,RoutedEventArgs e)
    {
        if(closingArmoury||!armouryClear)return;
        if(curveBusy||_stressCts!=null||CurveTrial.Pending||StressTest.Running)return;
        if(CurveTrial.KeptOffset!=0){UvLive.Text=$"Offset {CurveTrial.KeptOffset} is applied. Use Revert to 0 before testing.";return;}
        if(!CurveTrial.Ready){UvLive.Text="Run the guided check first (Start guided check), then use the automatic finder.";return;}
        if(CurveTrial.TargetBusy||CurveTrial.HasTarget){UvLive.Text="Restore the AMD temperature target before CPU efficiency testing.";return;}
        if(ThermalGuard.Active){UvLive.Text="Wait for the temperature guard to release its limits before testing.";return;}
        // Check everything that would stop the run before asking, so it does not fail half-way for a known reason.
        try{await Task.Run(CurveTrial.Preflight);}
        catch(Exception ex){UvLive.Text="Cannot start yet: "+ex.Message;return;}
        await HardwareSensors.WaitAsync(TimeSpan.FromSeconds(6));
        if(HardwareSensors.Electrical().Watts==null)
        {UvLive.Text="Cannot start yet: CPU power readings are unavailable, so results could not be compared. "+HardwareSensors.MissingCpuReason();return;}
        var plan=AutoTune.Plan(CurveTrial.UnsafeOffset);
        if(plan.Count==0){UvLive.Text=$"Offset {CurveTrial.UnsafeOffset} crashed before, so there is nothing safer left to try automatically.";return;}
        int minutes=(plan.Count+1)*2+2;
        if(!ConfirmCurve($"Find the best undervolt automatically?\n\nFusionDeck will record a baseline, then test offsets {string.Join(", ",plan)} for 60 seconds each, cooling down to {CoolBelowC} °C between runs. About {minutes}–{minutes+10} minutes, with full fan noise. Sleep and screen-off are paused during the test.\n\n"+
            "Every trial is reset to zero before the next one. Testing stops at the first clock drop, Windows hardware error (WHEA), overheating or failed reset. "+
            (CurveTrial.UnsafeOffset is int u?$"Offset {u} crashed earlier, so the test stays above it. ":"")+
            "A crash or freeze is possible and can lose unsaved work: save and close everything first. Keep the charger connected, do not change fan or power modes, and do not use the laptop during the test.\n\nNothing stays applied afterwards. Start?")||!IsLoaded)return;
        using var source=new CancellationTokenSource();
        _stressCts=source;curveBusy=true;UpdateCurve();
        CurveProgress.Visibility=Visibility.Visible;
        SetThreadExecutionState(EsContinuous|EsSystemRequired|EsDisplayRequired);
        var settings=CurveSettings;
        var steps=new List<AutoTune.Step>();
        string? stoppedBy=null;
        TrialRun? baseline=null;
        bool incomplete=false;
        try
        {
            var (first,why)=await MeasureWithRetry(null,source,"Baseline (no offset)",DateTime.UtcNow);
            baseline=first;
            if(baseline is not TrialRun b){UvLive.Text="Baseline could not be measured: "+(why??"").TrimEnd('.',' ')+". Nothing was changed; try again.";return;}
            if(b.Watts==null){UvLive.Text="Baseline power could not be measured, so offsets cannot be compared. Nothing was changed. "+HardwareSensors.MissingCpuReason();return;}
            curveBaseline=(settings,b.Peak,b.Clock,b.Load,new ElectricalSummary(b.Volts,b.Watts));
            for(int i=0;i<plan.Count;i++)
            {
                int offset=plan[i];
                if(settings!=CurveSettings){stoppedBy="a fan, power or guard setting changed during the test";incomplete=true;break;}
                if(!CurveTrial.OnAc){stoppedBy="the charger was disconnected";incomplete=true;break;}
                if(ThermalGuard.Active){stoppedBy="the temperature guard became active";incomplete=true;break;}
                var started=DateTime.UtcNow;
                var (run,failed)=await MeasureWithRetry(offset,source,$"Offset {offset}   ({i+1} of {plan.Count})",started);
                if(run is not TrialRun r)
                {
                    int whea=await Task.Run(()=>AutoTune.WheaErrorsSince(started));
                    if(whea>0){steps.Add(new(offset,default,false,$"Failed: Windows logged {whea} hardware error(s) (WHEA)"));stoppedBy=$"{offset} failed with hardware errors";break;}
                    steps.Add(new(offset,default,false,"Not measured: "+failed));
                    stoppedBy=$"{offset} could not be measured twice ({failed})";incomplete=true;break;
                }
                var problem=AutoTune.Failure(b,r,await Task.Run(()=>AutoTune.WheaErrorsSince(started)));
                steps.Add(new(offset,r,problem==null,problem??"Passed"));
                ShowAuto(b,steps,null,false);
                if(problem!=null){stoppedBy=$"{offset} failed, {problem}";break;}
            }
            ShowAuto(b,steps,stoppedBy,true,incomplete);
        }
        catch(OperationCanceledException){UvLive.Text="Automatic test stopped. The CPU was reset to zero."+(steps.Count>0?" Partial results are shown.":"");if(baseline is TrialRun pb&&steps.Count>0)ShowAuto(pb,steps,"stopped by you",true,true);}
        catch(Exception ex)
        {
            // Still show what was measured, with the reason the run ended.
            if(baseline is TrialRun eb&&steps.Count>0)ShowAuto(eb,steps,"error: "+ex.Message,true,true);
            UvLive.Text="Automatic test ended early: "+ex.Message+(CurveTrial.Pending?" Restart Windows to be sure the CPU is at stock.":"");
        }
        finally
        {
            SetThreadExecutionState(EsContinuous);
            CurveProgress.IsIndeterminate=false;
            CurveProgress.Visibility=Visibility.Collapsed;
            if(CurveTrial.Pending){try{await CurveTrial.Restore();}catch(Exception ex){UvLive.Text=ex.Message;}}
            _stressCts=null;curveBusy=false;UpdateCurve();
        }
    }

    static Border Tile(string label,string value,string note,string brush="AccentLightBrush")
    {
        var stack=new StackPanel();
        var l=new TextBlock{Text=label,FontSize=12};l.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
        var v=new TextBlock{Text=value,FontSize=24,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,2,0,2)};v.SetResourceReference(TextBlock.ForegroundProperty,brush);
        var n=new TextBlock{Text=note,FontSize=12,TextWrapping=TextWrapping.Wrap};n.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
        stack.Children.Add(l);stack.Children.Add(v);stack.Children.Add(n);
        var b=new Border{Child=stack,Padding=new Thickness(14,10,14,10),Margin=new Thickness(0,0,8,8),CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(1)};
        b.SetResourceReference(Border.BackgroundProperty,"PanelBrush");b.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        return b;
    }

    static TextBlock Heading(string text,double size=16)
    {
        var t=new TextBlock{Text=text,FontSize=size,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,6)};
        t.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
        return t;
    }

    /// <summary>One row per offset: a bar for power saved, coloured by result.</summary>
    static UIElement SavingsChart(TrialRun b,List<AutoTune.Step> steps)
    {
        var grid=new Grid{Margin=new Thickness(0,0,0,4)};
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(54)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(230)});
        double max=Math.Max(1,steps.Where(x=>x.Run.Watts!=null).Select(x=>(b.Watts??0)-x.Run.Watts!.Value).DefaultIfEmpty(0).Max());
        int row=0;
        foreach(var st in steps)
        {
            grid.RowDefinitions.Add(new RowDefinition{Height=new GridLength(30)});
            double saved=st.Run.Watts is double w&&b.Watts is double bw?bw-w:0;
            var name=new TextBlock{Text=st.Offset.ToString(),VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.SemiBold};
            var track=new Border{Height=12,CornerRadius=new CornerRadius(6),VerticalAlignment=VerticalAlignment.Center};
            track.SetResourceReference(Border.BackgroundProperty,"BorderBrush");
            var bar=new Border{Height=12,CornerRadius=new CornerRadius(6),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center};
            bar.SetResourceReference(Border.BackgroundProperty,st.Passed?"GoodBrush":st.Run==default?"WarnBrush":"BadBrush");
            var cell=new Grid();cell.Children.Add(track);cell.Children.Add(bar);
            cell.SizeChanged+=(_,e)=>bar.Width=st.Run==default?e.NewSize.Width*0.04:Math.Max(6,e.NewSize.Width*Math.Clamp(saved/max,0,1));
            string text=st.Passed?$"✓  {saved:0.0} W less · {(st.Run.Volts is double v&&b.Volts is double bv?$"{(v-bv)*1000:+0;-0} mV":"")}"
                :st.Run==default?"⚠  "+(st.Result.Length>60?st.Result[..60]+"…":st.Result):"✗  "+st.Result;
            var label=new TextBlock{Text=text,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0),TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=st.Result};
            Grid.SetRow(name,row);Grid.SetRow(cell,row);Grid.SetRow(label,row);Grid.SetColumn(cell,1);Grid.SetColumn(label,2);
            grid.Children.Add(name);grid.Children.Add(cell);grid.Children.Add(label);
            row++;
        }
        return grid;
    }

    void ShowAuto(TrialRun b,List<AutoTune.Step> steps,string? stoppedBy,bool final,bool incomplete=false)
    {
        static string V(double? v)=>v is double x?$"{x:0.000} V":"—";
        static string W(double? w)=>w is double x?$"{x:0.0} W":"—";
        var rows=new List<string[]>{new[]{"0 (baseline)","Reference",V(b.Volts),W(b.Watts),$"{b.Peak:0} °C",$"{b.Clock:0} MHz"}};
        foreach(var s in steps)
            rows.Add(s.Run==default?[s.Offset.ToString(),s.Result,"—","—","—","—"]:
                [s.Offset.ToString(),s.Result,V(s.Run.Volts)+(s.Run.Volts is double v&&b.Volts is double bv?$" ({(v-bv)*1000:+0;-0} mV)":""),
                 W(s.Run.Watts)+(s.Run.Watts is double w&&b.Watts is double bw?$" ({w-bw:+0.0;-0.0})":""),$"{s.Run.Peak:0} °C",$"{s.Run.Clock:0} MHz"]);
        var panel=new StackPanel();
        var passed=steps.Where(x=>x.Passed).ToList();

        // 1. One sentence: what happened.
        string headline=!final?$"Testing…  {steps.Count} offset(s) done so far."
            :incomplete?"The test did not finish, so there is no recommendation yet."
            :passed.Count==0?$"Your CPU did not pass even the mildest offset ({steps.FirstOrDefault()?.Offset})."
            :stoppedBy==null?$"Your CPU passed every offset down to {passed.Min(x=>x.Offset)}."
            :$"Your CPU passed down to {passed.Min(x=>x.Offset)}; {steps.Last().Offset} did not pass.";
        panel.Children.Add(Heading(headline,18));

        // 2. Benefit tiles for the best passed offset.
        var best=passed.Where(x=>x.Run.Watts!=null).OrderBy(x=>x.Run.Watts).FirstOrDefault();
        if(best!=null&&b.Watts is double bw0)
        {
            double dw=bw0-best.Run.Watts!.Value,dt=b.Peak-best.Run.Peak,dc=100*(best.Run.Clock-b.Clock)/b.Clock;
            var tiles=new System.Windows.Controls.Primitives.UniformGrid{Columns=4};
            tiles.Children.Add(Tile($"Power at {best.Offset}",$"−{dw:0.0} W",$"{100*dw/bw0:0}% less at full load"+(dw<TrialVerdict.PowerNoiseW?" (within normal variation)":""),dw>=TrialVerdict.PowerNoiseW?"GoodBrush":"AccentLightBrush"));
            tiles.Children.Add(Tile("Peak temperature",dt>=0.5?$"−{dt:0} °C":"same",$"{b.Peak:0} °C → {best.Run.Peak:0} °C",dt>=TrialVerdict.TempNoiseC?"GoodBrush":"AccentLightBrush"));
            tiles.Children.Add(Tile("Speed",Math.Abs(dc)<1?"unchanged":$"{dc:+0.0;-0.0}%",$"{b.Clock:0} → {best.Run.Clock:0} MHz"));
            tiles.Children.Add(Tile("Voltage",best.Run.Volts is double v&&b.Volts is double bv?$"{(v-bv)*1000:0} mV":"—","requested core voltage"));
            panel.Children.Add(tiles);
        }

        // 3. Every offset at a glance.
        panel.Children.Add(Heading("Power saved at each offset",14));
        panel.Children.Add(SavingsChart(b,steps));

        if(final)
        {
            var rec=AutoTune.Recommend(b,steps,stoppedBy,incomplete);
            // 4. The recommendation and what to do with it.
            var box=new StackPanel();
            var title=new TextBlock{Text=incomplete?"No recommendation yet":rec.Offset<0?$"Recommended: {rec.Offset}":"Recommended: keep 0 (stock)",FontSize=20,FontWeight=FontWeights.SemiBold};
            title.SetResourceReference(TextBlock.ForegroundProperty,"AccentLightBrush");
            box.Children.Add(title);
            box.Children.Add(new TextBlock{Text=rec.Summary,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,0)});
            if(rec.Offset<0&&!incomplete)
                box.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0),
                    Text="Good to know: these runs held every core at full load. Undervolt problems more often appear at idle or when one core boosts high in light work (browsing, opening apps). \"Apply\" therefore runs a 2-minute light-load check first, and FusionDeck backs off automatically if Windows crashes while the offset is on."});
            box.Children.Add(new TextBlock{Text="Right now your CPU is at "+(CurveTrial.KeptOffset!=0?$"offset {CurveTrial.KeptOffset}.":"stock (0). Nothing was kept applied."),FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)});
            var buttons=new WrapPanel{Margin=new Thickness(0,10,0,0)};
            if(rec.Offset<0&&!incomplete)
            {
                var apply=new Button{Content=$"Apply {rec.Offset} (2-minute check first)",Margin=new Thickness(0,0,8,0)};
                apply.SetResourceReference(StyleProperty,"Primary");
                Helpers.Icon.SetGlyph(apply,"\uE73E");
                int offset=rec.Offset;
                apply.Click+=(_,_)=>ApplyWithCheck(offset);
                buttons.Children.Add(apply);
            }
            var export=new Button{Content="Export results"};
            Helpers.Icon.SetGlyph(export,"\uEDE1");
            export.Click+=(_,_)=>ExportTrial();
            buttons.Children.Add(export);
            box.Children.Add(buttons);
            var card=new Border{Child=box,Padding=new Thickness(16),Margin=new Thickness(0,10,0,0),CornerRadius=new CornerRadius(12),BorderThickness=new Thickness(1)};
            card.SetResourceReference(Border.BackgroundProperty,"PanelBrush");card.SetResourceReference(Border.BorderBrushProperty,"AccentBrush");
            panel.Children.Add(card);

            var (maker,model)=DeviceInfo.Current.Value;
            string cpu="";try{cpu=SystemMonitor.CpuName();}catch{}
            var t=new System.Text.StringBuilder();
            t.AppendLine("FusionDeck automatic undervolt finder");
            t.AppendLine($"Created   {DateTime.Now:yyyy-MM-dd HH:mm:ss}   ·   {BuildInfo.Label}");
            t.AppendLine($"PC        {maker} {model}");
            t.AppendLine($"CPU       {cpu}");
            t.AppendLine();
            t.AppendLine(headline);
            t.AppendLine();
            t.AppendLine("Offset\tResult\tVoltage\tPower\tPeak\tClock");
            foreach(var r in rows)t.AppendLine(string.Join("\t",r));
            t.AppendLine();
            t.AppendLine(title.Text);
            t.AppendLine(rec.Summary);
            t.AppendLine("Firmware status: "+CurveTrial.Status);
            t.AppendLine("Voltage is the average requested core voltage (VID) when the CPU does not report a measured value. Each run is 60 seconds at full all-core load.");
            lastTrialReport=t.ToString();
            if(!incomplete)UvLive.Text=rec.Offset<0?$"Done. Recommended offset {rec.Offset}. The CPU is back at 0.":"Done. No worthwhile undervolt found. The CPU is back at 0.";
            ActivityLog.Add("Curve finder",title.Text);
            _ = CurveTrial.RecordTestBoost();
            UndervoltHistory.Add("Automatic finder",title.Text+$"   ·   tested {(steps.Count==0?"none":steps.Max(x=>x.Offset)+" to "+steps.Min(x=>x.Offset))}",lastTrialReport);
            RefreshHistory();
            RefreshOverview();
        }

        // 5. The raw numbers, for those who want them.
        panel.Children.Add(new Expander{Header="Detailed numbers",Margin=new Thickness(0,10,0,0),
            Content=ToolkitView.ReportTable(["Offset","Result","Voltage","Power","Peak","Clock"],[13,27,17,15,12,16],rows)});
        UvComparison.Content=panel;
    }

    /// <summary>
    /// Applies an offset after a 2-minute light-load check (single-core bursts and idle gaps, where undervolts
    /// usually fail). Windows hardware errors during the check undo it and suggest a milder offset.
    /// </summary>
    async void ApplyWithCheck(int offset)
    {
        if(curveBusy||_stressCts!=null||CurveTrial.Pending||StressTest.Running)return;
        if(await CurveTrial.BoostChangedSinceTest() is string changed)
        {
            UvLive.Text="Not applied. "+changed;
            SkinDialog.Show(changed,"Undervolt – test again first",MessageBoxButton.OK,MessageBoxImage.Information);
            return;
        }
        if(AppSettings.Current.CurveKeptOffset==offset)
        {   // this exact offset already passed its check on this PC: no need to spend 2 minutes again
            if(!ConfirmCurve($"Apply CPU offset {offset}?\n\nIt already passed its check on this PC, so it is applied right away. It stays on while FusionDeck runs and goes back to 0 when you exit. Save your work first."))return;
            curveBusy=true;UpdateCurve();
            try
            {
                using var prep=new CancellationTokenSource(TimeSpan.FromSeconds(60));
                if(!CurveTrial.Ready){UvLive.Text="Verifying module and CPU interface…";await CurveTrial.Prepare(prep.Token);}
                await Task.Run(()=>CurveTrial.ApplyKept(offset));
                UvLive.Text=$"Offset {offset} applied (it passed its check before).";
                ActivityLog.Add("CPU offset",$"Offset {offset} applied (checked before).");
            }
            catch(Exception ex){try{await Task.Run(()=>CurveTrial.RevertKept(forget:false));}catch{}UvLive.Text="Not applied: "+ex.Message;}
            finally{curveBusy=false;UpdateCurve();UpdateKept();}
            return;
        }
        if(!ConfirmCurve($"Apply CPU offset {offset}?\n\nFirst a 2-minute light-load check runs at this offset (short single-core bursts and idle pauses). If Windows reports hardware errors, the offset is removed.\n\n"+
            "Afterwards the offset stays on while FusionDeck runs. It is re-applied when FusionDeck starts and after sleep, and set back to 0 when you exit FusionDeck. If Windows crashes while it is on, FusionDeck will not re-apply it and will make it 5 steps milder.\n\n"+
            "Save your work first: a freeze or crash is possible. Continue?"))return;
        using var source=new CancellationTokenSource();
        _stressCts=source;curveBusy=true;UpdateCurve();
        CurveProgress.Visibility=Visibility.Visible;CurveProgress.IsIndeterminate=false;CurveProgress.Value=0;
        var started=DateTime.UtcNow;
        try
        {
            if(!CurveTrial.Ready){UvLive.Text="Verifying module and CPU interface…";await CurveTrial.Prepare(source.Token);}
            await Task.Run(()=>CurveTrial.ApplyKept(offset));
            var clock=System.Diagnostics.Stopwatch.StartNew();
            var load=Task.Run(()=>{
                // Bursts long enough for one core to reach its highest boost, then idle so it drops back.
                var sw=System.Diagnostics.Stopwatch.StartNew();
                double x=1;
                while(!source.IsCancellationRequested&&sw.Elapsed<TimeSpan.FromMinutes(2))
                {
                    var burst=System.Diagnostics.Stopwatch.StartNew();
                    while(burst.ElapsedMilliseconds<400)x=Math.Sqrt(x*1.0000001+0.5)+Math.Sin(x);
                    source.Token.WaitHandle.WaitOne(sw.Elapsed.TotalSeconds%20<15?600:2500);
                }
                GC.KeepAlive(x);
            });
            while(!load.IsCompleted)
            {
                await Task.Delay(1000);
                CurveProgress.Value=Math.Min(60,clock.Elapsed.TotalSeconds/2);
                UvLive.Text=$"Light-load check at offset {offset}   ·   {Math.Max(0,120-(int)clock.Elapsed.TotalSeconds)} s left";
            }
            source.Token.ThrowIfCancellationRequested();
            int whea=await Task.Run(()=>AutoTune.WheaErrorsSince(started));
            if(whea>0)
            {
                await Task.Run(()=>CurveTrial.RevertKept());
                UvLive.Text=$"Windows logged {whea} hardware error(s) at offset {offset}. The offset was removed. Try {Math.Min(0,offset+5)} instead.";
                return;
            }
            AppSettings.Current.CurveKeptOffset=offset;AppSettings.Current.Save();
            await CurveTrial.RecordTestBoost();
            UvLive.Text=$"Offset {offset} passed the light-load check and is now applied. Use the laptop normally; if anything freezes or crashes, FusionDeck will back off automatically.";
            ActivityLog.Add("CPU offset",$"Offset {offset} applied and kept.");
        }
        catch(OperationCanceledException){try{await Task.Run(()=>CurveTrial.RevertKept());}catch{}UvLive.Text="Stopped. The CPU is back at 0.";}
        catch(Exception ex){try{await Task.Run(()=>CurveTrial.RevertKept());}catch{}UvLive.Text="Not applied: "+ex.Message;}
        finally{CurveProgress.Visibility=Visibility.Collapsed;_stressCts=null;curveBusy=false;UpdateCurve();UpdateKept();}
    }

}
