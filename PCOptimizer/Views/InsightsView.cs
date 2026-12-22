using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCOptimizer.Helpers;
using PCOptimizer.Services;
using PCOptimizer.Windows;

namespace PCOptimizer.Views;

/// <summary>
/// The Insights page: notes from the rule-based Insight engine. Each note shows why it appeared (the exact readings),
/// the rule behind it, one suggested tool, "Not now" (hide for 7 days) and "Never" (switch the rule off).
/// </summary>
public class InsightsView:UserControl
{
    readonly StackPanel notes=new(),rules=new(),checks=new();
    readonly TextBlock summary=Text("",14),checkLine=Text("",12);
    readonly ProgressBar progress=new(){Height=4,Maximum=1,Margin=new Thickness(0,6,0,0),Visibility=Visibility.Collapsed};
    Button? checkNow;
    public InsightsView()
    {
        var root=new DockPanel{Margin=new Thickness(12,4,12,0)};
        var head=new DockPanel{Margin=new Thickness(0,0,0,14)};
        DockPanel.SetDock(head,Dock.Top);
        var tile=new Image{Width=64,Height=64,Margin=new Thickness(0,0,12,0),Source=GlassArt.Tile("bulb",null,"",new FontFamily("Segoe MDL2 Assets"))};
        head.Children.Add(tile);
        var titles=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        titles.Children.Add(Text("Insights",30,true));
        titles.Children.Add(Text("FusionDeck runs plain checks in the background while the PC is quiet. No AI and nothing online – every note shows the readings behind it, and nothing changes until you open the tool and confirm.",13));
        head.Children.Add(titles);
        root.Children.Add(head);
        var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var body=new StackPanel{Margin=new Thickness(0,0,8,12)};
        // summary band: "All 24 checks passed · last run 14:05" + Check now + Export
        var band=new DockPanel();
        var tools=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        checkNow=Btn("Check now",()=>_=RunNow(),true);
        tools.Children.Add(checkNow);
        tools.Children.Add(ReportExport.Button("Insights",()=>this.Content as FrameworkElement));
        DockPanel.SetDock(tools,Dock.Right);band.Children.Add(tools);
        var lines=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        summary.FontWeight=FontWeights.SemiBold;
        lines.Children.Add(summary);lines.Children.Add(checkLine);lines.Children.Add(progress);
        band.Children.Add(lines);
        body.Children.Add(Card(band,14));
        body.Children.Add(notes);
        var checksBox=new StackPanel();
        checksBox.Children.Add(Text("Checks",18,true));
        checksBox.Children.Add(Text("Every check, when it last ran and what it found. Switch off any you don't want. Checks only read this PC; heavier ones run every 1–6 hours and wait while the PC is busy.",12));
        checksBox.Children.Add(checks);
        body.Children.Add(Card(checksBox));
        var rulesBox=new StackPanel();
        rulesBox.Children.Add(Text("Automatic fixes",18,true));
        rulesBox.Children.Add(rules);
        body.Children.Add(Card(rulesBox));
        scroll.Content=body;root.Children.Add(scroll);
        Content=root;
        void Changed()=>Dispatcher.BeginInvoke(Refresh);
        void Status()=>Dispatcher.BeginInvoke(RefreshChecks);
        Loaded+=(_,_)=>{InsightEngine.Changed+=Changed;InsightWatch.StatusChanged+=Status;Refresh();};
        Unloaded+=(_,_)=>{InsightEngine.Changed-=Changed;InsightWatch.StatusChanged-=Status;};
    }

    internal static TextBlock Text(string value,double size=14,bool bold=false)
    {
        var t=new TextBlock{Text=value,FontSize=size,TextWrapping=TextWrapping.Wrap,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal};
        t.SetResourceReference(ForegroundProperty,bold?"TextBrush":"SubTextBrush");return t;
    }
    internal static Border Card(UIElement child,double padding=18)
    {
        var box=new Border{Child=child,BorderThickness=new Thickness(1),Margin=new Thickness(0,0,0,12),Padding=new Thickness(padding)};
        box.SetResourceReference(Border.BackgroundProperty,"CardBrush");box.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        box.SetResourceReference(Border.CornerRadiusProperty,"CardRadius");return box;
    }
    static Button Btn(string text,Action click,bool main=false)
    {
        var b=new Button{Content=text,Margin=new Thickness(0,0,8,0),Padding=new Thickness(14,7,14,7)};
        if(main)b.SetResourceReference(StyleProperty,"Primary");
        b.Click+=(_,_)=>click();return b;
    }
    internal static Image Picture(string name,double size)=>new(){Width=size,Height=size,Source=GlassArt.Tile(name,null,"",new FontFamily("Segoe MDL2 Assets")),VerticalAlignment=VerticalAlignment.Top};

    void Refresh()
    {
        var list=InsightEngine.Current();
        notes.Children.Clear();
        foreach(var item in list)notes.Children.Add(Note(item));
        (Window.GetWindow(this) as MainWindow)?.ShowInsightCount(list.Count);
        RefreshChecks();
        rules.Children.Clear();
        var wake=new CheckBox{IsChecked=AppSettings.Current.FanWakeCheck,Margin=new Thickness(0,10,0,0)};
        var wakeLabel=new StackPanel();wakeLabel.Children.Add(Text("Fan wake-up check",14,true));
        wakeLabel.Children.Add(Text("One minute after the PC wakes: if the CPU fan reads 0 RPM while the processor is at 65 °C or more, re-apply your own fan mode once. Off until you turn it on.",12));
        wake.Content=wakeLabel;
        wake.Click+=(_,_)=>{
            if(wake.IsChecked==true&&!AskFanWake(this)){wake.IsChecked=false;return;}
            if(wake.IsChecked!=true){AppSettings.Current.FanWakeCheck=false;AppSettings.Current.Save();ActivityLog.Add("Fans","Fan wake-up check turned off");}
            InsightEngine.Refresh();
        };
        if(AsusAcpi.Instance!=null)rules.Children.Add(wake);
        else rules.Children.Add(Text("None on this PC – the fan wake-up check needs a readable fan.",12));
    }

    async Task RunNow()
    {
        if(checkNow!=null)checkNow.IsEnabled=false;
        try{await InsightWatch.CheckNow();}
        finally{if(checkNow!=null)checkNow.IsEnabled=true;Refresh();}
    }

    /// <summary>The summary band and the Checks list (name, last checked, result pill, on/off switch).</summary>
    void RefreshChecks()
    {
        var found=InsightEngine.Current().Count;
        var c=InsightWatch.Counts();
        string when=c.Last is {} t?(t.Date==DateTime.Today?$"last run {t:HH:mm}":$"last run {t:d MMM HH:mm}"):"not run yet";
        summary.Text=InsightWatch.Running?$"Checking… {InsightWatch.Progress.Done} of {InsightWatch.Progress.Total}"
            :c.Ran==0?"First checks start a minute or two after FusionDeck opens."
            :found==0&&c.Found>found?$"Nothing new · {c.Found-found} finding{(c.Found-found==1?"":"s")} hidden (Not now) · {when}"
            :found==0&&c.Failed==0?$"All {c.Ran} checks passed · {when}"
            :found==0?$"Nothing found in {c.Ran-c.Failed} checks · {c.Failed} couldn't run · {when}"
            :$"{found} thing{(found==1?"":"s")} to look at · {c.Ran} checks ran · {when}";
        summary.SetResourceReference(TextBlock.ForegroundProperty,found==0&&c.Found==0&&c.Failed==0&&c.Ran>0&&!InsightWatch.Running?"GoodBrush":"TextBrush");
        checkLine.Text=InsightWatch.Waiting is {} w&&!InsightWatch.Running?$"Scheduled checks are waiting: {w}. \"Check now\" runs them anyway.":
            $"{c.On} checks on · they run by themselves while the PC is quiet";
        progress.Visibility=InsightWatch.Running?Visibility.Visible:Visibility.Collapsed;
        progress.Value=InsightWatch.Progress.Total>0?(double)InsightWatch.Progress.Done/InsightWatch.Progress.Total:0;
        if(checkNow!=null)checkNow.IsEnabled=!InsightWatch.Running;

        checks.Children.Clear();
        foreach(var st in InsightWatch.Status.OrderBy(x=>x.State switch{InsightWatch.CheckState.Found=>0,InsightWatch.CheckState.Failed=>1,InsightWatch.CheckState.Ok=>2,InsightWatch.CheckState.Waiting=>3,_=>4}))
        {
            var row=new DockPanel{Margin=new Thickness(0,10,0,0)};
            var box=new CheckBox{IsChecked=st.State!=InsightWatch.CheckState.Off,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,2,8,0),ToolTip="Switch this check on or off"};
            var id=st.Id;
            box.Click+=(_,_)=>InsightEngine.SetOn(id,box.IsChecked==true);
            DockPanel.SetDock(box,Dock.Left);row.Children.Add(box);
            var (text,tone)=st.State switch{
                InsightWatch.CheckState.Ok=>("OK",ListUi.Tone.Good),
                InsightWatch.CheckState.Found=>("Found",ListUi.Tone.Warn),
                InsightWatch.CheckState.Failed=>("Couldn't check",ListUi.Tone.Neutral),
                InsightWatch.CheckState.Off=>("Off",ListUi.Tone.Neutral),
                _=>("Waiting",ListUi.Tone.Neutral)};
            var pill=ListUi.Pill(text,tone);pill.VerticalAlignment=VerticalAlignment.Top;pill.Margin=new Thickness(10,0,0,0);
            if(st.Reason!=null)pill.ToolTip=st.Reason;
            DockPanel.SetDock(pill,Dock.Right);row.Children.Add(pill);
            var col=new StackPanel();
            var name=Text(st.Name,14,true);name.ToolTip=st.Explain;
            col.Children.Add(name);
            string every=st.EveryMinutes>=60?$"every {st.EveryMinutes/60} h":$"every {st.EveryMinutes} min";
            string last=st.CheckedAt is {} at?(at.Date==DateTime.Today?$"checked {at:HH:mm}":$"checked {at:d MMM HH:mm}"):"not checked yet";
            col.Children.Add(Text($"{last} · {every}"+(st.State==InsightWatch.CheckState.Failed?" · "+st.Reason:"")+(InsightEngine.Snoozed(st.Id)?" · hidden for now (Not now)":""),12));
            col.Children.Add(Text(st.Explain,11.5));
            row.Children.Add(col);
            checks.Children.Add(row);
        }
    }

    Border Note(Insight item)
    {
        var grid=new DockPanel();
        var pic=Picture(item.Picture,56);pic.Margin=new Thickness(0,0,14,0);
        DockPanel.SetDock(pic,Dock.Left);grid.Children.Add(pic);
        var col=new StackPanel();
        var titleRow=new WrapPanel();
        var titleText=Text(item.Title,17,true);titleText.Margin=new Thickness(0,0,10,0);titleRow.Children.Add(titleText);
        var level=ListUi.Pill(item.LevelText,item.Level==InsightLevel.Important?ListUi.Tone.Bad:item.Level==InsightLevel.Worth?ListUi.Tone.Warn:ListUi.Tone.Accent);
        level.VerticalAlignment=VerticalAlignment.Center;titleRow.Children.Add(level);
        col.Children.Add(titleRow);
        var detail=Text(item.Detail,13);detail.Margin=new Thickness(0,4,0,8);col.Children.Add(detail);
        var why=new StackPanel{Visibility=Visibility.Visible,Margin=new Thickness(0,0,0,10)};
        var whyBox=new Border{Padding=new Thickness(12,8,12,8),CornerRadius=new CornerRadius(10),Child=why};
        whyBox.SetResourceReference(Border.BackgroundProperty,"InputBrush");
        why.Children.Add(Text("What FusionDeck saw",12,true));
        foreach(var line in item.Evidence){var t=Text(line,12);t.FontFamily=new FontFamily("Consolas");t.Margin=new Thickness(0,3,0,0);why.Children.Add(t);}
        var rule=InsightEngine.Rules.FirstOrDefault(r=>r.Id==item.Rule);
        if(rule!=null){var r=Text("Rule: "+rule.Explain,12);r.Margin=new Thickness(0,8,0,0);why.Children.Add(r);}
        // the readings show straight away (that is the point of a note); "Hide why" folds them
        col.Children.Add(whyBox);
        var buttons=new WrapPanel();
        buttons.Children.Add(Btn(item.ActionLabel,()=>Act(item,this),true));
        Button? whyButton=null;
        whyButton=Btn("Hide why",()=>{
            bool show=whyBox.Visibility!=Visibility.Visible;
            whyBox.Visibility=why.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            whyButton!.Content=show?"Hide why":"Why?";
        });
        buttons.Children.Add(whyButton);
        buttons.Children.Add(Btn("Not now",()=>InsightEngine.NotNow(item.Rule)));
        buttons.Children.Add(Btn("Never",()=>{
            if(Ask(this,$"Switch off the rule \"{rule?.Name??item.Title}\"? You can switch it on again in Checks on this page."))InsightEngine.Never(item.Rule);
        }));
        col.Children.Add(buttons);
        grid.Children.Add(col);
        var card=Card(grid);
        card.BorderThickness=new Thickness(3,1,1,1);
        try{card.BorderBrush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(item.Hue));}catch{}
        return card;
    }

    static bool Ask(FrameworkElement owner,string message)=>
        SkinDialog.Show(Window.GetWindow(owner),message,"FusionDeck",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;

    static bool AskFanWake(FrameworkElement owner)
    {
        if(!Ask(owner,"Turn on the fan wake-up check?\n\nOne minute after the PC wakes from sleep, FusionDeck reads the CPU fan once. If it reads 0 RPM while the processor is at 65 °C or more, FusionDeck re-applies your own saved fan settings – the fan mode, plus your fan curves and power limits if you set them (the same as pressing the mode again). It does nothing if you never chose a fan mode. It never turns off the temperature guard and never sets a mode you didn't choose.\n\nYou can turn it off any time in Insights › Automatic fixes."))return false;
        AppSettings.Current.FanWakeCheck=true;AppSettings.Current.Save();
        ActivityLog.Add("Fans","Fan wake-up check turned on");
        return true;
    }

    /// <summary>The note's one action: opens the suggested tool (the tool itself asks before it changes anything).</summary>
    internal static void Act(Insight item,FrameworkElement owner)
    {
        if(item.Rule=="fanwake"&&!AppSettings.Current.FanWakeCheck)
        {
            if(AskFanWake(owner))InsightEngine.Refresh();
            return;
        }
        if(item.Tool.StartsWith("uri:"))
        {
            // a Windows settings page (Windows Security, Windows Update): opening it changes nothing
            var uri=item.Tool[4..];
            if(uri.StartsWith("windowsdefender:")||uri.StartsWith("ms-settings:"))
                try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri){UseShellExecute=true});}catch{}
            return;
        }
        if(Window.GetWindow(owner) is not MainWindow shell)return;
        shell.OpenTool(item.Group,item.Tool);
    }
}
