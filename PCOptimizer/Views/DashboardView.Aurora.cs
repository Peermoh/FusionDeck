using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Data;
using System.Windows.Shapes;
using PCOptimizer.Controls;
using PCOptimizer.Services;
using PCOptimizer.Helpers;
using PCOptimizer.Windows;

namespace PCOptimizer.Views;
public partial class DashboardView
{
    readonly StackPanel recentPanel=new();
    readonly StackPanel surface=new(){Margin=new Thickness(0,0,7,8)};
    readonly UniformGrid metrics=new(),lower=new(){Columns=2},shortcuts=new(){Columns=3};
    readonly Grid hero=new();
    readonly TextBlock fpsValue=Text("—",26,true),fanValue=Text("—",26,true);
    readonly TextBlock sessionName=Text("Ready to play",19,true),sessionStats=Text("",13);
    readonly StackPanel gamePanel=new();
    readonly DockPanel healthPanel=new();
    readonly TextBlock dashboardTitle=Text("System overview",28,true);
    readonly Button watchFps=new(){Content="Start live FPS",Margin=new Thickness(0,8,6,0)};
    bool ownsFps,readingFan;
    int? lastGame;
    string Mode=>AppSettings.Current.Dashboard;
    static string[] Defaults(string mode)=>mode switch{
        "Gaming"=>["Frame rate","GPU load","Temperature","CPU load"],
        "Expert"=>["CPU load","Memory","GPU load","Temperature","CPU fan","Storage used"],
        _=>["CPU load","Memory","Storage used","Temperature"]
    };
    internal static (string Label,string Target)[] Links(string mode)=>mode switch{
        "Gaming"=>[("FPS counter","Game FPS counter"),("Sessions","Session reports"),("Game history","Game history"),("App focus","App focus")],
        "Expert"=>[("Timeline","Performance timeline"),("Traffic","Live app traffic"),("Crashes","Crash detective"),("Self-test","Self-test")],
        _=>[("Power plans","Power plan"),("Startup apps","Startup apps"),("Battery","Battery history"),("Large files","Large files")]
    };
    void LoadLinks(){
        jumpStrip.Children.Clear();
        foreach(var (label,target) in Links(Mode)){
            if(FeatureIndex.ByTitle(target) is not {} item)continue;
            var link=ActionButton(label,item.Glyph,()=>Jump.To(item));
            link.Height=42;link.ToolTip=target;link.Margin=new Thickness(0,0,10,12);jumpStrip.Children.Add(link);
        }
    }
    void StopLiveFps(){
        if(ownsFps){ownsFps=false;FpsMonitor.Release();}
        watchFps.Content="Start live FPS";
    }
    void ToggleLiveFps(){
        if(ownsFps)StopLiveFps();
        else{
            FpsMonitor.Acquire();ownsFps=true;
            if(FpsMonitor.Problem is {} error){StopLiveFps();sessionStats.Text=error;sessionName.Text="Counter unavailable";return;}
            watchFps.Content="Stop live FPS";
        }
        UpdateGame(FpsMonitor.Current);
    }
    internal void UpdateGame(FpsSample? sample){
        if(lastGame!=sample?.ProcessId)graphs["Frame rate"].Clear();
        lastGame=sample?.ProcessId;
        graphs["Frame rate"].Push(sample?.Fps);
        fpsValue.Text=sample==null?"—":$"{sample.Fps:0} FPS";
        sessionName.Text=sample?.Game??(ownsFps?"Waiting for a game":"Ready to play");
        sessionStats.Text=sample!=null?$"{sample.FrameMs:0.0} ms per frame   ·   {sample.Low1:0} FPS 1% low   ·   {sample.Avg:0} FPS average":
            ownsFps?"Bring a supported game to the foreground. Monitoring ends when you leave this dashboard.":
            FpsMonitor.Problem??"Start a live counter or open a saved session. Switching dashboards leaves power and cooling unchanged.";
    }
    internal void ShowDashboard(){SwitchHome(true);ChangeLevel();ModernScroll.ScrollToTop();}

    readonly UniformGrid jumpStrip=new(){Columns=4};
    readonly StackPanel suggestions=new(),activity=new();

    readonly List<Button> profileButtons=new();
    readonly TextBlock profileHint=Text("",12),profileStatus=Text("",12,true);
    readonly LightWave profileWave=new(){Height=42,Margin=new Thickness(-12,0,-12,0)};
    readonly WrapPanel extras=new();
    readonly StackPanel advancedBand=new();
    bool firmwareProfiles,profileBusy;
    int profileGeneration;
    internal static string ModeLabel(int index,bool firmware)=>index switch{
        -1=>"Games ↗",_ when firmware=>AsusAcpi.ModeName(index),2=>"Efficiency",1=>"Performance",_=>"Balanced"};
    static string WindowsTarget(int index)=>PerformanceService.PowerModes[index==2?0:index==1?2:1].Name;
    readonly TextBlock profileName=Text("Checking profile",20,true),subhead=Text("",13),gpuValue=Text("--",26,true);
    readonly Ellipse ring=new(){Width=128,Height=128,StrokeThickness=10,StrokeDashCap=PenLineCap.Round,StrokeDashArray=[0,1000],RenderTransformOrigin=new Point(.5,.5),RenderTransform=new RotateTransform(-90)};
    readonly Dictionary<string,ActivityTrace> graphs=new();
    readonly Dictionary<string,Border> widgets=new();

    MainWindow? Shell=>Window.GetWindow(this) as MainWindow;
    static TextBlock Text(string value,double size=14,bool bold=false)
    {
        var t=new TextBlock{Text=value,FontSize=size,TextWrapping=TextWrapping.Wrap,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center};
        t.SetResourceReference(ForegroundProperty,bold?"TextBrush":"SubTextBrush");return t;
    }
    static Button ActionButton(string text,string icon,Action action,bool main=false)
    {
        var b=new Button{Content=text,FontSize=13,Margin=new Thickness(0,3,5,3),Padding=new Thickness(11,8,11,8)};
        if(main)b.SetResourceReference(StyleProperty,"Primary");Icon.SetGlyph(b,icon);b.Click+=(_,_)=>action();return b;
    }
    static Border Surface(UIElement child,double padding=16)
    {
        var box=new Border{Child=child,BorderThickness=new Thickness(1),Margin=new Thickness(0,0,12,12),Padding=new Thickness(padding)};
        box.SetResourceReference(Border.BackgroundProperty,"CardBrush");box.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        box.SetResourceReference(Border.CornerRadiusProperty,"CardRadius");return box;
    }
    static DockPanel Head(string text,UIElement action,int size=17,TextBlock? heading=null)
    {
        var row=new DockPanel{Margin=new Thickness(0,0,0,10)};
        var marker=Text(text switch{"System overview"=>"\uE80F","Live performance"=>"\uE9D9","Quick actions"=>"\uE945",_=>"\uE946"},size);
        marker.SetResourceReference(FontFamilyProperty,"IconFont");marker.SetResourceReference(ForegroundProperty,"AccentLightBrush");
        marker.Margin=new Thickness(0,0,10,0);row.Children.Add(marker);
        DockPanel.SetDock(action,Dock.Right);row.Children.Add(action);row.Children.Add(heading??Text(text,size,true));return row;
    }
    static TextBlock Mirror(TextBlock from,int size=13,bool bold=false)
    {
        var t=Text("",size,bold);t.SetBinding(TextBlock.TextProperty,new Binding("Text"){Source=from});return t;
    }
    void BuildSurface()
    {
        HomeSlot.Content=surface;
        var intro=Head("System overview",ActionButton("Diagnose PC","\uE9D9",()=>OpenInsight(0),true),28,dashboardTitle);
        surface.Children.Add(intro);
        subhead.Margin=new Thickness(0,-9,0,17);surface.Children.Add(subhead);
        surface.Children.Add(noticed);
        hero.ColumnDefinitions.Add(new(){Width=new GridLength(1.25,GridUnitType.Star)});hero.ColumnDefinitions.Add(new());
        hero.RowDefinitions.Add(new(){Height=GridLength.Auto});hero.RowDefinitions.Add(new(){Height=GridLength.Auto});
        var summary=healthPanel;
        var circle=new Grid{Width=140,Height=144,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,14,0)};
        var track=new Ellipse{Width=128,Height=128,StrokeThickness=10};
        track.SetResourceReference(Shape.StrokeProperty,"BorderBrush");circle.Children.Add(track);
        ring.SetResourceReference(Shape.StrokeProperty,"MeterBrush");
        var labels=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
        var score=Mirror(ScoreText,39,true);score.HorizontalAlignment=HorizontalAlignment.Center;labels.Children.Add(score);
        labels.Children.Add(Text("OUT OF 100",10));circle.Children.Add(ring);circle.Children.Add(labels);summary.Children.Add(circle);
        var desc=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        desc.Children.Add(Text("SYSTEM HEALTH",11));var title=Mirror(HeroTitle,19,true);title.Margin=new Thickness(0,6,0,7);desc.Children.Add(title);
        desc.Children.Add(Mirror(ReportLine));
        var buttons=new WrapPanel{Margin=new Thickness(0,10,0,0)};
        var scan=ActionButton("Smart scan","\uE721",()=>Scan_Click(this,new()),true);
        scan.SetBinding(IsEnabledProperty,new Binding("IsEnabled"){Source=ScanBtn});buttons.Children.Add(scan);
        buttons.Children.Add(ActionButton("Review","\uE8A5",ShowReport));
        desc.Children.Add(buttons);summary.Children.Add(desc);
        var lead=new Grid();lead.Children.Add(summary);
        gamePanel.VerticalAlignment=VerticalAlignment.Center;
        var gameTitle=Text("GAME SESSION",12,true);gameTitle.SetResourceReference(ForegroundProperty,"AccentLightBrush");
        gamePanel.Children.Add(gameTitle);gamePanel.Children.Add(sessionName);gamePanel.Children.Add(sessionStats);
        var commands=new WrapPanel();watchFps.SetResourceReference(StyleProperty,"Primary");
        watchFps.Click+=(_,_)=>ToggleLiveFps();commands.Children.Add(watchFps);
        var games=ActionButton("Game profiles","\uE7FC",()=>Shell?.Navigate("kitgame"));games.Margin=new Thickness(0,8,0,0);commands.Children.Add(games);
        gamePanel.Children.Add(commands);lead.Children.Add(gamePanel);hero.Children.Add(Surface(lead));
        var panel=new StackPanel();
        panel.Children.Add(Text("POWER PROFILE",11));profileName.Margin=new Thickness(0,4,0,0);panel.Children.Add(profileName);
        panel.Children.Add(profileHint);panel.Children.Add(profileWave);
        profileStatus.Margin=new Thickness(0,5,0,0);
        var modeGrid=new UniformGrid{Columns=4};
        foreach(var (name,glyph,mode) in new[]{("Silent","\uE708",2),("Balanced","\uEC4A",0),("Turbo","\uE945",1),("Gaming","\uE7FC",-1)})
        {
            var b=ActionButton(name,"",()=>{if(mode<0)Shell?.Navigate("kitgame");else SelectMode(mode);});
            var content=new StackPanel();var symbol=Text(glyph,17,true);symbol.SetResourceReference(FontFamilyProperty,"IconFont");
            symbol.HorizontalAlignment=HorizontalAlignment.Center;symbol.Margin=new Thickness(0,0,0,4);content.Children.Add(symbol);
            var caption=Text(name,11,true);caption.HorizontalAlignment=HorizontalAlignment.Center;content.Children.Add(caption);
            b.IsEnabled=mode<0;b.Content=content;b.Tag=mode;b.Padding=new Thickness(1,7,1,7);b.Margin=new Thickness(1);b.MinWidth=0;
            modeGrid.Children.Add(b);profileButtons.Add(b);
        }
        panel.Children.Add(modeGrid);panel.Children.Add(profileStatus);var card=Surface(panel);Grid.SetColumn(card,1);hero.Children.Add(card);
        surface.Children.Add(jumpStrip);
        var options=new WrapPanel();
        options.Children.Add(ActionButton("Arrange","\uE70F",ArrangeWidgets));
        options.Children.Add(ActionButton("History","\uE9D2",()=>Shell?.Navigate("kitreports")));
        surface.Children.Add(Head("Live performance",options));
        AddWidget("CPU load","\uE950",Mirror(CpuText,26,true),"#52E6D8","performance");
        AddWidget("Memory","\uE964",Mirror(RamSummary,26,true),"#AE99FF","performance");
        AddWidget("Temperature","\uE9CA",Mirror(TempText,26,true),"#FFB968","thermal");
        AddWidget("GPU load","\uE7F4",gpuValue,"#68B8FF","asus");
        AddWidget("Storage used","\uEDA2",Mirror(DiskText,26,true),"#67CCFF","tools");
        AddWidget("Frame rate","\uE7FC",fpsValue,"#D19CFF","performance");
        AddWidget("CPU fan","\uE7F8",fanValue,"#41DDB6","thermal");
        graphs["Frame rate"].AutoScale=graphs["CPU fan"].AutoScale=true;
        surface.Children.Add(metrics);
        surface.Children.Add(hero);
        var quick=new StackPanel();quick.Children.Add(Head("Favorites",ActionButton("Edit","\uE70F",EditPins)));
        quick.Children.Add(shortcuts);lower.Children.Add(Surface(quick));
        var rec=new StackPanel();rec.Children.Add(Head("Recommendations",ActionButton("Report","\uE8A5",ShowReport)));rec.Children.Add(suggestions);
        lower.Children.Add(Surface(rec));surface.Children.Add(lower);
        surface.Children.Add(recentPanel);
        surface.Children.Add(activity);
        surface.Children.Insert(surface.Children.IndexOf(metrics),advancedBand);
        extras.Children.Add(ActionButton("Automation","\uE708",()=>OpenInsight(1)));extras.Children.Add(ActionButton("Before & after","\uE9D2",()=>OpenInsight(2)));
        extras.Children.Add(ActionButton("Gadget glow","\uE790",()=>OpenInsight(3)));
        extras.Children.Add(ActionButton("Classic dashboard","\uE80F",()=>SwitchHome(false)));surface.Children.Add(extras);
        void InsightsChanged()=>Dispatcher.BeginInvoke(FillNoticed);
        Unloaded+=(_,_)=>{Aurora.Busy=false;StopLiveFps();InsightEngine.Changed-=InsightsChanged;InsightWatch.StatusChanged-=WatchChanged;};
        Loaded+=(_,_)=>{FillShortcuts();ChangeLevel();RefreshModes();InsightEngine.Changed-=InsightsChanged;InsightEngine.Changed+=InsightsChanged;InsightWatch.StatusChanged-=WatchChanged;InsightWatch.StatusChanged+=WatchChanged;FillNoticed();};
        SizeChanged+=(_,_)=>{LayoutSurface();LayoutEveryday();};
        BuildEveryday();
        FillShortcuts();ChangeLevel();LayoutSurface();
    }
    readonly StackPanel noticed=new();
    /// <summary>"FusionDeck noticed": the top notes from the rule-based Insight engine (up to three), each with its one suggested tool.</summary>
    void FillNoticed()
    {
        noticed.Children.Clear();everydayNoticed.Children.Clear();
        List<Insight> list;
        try{list=InsightEngine.Current();}catch{return;}
        // notes marked "Reviewed" on Home stay out of Home (and the menu count) until what they show changes
        var unreviewed=list.Where(i=>{try{return !InsightEngine.IsReviewed(i);}catch{return true;}}).ToList();
        Shell?.ShowInsightCount(unreviewed.Count);
        noticed.Children.Add(NoticedCard(unreviewed,false));
        everydayNoticed.Children.Add(EverydayNoticed(list));
        if(unreviewed.Count==0)noticed.Children.Clear();
    }
    Border NoticedCard(List<Insight> list,bool always)
    {
        var stack=new StackPanel();
        var head=new DockPanel{Margin=new Thickness(0,0,0,12)};
        var pic=InsightsView.Picture("bulb",50);pic.Margin=new Thickness(-4,-4,10,-4);
        DockPanel.SetDock(pic,Dock.Left);head.Children.Add(pic);
        var open=ActionButton(list.Count>3?$"See all {list.Count}":"Open Insights","\uEA80",()=>Shell?.Navigate("insights"));
        open.VerticalAlignment=VerticalAlignment.Center;
        DockPanel.SetDock(open,Dock.Right);head.Children.Add(open);
        var words=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        words.Children.Add(Text("FusionDeck noticed",17,true));
        words.Children.Add(Text("Learned on this PC from its own history · nothing leaves your PC",12));
        head.Children.Add(words);
        stack.Children.Add(head);
        if(list.Count==0&&always)
        {
            var calm=Text("Nothing needs you right now. FusionDeck keeps watching quietly and tells you here when something changes.",13);
            calm.Margin=new Thickness(4,4,4,8);stack.Children.Add(calm);
        }
        foreach(var item in list.Take(3))
        {
            var row=new DockPanel();
            var p=InsightsView.Picture(item.Picture,48);p.Margin=new Thickness(-4,-4,10,-4);
            DockPanel.SetDock(p,Dock.Left);row.Children.Add(p);
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            var later=ActionButton("Not now","",()=>InsightEngine.NotNow(item.Rule));
            var act=ActionButton(item.ActionLabel,"",()=>InsightsView.Act(item,this),true);
            buttons.Children.Add(later);buttons.Children.Add(act);
            DockPanel.SetDock(buttons,Dock.Right);row.Children.Add(buttons);
            var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            text.Children.Add(Text(item.Title,15,true));
            var detail=Text(item.Detail,12.5);detail.MaxHeight=36;detail.TextTrimming=TextTrimming.CharacterEllipsis;text.Children.Add(detail);
            row.Children.Add(text);
            var box=new Border{Child=row,Padding=new Thickness(14,10,12,10),Margin=new Thickness(0,0,0,10),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12)};
            box.SetResourceReference(Border.BackgroundProperty,"InputBrush");box.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
            stack.Children.Add(box);
        }
        return Surface(stack,18);
    }
    void SwitchHome(bool modern)
    {
        if(!modern)StopLiveFps();
        ModernScroll.Visibility=modern?Visibility.Visible:Visibility.Collapsed;
        ClassicReport.Visibility=ClassicScroll.Visibility=modern?Visibility.Collapsed:Visibility.Visible;
    }
    void ReturnHome(object sender,RoutedEventArgs e)=>SwitchHome(true);
    void LayoutSurface()
    {
        double width=ActualWidth;
        bool narrow=width<850;
        var second=hero.Children[1];Grid.SetColumn(second,narrow?0:1);Grid.SetRow(second,narrow?1:0);
        Grid.SetColumnSpan(second,narrow?2:1);Grid.SetColumnSpan(hero.Children[0],narrow?2:1);
        lower.Columns=width<760?1:2;
        jumpStrip.Columns=width<430?1:width<705?2:4;
        shortcuts.Columns=width<465?2:3;
        metrics.Columns=width<440?1:Mode=="Expert"?width>=Math.Max(1080,AppSettings.Current.WidgetWidth*6)?6:width>=Math.Max(680,AppSettings.Current.WidgetWidth*3)?3:2:width<Math.Max(820,AppSettings.Current.WidgetWidth*4)?2:4;
    }
    readonly Dictionary<string,TextBlock> liveIcons=new();
    void Indicate(string key,double? sample)
    {
        if(!liveIcons.TryGetValue(key,out var icon))return;
        var scale=(ScaleTransform)icon.RenderTransform;
        double strength=Math.Clamp((sample??0)/100,0,1);
        var beat=sample>0&&icon.IsVisible&&Aurora.Level>=2
            ?new System.Windows.Media.Animation.DoubleAnimation(1,1+.19*strength,TimeSpan.FromSeconds((.48-.31*strength)/Aurora.Style.Speed)){
                AutoReverse=true,RepeatBehavior=new System.Windows.Media.Animation.RepeatBehavior(TimeSpan.FromSeconds(1.9))}
            :null;
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,beat);
        if(key!="Memory")scale.BeginAnimation(ScaleTransform.ScaleXProperty,beat);
    }
    void AddWidget(string name,string glyph,TextBlock value,string hex,string destination)
    {
        var column=new StackPanel();
        var row=new DockPanel();var i=Text(glyph,18,true);i.SetResourceReference(FontFamilyProperty,"IconFont");i.Foreground=new SolidColorBrush(SkinService.C(hex));i.Margin=new Thickness(0,0,9,0);
        liveIcons[name]=i;i.RenderTransformOrigin=new Point(.5,.5);i.RenderTransform=new ScaleTransform();
        row.Children.Add(i);row.Children.Add(Text(name,13));column.Children.Add(row);
        value.Margin=new Thickness(0,11,0,2);column.Children.Add(value);
        graphs[name]=new ActivityTrace{Ink=i.Foreground,Height=44};
        column.Children.Add(graphs[name]);var card=Surface(column,14);
        card.BorderThickness=new Thickness(0,3,0,0);card.BorderBrush=i.Foreground;
        widgets[name]=card;
        card.ToolTip="Drag to reorder. Double-click for details.";card.AllowDrop=true;
        Point start=new();
        card.MouseLeftButtonDown+=(_,e)=>{start=e.GetPosition(card);if(e.ClickCount==2){
                string target=name switch{"Frame rate"=>"Game FPS counter","Storage used"=>"Large files","CPU fan"=>"Fan mode","GPU load"=>"GPU temperature target & clock limit","Temperature"=>"Cooling health",_=>"Performance timeline"};
                if(FeatureIndex.ByTitle(target) is {} item)Jump.To(item);else Shell?.Navigate(destination);
            }};
        card.MouseMove+=(_,e)=>{
            if(e.LeftButton==System.Windows.Input.MouseButtonState.Pressed&&(e.GetPosition(card)-start).Length>8)
                DragDrop.DoDragDrop(card,new DataObject("FusionDeck.Widget",name),DragDropEffects.Move);
        };
        card.Drop+=(_,e)=>{
            if(!e.Data.GetDataPresent("FusionDeck.Widget")||e.Data.GetData("FusionDeck.Widget") is not string source||!widgets.ContainsKey(source)||source==name)return;
            var order=CurrentOrder();int index=order.IndexOf(name);if(index<0||!order.Remove(source))return;order.Insert(index,source);
            SaveOrder(order);
        };
    }
    internal List<string> CurrentOrder(){
        var s=AppSettings.Current;
        var order=Mode switch{"Gaming"=>s.GamingOrder,"Expert"=>s.ExpertOrder,_=>s.WidgetOrder};
        var keys=Defaults(Mode);
        return (order??[]).Where(k=>keys.Contains(k)).Concat(keys).Distinct().ToList();
    }
    internal void SaveOrder(List<string> order){
        var s=AppSettings.Current;
        if(Mode=="Gaming")s.GamingOrder=order;else if(Mode=="Expert")s.ExpertOrder=order;else s.WidgetOrder=order;
        s.Save();ArrangeTiles();
    }
    void ArrangeTiles(){metrics.Children.Clear();foreach(var key in CurrentOrder())metrics.Children.Add(widgets[key]);}
    void ArrangeWidgets()
    {
        var stack=new StackPanel();stack.Children.Add(Text("Drag a live card over another to change its position. Choose a preferred card width below."));
        foreach(var size in new[]{150,190,260,330})
            stack.Children.Add(ActionButton($"{size} px minimum width","\uE740",()=>{AppSettings.Current.WidgetWidth=size;AppSettings.Current.Save();LayoutSurface();}));
        stack.Children.Add(ActionButton("Restore "+Mode+" order","\uE7A7",()=>SaveOrder([])));
        Shell?.Drawer("Arrange "+Mode,stack);
    }
    void EditPins()
    {
        var stack=new StackPanel();stack.Children.Add(Text("Use the pin beside a Ctrl+K search result to add a shortcut. Home displays the first six. Other pins remain on the classic dashboard."));
        foreach(var name in AppSettings.Current.PinnedFeatures.ToArray())
            if(FeatureIndex.ByTitle(name) is {} f)stack.Children.Add(ActionButton("Unpin "+name,"\uE77A",()=>{FeatureIndex.TogglePin(f);FillShortcuts();EditPins();}));
        Shell?.Drawer("Your shortcuts",stack);
    }
    void FillShortcuts()
    {
        recentPanel.Children.Clear();
        if(Shell is {} window&&window.RecentTools.Count>0)
        {
            var row=new WrapPanel();
            foreach(var (group,tool) in window.RecentTools)
                row.Children.Add(ActionButton(tool.Label,tool.Glyph,()=>window.OpenEntry(group,tool)));
            recentPanel.Children.Add(Head("Recently used",ActionButton("Clear","\uE894",()=>{window.RecentTools.Clear();FillShortcuts();})));
            recentPanel.Children.Add(row);
        }
        shortcuts.Children.Clear();
        var shown=new HashSet<string>();
        foreach(var f in AppSettings.Current.PinnedFeatures.Select(FeatureIndex.ByTitle).OfType<Feature>().DistinctBy(f=>f.DisplayTitle).Where(x=>AppSettings.Current.VaultMenuVisible||x.Page is not ("passwords" or "vault")).Take(6))
            {shown.Add(f.Page);shortcuts.Children.Add(ActionButton(f.DisplayTitle,f.Glyph,()=>Jump.To(f)));}
        foreach(var (name,glyph,key) in new[]{("Clean","\uEA99","cleaner"),("Games","\uE7FC","kitgame"),("Cooling","\uE9CA","cooling"),("Updates","\uE896","kitapps"),("Wi-Fi","\uE701","kitwifi"),("Battery","\uE83F","battery")})
            if(shortcuts.Children.Count<6&&!shown.Contains(key))shortcuts.Children.Add(ActionButton(name,glyph,()=>Shell?.Navigate(key)));
        foreach(Button b in shortcuts.Children){b.Height=55;b.Padding=new Thickness(4);b.FontSize=12;}
    }
    /// <summary>The Smart Scan report as a centred popup window (was a side drawer).</summary>
    void ShowReport()
    {
        var items=(Findings.ItemsSource as IEnumerable<Finding>)?.Select(f=>{
            var (name,picture,page)=Topic(f.Title);
            Action? open=page.Length>0?()=>Shell?.Navigate(page):null;
            return new ScanReportWindow.Item(f.Title,f.Detail,f.Level,f.Verdict,picture??"bulb",name,open);
        }).ToList()??[];
        var junk=_junk.Select(c=>(c.Name,c.SizeBytes)).ToList();
        string when=ReportLine.Text.Split("  ·  ")[0];
        var window=new ScanReportWindow(Window.GetWindow(this),when,ScoreText.Text,items,junk,FixBtn.IsEnabled,
            ()=>Shell?.Navigate("cleaner"),()=>Fix_Click(this,new()));
        window.Show();
    }
    internal void OpenInsight(int kind)
    {
        var insight=new Insights();
        Shell?.Drawer(new[]{"PC diagnostics","Automation","Before & after","Gadget glow"}[kind],insight);
        insight.BeginInvokeAction(kind);
    }
    internal void ChangeLevel()
    {
        HomeSlot.Content=Mode=="Everyday"?everyday:surface;
        LayoutEveryday();
        activity.Children.Clear();
        bool advanced=Mode=="Expert",gaming=Mode=="Gaming";
        LoadLinks();ArrangeTiles();LayoutSurface();
        _timer.Interval=TimeSpan.FromSeconds(gaming?1:advanced?1.5:2);
        gamePanel.Visibility=gaming?Visibility.Visible:Visibility.Collapsed;
        healthPanel.Visibility=gaming?Visibility.Collapsed:Visibility.Visible;
        if(gaming)UpdateGame(FpsMonitor.Current);else StopLiveFps();
        dashboardTitle.Text=gaming?"Gaming":advanced?"Expert monitoring":"System overview";
        advancedBand.Children.Clear();
        if(advanced){
            var strip=new UniformGrid{Columns=2,Margin=new Thickness(0,0,8,8)};
            foreach(var source in new[]{CpuName,RamDetail,DiskDetail,UptimeText}){
                var t=Mirror(source,12,true);t.Margin=new Thickness(8,4,8,4);strip.Children.Add(t);
            }
            advancedBand.Children.Add(Surface(strip,8));
        }
        foreach(var graph in graphs.Values)graph.Height=advanced?60:gaming?54:32;
        profileWave.Height=advanced?54:28;
        activity.Visibility=advanced?Visibility.Visible:Visibility.Collapsed;
        if(advanced)
        {
            activity.Children.Add(Text("Recent activity",16,true));
            foreach(var item in ActivityLog.Entries.Take(3))activity.Children.Add(Text($"{item.Time:t}   {item.Category}   {item.Message}",12));
        }
        suggestions.Children.Clear();
        if(Findings.ItemsSource is IEnumerable<Finding> list)
            foreach(var f in list.Where(f=>f.Level is "important" or "look").Take(3))
                suggestions.Children.Add(ActionButton(f.Title,"\uE946",ShowReport));
        if(suggestions.Children.Count==0)suggestions.Children.Add(Mirror(ReportLine));
        ring.Effect=Aurora.Style.Glow==0?null:new DropShadowEffect{Color=ThemeService.GetColor("AccentBrush"),ShadowDepth=0,BlurRadius=14,Opacity=Aurora.Style.Glow/160d};
    }
    static bool firmwareRemembered;
    static int ReadFirmware(){
        try{
            if(AsusAcpi.Instance is not {} a)return -1;
            var (m,remembered)=a.EffectiveMode();firmwareRemembered=remembered;return m;
        }catch{return -1;}
    }
    async void RefreshModes(){
        if(profileBusy)return;
        var generation=++profileGeneration;
        var mode=await Task.Run(ReadFirmware);
        if(generation!=profileGeneration||profileBusy)return;
        firmwareProfiles=mode is >=0 and <=2||AsusAcpi.Instance!=null;
        var windows=PerformanceService.GetPowerMode();
        profileName.Text=firmwareProfiles?"Fan mode  ·  "+AsusAcpi.ModeName(mode):"Windows  ·  "+(windows??"Power plans");
        profileHint.Text=firmwareProfiles?(firmwareRemembered?"Set by FusionDeck · ":"")+(AsusControl.OnCharger?"Cooling and performance":"Connect the charger to use Turbo"):
            windows==null?"Power modes unavailable. Open a choice to review plans.":AsusAcpi.Instance!=null?"Pick a fan mode below – FusionDeck sets it and keeps it.":"Windows power mode only. Fan settings stay unchanged.";
        foreach(var b in profileButtons){
            int m=(int)b.Tag;
            bool selected=m>=0&&(firmwareProfiles?m==mode:WindowsTarget(m)==windows);
            string label=ModeLabel(m,firmwareProfiles);
            ((TextBlock)((StackPanel)b.Content).Children[1]).Text=(selected?"✓ ":"")+label;
            b.IsEnabled=true;
            b.ToolTip=m<0?"Open gaming profiles":firmwareProfiles?label+" · ASUS device mode":windows==null?"Open power plans":WindowsTarget(m)+" · Windows power mode";
            b.SetResourceReference(BackgroundProperty,selected?"SelectedBrush":"ButtonBrush");
            b.SetResourceReference(BorderBrushProperty,selected?"AccentBrush":"ButtonBorderBrush");
        }
    }
    async void SelectMode(int m){
        if(profileBusy)return;
        bool firmware=firmwareProfiles;
        string target=firmware?AsusAcpi.ModeName(m):WindowsTarget(m);
        if(!firmware&&PerformanceService.GetPowerMode()==null){
            if(FeatureIndex.ByTitle("Power plan") is {} item)Jump.To(item);
            return;
        }
        if(firmware&&m==1&&!AsusControl.OnCharger){profileStatus.Text="Turbo requires AC power. Connect the charger and try again.";return;}
        profileBusy=true;++profileGeneration;
        foreach(var b in profileButtons)b.IsEnabled=false;
        try{
            string ask=firmware?$"Switch ASUS to {target} and reapply your saved fan settings?":$"Set Windows power mode to {target}? This leaves the ASUS cooling profile unchanged.";
            if(SkinDialog.Show(Window.GetWindow(this),ask,"Power profile",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            profileStatus.Text="Checking "+target+"…";
            if(firmware){
                if(AsusAcpi.Instance is not {} a||(m==1&&!AsusControl.OnCharger)||!await Task.Run(()=>a.SetMode(m))){
                    profileStatus.Text="ASUS did not confirm the mode. Check the charger and Device Control.";return;
                }
                AppSettings.Current.AsusFanMode=m;AppSettings.Current.Save();
                await Task.Run(()=>FanSettings.ApplyAsus(a));
                ActivityLog.Add("Dashboard","Requested ASUS mode "+target);
            }else{
                var result=PerformanceService.SetPowerMode(target);
                if(!result.ok){profileStatus.Text=result.message;return;}
            }
            await Task.Delay(450);
            bool ok=firmware?await Task.Run(ReadFirmware)==m:PerformanceService.GetPowerMode()==target;
            profileStatus.Text=ok?$"{target} confirmed at {DateTime.Now:t}.":firmware?"ASUS did not retain this mode. Check Device Control.":"Windows did not retain this mode. Review the active plan in Power plans.";
        }catch(Exception ex){profileStatus.Text="Could not verify the profile. "+ex.Message;}
        finally{profileBusy=false;RefreshModes();}
    }
    bool readingGpu;
    async void UpdateSurface(double cpu,uint mem)
    {
        if(!ModernScroll.IsVisible){Aurora.Busy=false;return;}
        Aurora.Busy=cpu>75;
        Indicate("CPU load",cpu);Indicate("Memory",mem);
        if(_tick%15==0)RefreshModes();
        subhead.Text=(DeviceInfo.IsAsus?"ASUS   /   ":"")+SystemMonitor.CpuName()+"     \u00b7     "+(AsusControl.OnCharger?"Plugged in":"On battery");
        graphs["CPU load"].Push(cpu);graphs["Memory"].Push(mem);PushNow("CPU load",cpu);PushNow("Memory",mem);
        if(Mode=="Everyday")return;
        if(Mode=="Gaming")UpdateGame(FpsMonitor.Current);
        if(Mode=="Expert"&&!readingFan){
            readingFan=true;
            try{
                var rpm=await Task.Run(()=>AsusAcpi.Instance?.FanRpm(AsusAcpi.CpuFan));
                fanValue.Text=rpm.HasValue?$"{rpm:N0} RPM":"N/A";graphs["CPU fan"].Push(rpm);
            }catch{fanValue.Text="N/A";graphs["CPU fan"].Push(null);}
            finally{readingFan=false;}
        }
        if(readingGpu)return;
        readingGpu=true;
        try{
            var g=await Task.Run(()=>GpuUsage.Read());gpuValue.Text=g.HasValue?$"{g:0}%":"Unavailable";graphs["GPU load"].Push(g);Indicate("GPU load",g);
        }catch{gpuValue.Text="Unavailable";}finally{readingGpu=false;}
    }
}
