using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>
/// The top of the undervolt card: one on/off switch, a "Stock vs your undervolt" table built from the newest
/// finder run, a coloured safety sentence and a row of readiness checks.
/// </summary>
public partial class ThermalView
{
    UndervoltSummary.Summary? uvSummary;
    DateTime wheaCheckedAt;
    int wheaSinceApply;
    bool wheaChecking;

    /// <summary>Kept for callers from the older layout: everything now lives in the overview.</summary>
    void UpdateKept()=>RefreshOverview();

    DateTime overviewAt;
    bool? overviewSensors;
    /// <summary>Called by the 2-second sensor poll: refreshes when the sensor state flips, and once a minute for "applied … ago".</summary>
    void OverviewTick()
    {
        bool ok=TuneWatts.Text.EndsWith(" W");
        if(ok!=overviewSensors||DateTime.UtcNow-overviewAt>TimeSpan.FromMinutes(1)){overviewSensors=ok;RefreshOverview();}
    }

    void RefreshOverview()
    {
        if(UvSwitch==null)return;
        overviewAt=DateTime.UtcNow;
        uvSummary=UndervoltSummary.Latest();
        int kept=CurveTrial.KeptOffset;
        bool busy=curveBusy||CurveTrial.Pending||StressTest.Running||_stressCts!=null;
        int? rec=uvSummary?.Recommended is int r&&r<0?r:null;

        // Switch
        UvSwitch.IsChecked=kept!=0;
        UvSwitch.IsEnabled=!busy&&(kept!=0||rec!=null)&&CurveTrial.BlockReason()==null;
        UvSwitchText.Text=kept!=0?$"Undervolt ON · {kept}":"Undervolt OFF";
        UvSwitchText.SetResourceReference(TextBlock.ForegroundProperty,kept!=0?"GoodBrush":"SubTextBrush");
        UvSwitchPill.SetResourceReference(Border.BorderBrushProperty,kept!=0?"GoodBrush":"BorderBrush");
        UvSwitchPill.Background=kept!=0?Wash("GoodBrush",0x2A):null;
        UvSwitchPill.ToolTip=kept!=0?"Turn off to go back to stock (0) right away."
            :rec!=null?(AppSettings.Current.CurveKeptOffset==rec?$"Turn on to apply {rec}. It passed its check before, so it is applied right away.":$"Turn on to apply {rec} (your last test's recommendation). A 2-minute light-load check runs first.")
            :"Run “Find best offset” first.";

        // Comparison table
        int shown=kept!=0?kept:rec??0;
        var mine=uvSummary==null||shown==0?null:uvSummary.For(shown);
        UvEmpty.Visibility=uvSummary==null?Visibility.Visible:Visibility.Collapsed;
        UvCompare.Visibility=uvSummary==null?Visibility.Collapsed:Visibility.Visible;
        if(uvSummary!=null)
        {
            var b=uvSummary.Baseline;
            UvStockV.Text=V(b.Volts);UvStockW.Text=W(b.Watts);UvStockT.Text=T(b.Peak);UvStockC.Text=C(b.Clock);
            UvMineV.Text=V(mine?.Volts);UvMineW.Text=W(mine?.Watts);UvMineT.Text=T(mine?.Peak);UvMineC.Text=C(mine?.Clock);
            Diff(UvDiffV,b.Volts,mine?.Volts,1000,"mV",0.5);
            Diff(UvDiffW,b.Watts,mine?.Watts,1,"W",TrialVerdict.PowerNoiseW/2);
            Diff(UvDiffT,b.Peak,mine?.Peak,1,"°C",0.5);
            ClockDiff(UvDiffC,b.Clock,mine?.Clock);
            string measured=mine!=null&&mine.Offset!=shown?$" · measured at {mine.Offset}":"";
            UvMineKind.Text=kept!=0?"✓ YOUR UNDERVOLT · ON":rec!=null?"RECOMMENDED · NOT ON YET":"NO WORTHWHILE OFFSET";
            UvMineKind.SetResourceReference(TextBlock.ForegroundProperty,kept!=0?"GoodBrush":"AccentLightBrush");
            UvMineHead.Text=shown!=0?$"Offset {shown}{measured}":"Stays at stock";
            UvMineCard.SetResourceReference(Border.BorderBrushProperty,kept!=0?"GoodBrush":"AccentLightBrush");
            UvMineCard.BorderThickness=new Thickness(kept!=0?2:1);
            double dim=kept!=0?1:0.55;
            foreach(var t in new[]{UvMineV,UvMineW,UvMineT,UvMineC,UvDiffV,UvDiffW,UvDiffT,UvDiffC})t.Opacity=dim;
            // Say plainly that the table is a saved test, not live, and when it no longer matches what's on now.
            var age=DateTime.Now-uvSummary.At;
            string when=age.TotalHours<1?"earlier today":uvSummary.At.Date==DateTime.Today?$"today {uvSummary.At:HH:mm}":uvSummary.At.Date==DateTime.Today.AddDays(-1)?$"yesterday {uvSummary.At:HH:mm}":$"{uvSummary.At:d MMM HH:mm}";
            string note=$"Saved full-load test from {when} – not live. Live readings are above the buttons.";
            if(mine!=null&&mine.Offset!=shown)note+=$" It measured {mine.Offset}; {(kept!=0?"you're on":"the recommendation is")} {shown} – “Find best offset again” refreshes it.";
            else if(age.TotalDays>=14)note+=" Over two weeks old – run “Find best offset again” to refresh it.";
            double? baseMhz=null;try{baseMhz=CpuLimits.BaseMhz.Value;}catch{}
            if(b.Clock is double clk&&baseMhz is double bm&&bm>0&&clk<=bm+150)
                note+=$" The CPU stayed at its base speed ({clk:0} MHz) in this test, so boost was off (the temperature guard, G-Helper's “CPU Boost: Disabled” or a speed limit). With boost off the CPU already runs cool, so an undervolt has little heat left to remove.";
            UvSourceNote.Text=note;
            UvSourceNote.TextWrapping=TextWrapping.Wrap;
        }
        else UvSourceNote.Text="";
        UvLegend.Visibility=UvCompare.Visibility;

        // Three headline tiles: the offset in use, and the saved test's change in peak temperature and power (same numbers as the table).
        UvTileOffset.Text=kept!=0?kept.ToString():"Off";
        UvTileOffset.SetResourceReference(TextBlock.ForegroundProperty,kept!=0?"GoodBrush":"TextBrush");
        UvTileOffsetNote.Text=kept!=0?"offset in use":rec!=null?$"stock voltage · {rec} recommended":"stock voltage";
        foreach(var (tile,from) in new[]{(UvTileTemp,UvDiffT),(UvTilePower,UvDiffW)})
        {
            bool has=uvSummary!=null&&mine!=null&&from.Text.Length>0;
            tile.Text=has?from.Text:"—";
            tile.Foreground=has?from.Foreground:(Brush)FindResource("SubTextBrush");
            tile.Opacity=has&&kept==0?0.55:1;
        }

        // Safety sentence
        if(busy)Verdict("…","AccentLightBrush","A test or check is running. Results appear below; you can stop at any time.");
        else if(kept!=0)
        {
            CheckWhea();
            string ago=Ago(DateTime.UtcNow-CurveTrial.KeptSince);
            bool checkedOk=AppSettings.Current.CurveKeptOffset==kept;
            if(wheaSinceApply>0)
                Verdict("!","BadBrush",$"Windows logged {wheaSinceApply} hardware error(s) since this offset was applied. Turn it off or choose a milder offset (for example {Math.Min(-1,kept+5)}).");
            else
                Verdict("✓","GoodBrush","Working and stable. Applied "+(ago=="just now"?ago:ago+" ago")+(checkedOk?" · passed the light-load check":"")+" · no hardware errors since.");
        }
        else if(uvSummary==null)Verdict("i","AccentLightBrush","Not set up yet. Your CPU runs at stock voltage.");
        else if(rec!=null)Verdict("i","AccentLightBrush",$"Off (stock). Your last test recommends {rec}. Turn the switch on to apply it — a 2-minute check runs first.");
        else Verdict("i","AccentLightBrush","Off (stock). The last test found no worthwhile saving, or it did not finish.");

        // Undervolt on and the CPU is still hot: say why and offer the limits that actually lower temperature.
        int? cpuNow=int.TryParse(new string(CpuT.Text.TakeWhile(char.IsDigit).ToArray()),out int tc)&&tc>0?tc:null;
        if(kept!=0&&!busy&&cpuNow is >=80||kept!=0&&!busy&&uvSummary?.For(kept) is {} at&&at.Peak>=88)
        {
            UvHeat.Visibility=Visibility.Visible;
            UvHeatTitle.Text=cpuNow is int hot&&hot>=80?$"Undervolt is on, and the CPU is at {hot} °C right now – why?":"Undervolt is on, but full-load temperature stays about the same – why?";
            UvHeat.Background=Wash("WarnBrush",0x1E);
            Attention(UvHeat,"uv-heat");
        }
        else UvHeat.Visibility=Visibility.Collapsed;

        // Readiness checks
        UvChecks.Children.Clear();
        bool ac=false;try{ac=CurveTrial.OnAc;}catch{}
        Chip(ac,"On AC power","On battery");
        Chip(armouryClear,"Armoury Crate closed","Armoury Crate helpers running · fix",open:()=>{UvArmouryExpander.IsExpanded=true;UvArmouryExpander.BringIntoView();});
        Chip(HardwareSensors.PawnIoInstalled,"PawnIO driver","PawnIO driver missing");
        bool sensors=TuneWatts.Text.EndsWith(" W");
        Chip(sensors,"Sensors working",TuneWatts.Text=="Checking…"?"Sensors: checking…":"Power sensor unavailable",TuneWatts.Text=="Checking…");
        if(CurveTrial.BlockReason() is string why)Chip(false,"",why);
        // CPU boost (Windows power plan). Off = base speed only: tests run at ~3.3 GHz and the undervolt saves little.
        if(boostOn==false&&!ThermalGuard.Active)
            Chip(false,"",S.CpuBoostOff?"CPU boost off (FusionDeck speed limit) · change":"CPU boost off in Windows power plan · turn on",
                open:S.CpuBoostOff?()=>UvHeatSpeed(this,new RoutedEventArgs()):TurnBoostOn,
                tip:S.CpuBoostOff?"Open CPU & GPU speed limits":"Another app (for example G-Helper's “CPU Boost: Disabled”) switched boost off. Click to turn it back on for plugged-in use.");
        else if(boostOn==true)Chip(true,"CPU boost on","");
        if(DateTime.UtcNow-boostReadAt>TimeSpan.FromSeconds(30)){boostReadAt=DateTime.UtcNow;_=ReadBoost();}
        // The guard turns boost off and caps the speed while it acts; tests then run at base clock or refuse to start.
        if(ThermalGuard.Active)Chip(false,"",$"Temperature guard is limiting the CPU (boost off) · release",open:async()=>{
            if(SkinDialog.Show(Window.GetWindow(this),"Give the CPU its boost and full speed back now?\n\nIf it is still at the trigger temperature the guard steps in again. The guard itself stays on.",
                "Temperature guard",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            UvLive.Text=await ThermalGuard.ReleaseNow();RefreshOverview();},tip:"Give the CPU its normal boost and speed back now. If it's still at the trigger temperature, the guard steps in again.");

        RenderLastRun();
        UvArmourySummary.Text=$"{ArmouryState.Text} · {ArmouryServiceState.Text}"+(armouryClear?"  ✓":"");
        UvChange.IsEnabled=!busy&&uvSummary!=null&&uvSummary.PassedOffsets.Any()&&CurveTrial.BlockReason()==null;
        UvRestore.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
        UvAuto.Content=uvSummary==null?"Find best offset":"Find best offset again";
        UvActivity.Visibility=busy||UvLive.Text.Length>0||UvComparison.Content!=null?Visibility.Visible:Visibility.Collapsed;
        UvExportBtn.IsEnabled=uvSummary!=null||lastTrialReport.Length>0;
    }

    static string V(double? v)=>v is double x?$"{x:0.000} V":"—";
    static string W(double? w)=>w is double x?$"{x:0.0} W":"—";
    static string T(double? t)=>t is double x?$"{x:0} °C":"—";
    static string C(double? c)=>c is double x?$"{x:0} MHz":"—";
    static string Ago(TimeSpan t)=>t.TotalMinutes<1?"just now":t.TotalHours<1?$"{t.Minutes} min":t.TotalDays<1?$"{(int)t.TotalHours} h {t.Minutes} min":$"{(int)t.TotalDays} d {t.Hours} h";

    static void Diff(TextBlock box,double? stock,double? mine,double scale,string unit,double same)
    {
        if(stock is not double s||mine is not double m){box.Text="—";box.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");return;}
        double d=(s-m)*scale;
        if(Math.Abs(d)<same){box.Text="= same";box.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");return;}
        string n=unit=="W"?$"{Math.Abs(d):0.0}":$"{Math.Abs(d):0}";
        box.Text=(d>0?"▼ ":"▲ ")+n+" "+unit;
        box.SetResourceReference(TextBlock.ForegroundProperty,d>0?"GoodBrush":"BadBrush");
    }
    static void ClockDiff(TextBlock box,double? stock,double? mine)
    {
        if(stock is not double s||mine is not double m||s<=0){box.Text="—";box.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");return;}
        double pct=100*(m-s)/s;
        box.Text=Math.Abs(pct)<1?"= same":$"{(pct>0?"▲":"▼")} {Math.Abs(pct):0.0}%";
        box.SetResourceReference(TextBlock.ForegroundProperty,Math.Abs(pct)<1?"SubTextBrush":pct>0?"GoodBrush":"BadBrush");
    }

    void Verdict(string icon,string brush,string text)
    {
        UvVerdictIcon.Text=icon;
        UvVerdictText.Text=text;
        UvVerdictIcon.SetResourceReference(TextBlock.ForegroundProperty,brush);
        UvVerdict.SetResourceReference(Border.BorderBrushProperty,brush);
        UvVerdict.Background=TryFindResource(brush) is SolidColorBrush c?new SolidColorBrush(Color.FromArgb(0x24,c.Color.R,c.Color.G,c.Color.B)):null;
    }

    bool? boostOn;
    DateTime boostReadAt=DateTime.MinValue;
    async Task ReadBoost()
    {
        try{var (_,b,_)=await CpuLimits.CurrentAsync();if(b!=boostOn){boostOn=b;RefreshOverview();}}catch{}
    }
    async void TurnBoostOn()
    {
        if(SkinDialog.Show(Window.GetWindow(this),"CPU boost is off in the active Windows power plan, so the CPU stays at its base speed (about 3.3 GHz).\n\nTurn boost back on for plugged-in use (Windows' default, “Aggressive”)? Battery use is not changed.\n\nIf G-Helper is set to “CPU Boost: Disabled”, it will switch it off again – change it there too.",
            "CPU boost",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        var now=await CpuLimits.ReadAsync("PERFBOOSTMODE");
        bool ok=now is {} v&&await CpuLimits.WriteAsync("PERFBOOSTMODE",2,v.dc);
        if(ok)await CpuLimits.ActivateAsync();
        ActivityLog.Add("CPU boost",ok?"Boost turned on for plugged-in use (was off)":"Couldn't turn boost on");
        UvLive.Text=ok?"CPU boost is on again for plugged-in use. Run “Find best offset again” to measure the undervolt at full speed.":"Windows didn't accept the change. Check Battery & Power › power plans.";
        boostReadAt=DateTime.MinValue;await ReadBoost();RefreshOverview();
    }
    /// <summary>One row of the readiness checklist: a coloured ✓ / ✗ circle, the text, and a "Fix ›" link when something can be done.</summary>
    void Chip(bool ok,string good,string bad,bool neutral=false,Action? open=null,string? tip=null)
    {
        string brush=ok?"GoodBrush":neutral?"SubTextBrush":"WarnBrush";
        var mark=new TextBlock{Text=ok?"✓":neutral?"…":"✗",FontSize=13,FontWeight=FontWeights.Bold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        mark.SetResourceReference(TextBlock.ForegroundProperty,brush);
        var circle=new Border{Width=24,Height=24,CornerRadius=new CornerRadius(12),Child=mark,Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center,Background=Wash(brush,0x30)};
        string said=ok?good:bad;
        // the old chips ended with "· fix" / "· turn on": that part becomes the link
        string link="";
        int dot=said.LastIndexOf(" · ",StringComparison.Ordinal);
        if(!ok&&open!=null&&dot>0){link=said[(dot+3)..];said=said[..dot];}
        var text=new TextBlock{Text=said,FontSize=13,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,FontWeight=ok?FontWeights.Normal:FontWeights.SemiBold};
        text.SetResourceReference(TextBlock.ForegroundProperty,ok?"TextBrush":brush);
        var row=new DockPanel{LastChildFill=true};
        DockPanel.SetDock(circle,Dock.Left);row.Children.Add(circle);
        if(!ok&&open!=null)
        {
            var fix=new TextBlock{Text=(link.Length>0?char.ToUpper(link[0])+link[1..]:"Fix")+"  ›",FontSize=12.5,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};
            fix.SetResourceReference(TextBlock.ForegroundProperty,"AccentLightBrush");
            DockPanel.SetDock(fix,Dock.Right);row.Children.Add(fix);
        }
        row.Children.Add(text);
        var chip=new Border{Child=row,CornerRadius=new CornerRadius(10),Padding=new Thickness(10,7,12,7),Margin=new Thickness(0,0,8,8),BorderThickness=new Thickness(1),MinHeight=40};
        chip.SetResourceReference(Border.BorderBrushProperty,ok?"BorderBrush":brush);
        chip.Background=ok?null:Wash(brush,0x18);
        if(!ok&&open!=null)
        {
            chip.Cursor=System.Windows.Input.Cursors.Hand;
            chip.ToolTip=tip??"Show the Armoury Crate and ASUS service controls";
            chip.MouseLeftButtonUp+=(_,_)=>open();
            System.Windows.Automation.AutomationProperties.SetName(chip,said+" – "+(link.Length>0?link:"fix"));
        }
        UvChecks.Children.Add(chip);
        if(!ok&&!neutral)Attention(chip,"uv-check:"+said);
    }

    /// <summary>Reads the System log for WHEA errors since the offset was applied, at most once a minute.</summary>
    async void CheckWhea()
    {
        if(wheaChecking||DateTime.UtcNow-wheaCheckedAt<TimeSpan.FromMinutes(1))return;
        wheaChecking=true;wheaCheckedAt=DateTime.UtcNow;
        try
        {
            var since=CurveTrial.KeptSince;
            int n=await Task.Run(()=>AutoTune.WheaErrorsSince(since));
            bool changed=n!=wheaSinceApply;
            wheaSinceApply=n;
            if(changed)RefreshOverview();
        }
        catch{}
        finally{wheaChecking=false;}
    }

    async void UvSwitchClick(object sender,RoutedEventArgs e)
    {
        int kept=CurveTrial.KeptOffset;
        UvSwitch.IsChecked=kept!=0;          // the switch only shows the real state; the action below changes it
        if(kept!=0)
        {
            if(!ConfirmCurve($"Turn the undervolt off?\n\nThe CPU goes back to stock (0) right away and offset {kept} is no longer re-applied at start."))return;
            try{await Task.Run(()=>CurveTrial.RevertKept());UvLive.Text="Undervolt off. The CPU is back at stock (0).";}
            catch(Exception ex){UvLive.Text="Revert unconfirmed: "+ex.Message+" Restart Windows to be sure.";}
            wheaSinceApply=0;
            RefreshOverview();
            return;
        }
        if(uvSummary?.Recommended is int r&&r<0)ApplyWithCheck(r);
    }

    void UvChangeClick(object sender,RoutedEventArgs e)
    {
        if(uvSummary==null)return;
        var menu=new ContextMenu{PlacementTarget=UvChange,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
        foreach(int o in uvSummary.PassedOffsets)
        {
            var p=uvSummary.For(o)!;
            string saving=p.Watts is double w&&uvSummary.Baseline.Watts is double bw?$"   ·   saves {bw-w:0.0} W":"";
            string tag=o==uvSummary.Recommended?"   (recommended)":o==CurveTrial.KeptOffset?"   (on now)":"";
            var item=new MenuItem{Header=$"Offset {o}{saving}{tag}",IsEnabled=o!=CurveTrial.KeptOffset};
            int pick=o;
            item.Click+=(_,_)=>ApplyWithCheck(pick);
            menu.Items.Add(item);
        }
        menu.IsOpen=true;
    }

    void UvExportClick(object sender,RoutedEventArgs e)
    {
        if(lastTrialReport.Length==0)
            lastTrialReport=UndervoltHistory.Load().FirstOrDefault(x=>x.Kind=="Automatic finder")?.Report??"";
        ExportTrial();
    }

    /// <summary>ASUS services were stopped or started: recheck Armoury Crate state and the readiness chips.</summary>
    void UvHeatSpeed(object sender,RoutedEventArgs e)=>PCOptimizer.Helpers.ToolSelection.For(this)?.Select("CPU & GPU speed limits");
    void UvHeatGuard(object sender,RoutedEventArgs e)=>PCOptimizer.Helpers.ToolSelection.For(this)?.Select("Temperature threshold");
    void UvHeatPower(object sender,RoutedEventArgs e)=>
        (Application.Current.MainWindow as MainWindow)?.OpenEntry("speed",new MainWindow.LaunchItem("CPU power limits","asus","\uE945","CPU power limits"));
    void AsusServicesChanged(object? sender,EventArgs e){RefreshArmoury();RefreshOverview();}
}
