using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer;

/// <summary>
/// The parts of the approved layout that sit around every page: the "Home › Section › Tool" trail, the status
/// bar along the bottom and the "Right now / Good to know" column beside tool pages. All readings are taken off
/// the UI thread every few seconds, only while the window is visible.
/// </summary>
public partial class MainWindow
{
    readonly StackPanel crumbs=new(){Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(14,0,0,0)};
    readonly Border statusBar=new(){Padding=new Thickness(4,8,4,2),BorderThickness=new Thickness(0,1,0,0),Margin=new Thickness(0,8,12,0)};
    readonly StackPanel statusLeft=new(){Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,ClipToBounds=true};
    readonly TextBlock statusView=new(){FontSize=12.5,VerticalAlignment=VerticalAlignment.Center};
    readonly Border aside=new(){Width=260,Margin=new Thickness(16,0,12,0),Visibility=Visibility.Collapsed};
    readonly StackPanel nowRows=new();
    readonly StackPanel tipRows=new();
    readonly DispatcherTimer shellClock=new(){Interval=TimeSpan.FromSeconds(3)};
    readonly HashSet<Controls.PageHeader> followed=new();
    bool reading;

    void SetupShell()
    {
        // trail next to the back button
        DockPanel.SetDock(crumbs,Dock.Left);
        PageToolbar.Children.Add(crumbs);

        // status bar (docked before the page so the page keeps the remaining space)
        statusBar.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        var bar=new DockPanel{LastChildFill=true};
        statusView.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
        DockPanel.SetDock(statusView,Dock.Right);
        bar.Children.Add(statusView);
        bar.Children.Add(statusLeft);
        statusBar.Child=bar;
        DockPanel.SetDock(statusBar,Dock.Bottom);
        Workspace.Children.Insert(Workspace.Children.IndexOf(PageHost),statusBar);

        // side column
        var column=new StackPanel();
        column.Children.Add(Card("\uE9D9","Right now",nowRows));
        var tips=Card("\uE946","Good to know",tipRows);
        tips.Margin=new Thickness(0,14,0,0);
        column.Children.Add(tips);
        aside.Child=new ScrollViewer{Content=column,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        DockPanel.SetDock(aside,Dock.Right);
        Workspace.Children.Insert(Workspace.Children.IndexOf(PageHost),aside);
        Workspace.SizeChanged+=(_,_)=>PlaceAside();

        // view mode picker in the status bar ("Everyday view ⌄")
        statusView.Cursor=Cursors.Hand;
        statusView.ToolTip="Choose the view: Everyday, Gaming or Expert";
        statusView.MouseLeftButtonUp+=(_,_)=>{
            var menu=new ContextMenu{PlacementTarget=statusView,Placement=System.Windows.Controls.Primitives.PlacementMode.Top};
            foreach(RadioButton choice in DashboardModes.Children)
            {
                var radio=choice;
                var item=new MenuItem{Header=radio.Content,IsCheckable=true,IsChecked=(string)radio.Tag==AppSettings.Current.Dashboard};
                item.Click+=(_,_)=>{radio.IsChecked=true;ModeClick(radio,new RoutedEventArgs());statusView.Text=$"{AppSettings.Current.Dashboard} view  \u2304";};
                menu.Items.Add(item);
            }
            menu.IsOpen=true;
        };
        // back without a back button
        PreviewMouseUp+=(_,e)=>{if(e.ChangedButton==MouseButton.XButton1){GoBack(this,new RoutedEventArgs());e.Handled=true;}};
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.System&&e.SystemKey==Key.Left&&Keyboard.Modifiers==ModifierKeys.Alt){GoBack(this,new RoutedEventArgs());e.Handled=true;}};

        shellClock.Tick+=async (_,_)=>await ReadNow();
        Loaded+=async (_,_)=>{shellClock.Start();await ReadNow();};
        Closed+=(_,_)=>shellClock.Stop();
    }

    static Border Card(string glyph,string title,Panel body)
    {
        var card=new Border{Padding=new Thickness(16,14,16,12),BorderThickness=new Thickness(1)};
        card.SetResourceReference(Border.BackgroundProperty,"CardBrush");
        card.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        card.SetResourceReference(Border.CornerRadiusProperty,"CardRadius");
        var head=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,8)};
        var g=new TextBlock{Text=glyph,FontSize=15,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)};
        g.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont");
        g.SetResourceReference(TextBlock.ForegroundProperty,"AccentLightBrush");
        head.Children.Add(g);
        head.Children.Add(new TextBlock{Text=title,FontSize=16,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
        var stack=new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(body);
        card.Child=stack;
        return card;
    }

    /// <summary>Called after every page switch.</summary>
    void ShellAfterShow(string tag,object page)
    {
        BuildCrumbs(tag);

        // side column follows the tool on screen (and tools switched inside the page)
        if(page is FrameworkElement fe&&fe.FindName("ToolPageHeading") is Controls.PageHeader heading)
        {
            if(followed.Add(heading))heading.TitleChanged+=(_,title)=>{if(PageHost.Content==fe)ShowTips(title);};
            ShowTips(heading.Title);
        }
        else ShowTips(currentTool?.Label??PageTitle(tag));
        asideWanted=!(tag is "dashboard" or "insights" or "settings" or "studio"||Sections.ContainsKey(tag));
        PlaceAside();
        statusView.Text=$"{AppSettings.Current.Dashboard} view  \u2304";
        if(DashboardModes.Parent is UIElement tabs)tabs.Visibility=tag=="dashboard"?Visibility.Visible:Visibility.Collapsed;
    }
    bool asideWanted;

    /// <summary>Home › Section › Tool. Called again after a tool opens, once its own section is known.</summary>
    void BuildCrumbs(string tag)
    {
        crumbs.Children.Clear();
        if(tag=="dashboard")return;
        Crumb("Home",()=>Navigate("dashboard"),false);
        var section=parent;
        if(Sections.ContainsKey(section)&&tag!=section)Crumb(Sections[section].Title,()=>Navigate(section),false);
        Crumb(currentTool?.Label??PageTitle(tag),null,true);
    }

    void Crumb(string text,Action? go,bool last)
    {
        if(crumbs.Children.Count>0)
        {
            var sep=new TextBlock{Text="\u203A",Margin=new Thickness(8,0,8,0),VerticalAlignment=VerticalAlignment.Center,FontSize=15};
            sep.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
            crumbs.Children.Add(sep);
        }
        var t=new TextBlock{Text=text,FontSize=14,VerticalAlignment=VerticalAlignment.Center,FontWeight=last?FontWeights.SemiBold:FontWeights.Normal};
        t.SetResourceReference(TextBlock.ForegroundProperty,last?"TextBrush":"SubTextBrush");
        if(go!=null)
        {
            t.Cursor=Cursors.Hand;
            t.MouseLeftButtonUp+=(_,e)=>{e.Handled=true;go();};
            t.MouseEnter+=(_,_)=>t.TextDecorations=TextDecorations.Underline;
            t.MouseLeave+=(_,_)=>t.TextDecorations=null;
        }
        crumbs.Children.Add(t);
    }

    void PlaceAside()
    {
        bool show=asideWanted&&Workspace.ActualWidth>=940&&SkinService.Current.Nav is SkinService.NavKind.Sidebar or SkinService.NavKind.Text;
        aside.Visibility=show?Visibility.Visible:Visibility.Collapsed;
    }

    void ShowTips(string? title)
    {
        tipRows.Children.Clear();
        var tips=ToolText.For(title)?.Tips??[];
        if(tips.Length==0)tips=["Every change FusionDeck makes asks you first, and can be undone with Reset to defaults where shown."];
        foreach(var tip in tips)
        {
            var row=new DockPanel{Margin=new Thickness(0,4,0,6)};
            var dot=new TextBlock{Text="\uE946",FontSize=13,Margin=new Thickness(0,2,10,0),VerticalAlignment=VerticalAlignment.Top};
            dot.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont");
            dot.SetResourceReference(TextBlock.ForegroundProperty,"WarnBrush");
            DockPanel.SetDock(dot,Dock.Left);
            row.Children.Add(dot);
            var t=new TextBlock{Text=tip,TextWrapping=TextWrapping.Wrap,FontSize=13};
            t.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
            row.Children.Add(t);
            tipRows.Children.Add(row);
        }
    }

    record Reading(double? Temp,int? Rpm,int Mode,bool Remembered,bool? Ac,int? Charge);

    async Task ReadNow()
    {
        if(reading||!IsVisible||WindowState==WindowState.Minimized)return;
        reading=true;
        try
        {
            var r=await Task.Run(()=>{
                double? temp=null;int? rpm=null;int mode=-1;bool remembered=false;bool? ac=null;int? charge=null;
                try{temp=TemperatureService.ReadCelsius();}catch{}
                try{var a=AsusAcpi.Instance;if(a!=null){rpm=a.FanRpm(AsusAcpi.CpuFan);(mode,remembered)=a.EffectiveMode();}}catch{}
                try{
                    var ps=System.Windows.Forms.SystemInformation.PowerStatus;
                    if(ps.BatteryChargeStatus!=System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)
                    {
                        ac=ps.PowerLineStatus==System.Windows.Forms.PowerLineStatus.Online;
                        if(ps.BatteryLifePercent is >=0 and <=1)charge=(int)Math.Round(ps.BatteryLifePercent*100);
                    }
                }catch{}
                return new Reading(temp,rpm,mode,remembered,ac,charge);
            });
            ShowReading(r);
        }
        catch{}
        finally{reading=false;}
    }

    bool wasHot;
    void ShowReading(Reading r)
    {
        string temp=r.Temp is >0 ? $"{r.Temp:0} \u00b0C" : "no reading";
        string fan=r.Rpm is {} rpm ? $"{rpm:N0} RPM" : "no reading";
        string mode=r.Mode>=0?AsusAcpi.ModeName(r.Mode):"";
        string power=r.Ac switch{true=>"Plugged in",false=>"On battery",_=>"Mains power"};
        if(r.Charge is {} c&&r.Ac!=null)power+=$" \u00b7 {c} %";
        // colours come from the skin (GoodBrush, WarnBrush, BadBrush), so they stay readable on light skins too
        string? heat=r.Temp switch{>=90=>"BadBrush",>=80=>"WarnBrush",_=>null};
        bool guard=AppSettings.Current.ThermalGuardEnabled,sensed=r.Temp is >0;

        nowRows.Children.Clear();
        var tempRow=NowRow("CPU temperature",temp,heat);
        if(r.Rpm!=null)NowRow("Fan",fan,null);
        if(mode.Length>0)NowRow("Fan mode",mode+(r.Remembered?" \u00b7 set by FusionDeck":""),null);
        NowRow("Power",power,r.Ac==true?"GoodBrush":r.Charge is <20?"WarnBrush":null);
        NowRow("Temperature guard",!guard?"\u25CB Off":sensed?"\u25CF On":"\u25CF On \u00b7 no reading",guard&&sensed?"GoodBrush":guard?"WarnBrush":null);
        // a short glow when the CPU has just become hot: something worth a look (only on the change, never every tick)
        bool hot=heat!=null;
        if(hot&&!wasHot&&aside.IsVisible)Motion.Attention(tempRow);
        wasHot=hot;

        statusLeft.Children.Clear();
        Status(guard&&sensed?"\uE73E":"\uE83D","Temperature guard",!guard?"off":sensed?"on":"on \u00b7 no reading",guard&&sensed?"GoodBrush":guard?"WarnBrush":null);
        var scanned=JunkReport.Completed;
        Status("\uE823","Last scan",scanned==default?"not yet":scanned.Date==DateTime.Today?$"today {scanned:t}":$"{scanned:d MMM}",null);
        Status("\uE7A3","CPU",temp,heat);
        if(r.Rpm!=null)Status("\uE9CA","Fan",fan+(mode.Length>0?" \u00b7 "+mode:""),null);
        Status(r.Ac==false?"\uE859":"\uE83E","Power",power,r.Ac==true?"GoodBrush":null);
    }

    /// <summary>One "Right now" row: small grey label on the left, the reading in bold (and a step larger) on the right.</summary>
    FrameworkElement NowRow(string label,string value,string? tone)
    {
        var row=new DockPanel{Margin=new Thickness(0,6,0,6)};
        var v=new TextBlock{Text=value,FontWeight=FontWeights.SemiBold,FontSize=15,TextAlignment=TextAlignment.Right,VerticalAlignment=VerticalAlignment.Center};
        v.SetResourceReference(TextBlock.ForegroundProperty,tone??"TextBrush");
        DockPanel.SetDock(v,Dock.Right);
        row.Children.Add(v);
        var l=new TextBlock{Text=label,FontSize=12.5,Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
        l.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
        row.Children.Add(l);
        nowRows.Children.Add(row);
        var line=new Border{Height=1,Opacity=.6};
        line.SetResourceReference(Border.BackgroundProperty,"BorderBrush");
        nowRows.Children.Add(line);
        return row;
    }

    /// <summary>One status-bar item: icon, grey label, then the value in bold (coloured by state when it has one).</summary>
    void Status(string glyph,string label,string value,string? tone)
    {
        var item=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,2,22,2)};
        var g=new TextBlock{Text=glyph,FontSize=12.5,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)};
        g.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont");
        g.SetResourceReference(TextBlock.ForegroundProperty,tone??"SubTextBrush");
        var l=new TextBlock{Text=label+"  ",FontSize=12,VerticalAlignment=VerticalAlignment.Center};
        l.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
        var t=new TextBlock{Text=value,FontSize=12.5,VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.SemiBold};
        t.SetResourceReference(TextBlock.ForegroundProperty,tone??"TextBrush");
        item.Children.Add(g);item.Children.Add(l);item.Children.Add(t);
        statusLeft.Children.Add(item);
    }
}
