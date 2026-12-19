using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PCOptimizer.Controls;
using PCOptimizer.Helpers;
using PCOptimizer.Services;
using PCOptimizer.Windows;
using static PCOptimizer.Services.WindowsReadings;

namespace PCOptimizer.Views;

internal sealed partial class ToolkitView:UserControl
{
    internal static readonly Dictionary<string,(string Title,string Glyph,string[] Tabs)> Pages=new()
    {
        ["kitapps"]=("Apps & cleanup","\uE896",["App updates","Built-in apps","Shader caches"]),
        ["kitpower"]=("Sleep & power","\uE708",["What woke my PC?","Sleep options","Charger detective"]),
        ["kithealth"]=("Device health","\uE9D9",["Battery wear","Cooling health","SSD health","USB monitor"]),
        ["kitwifi"]=("Wi-Fi doctor","\uE701",["Wi-Fi doctor"]),
        ["kitwatch"]=("Access watch","\uE714",["Camera & microphone"]),
        ["kitgame"]=("Gaming profiles","\uE7FC",["Smart gaming mode"]),
        ["kitreports"]=("PC history","\uE9D2",["Performance timeline","Boot tracker","Crash detective","Change history"])
    };
    readonly StackPanel body=new();
    readonly WrapPanel tabs=new(),actions=new();
    readonly ScrollViewer scroll=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly TextBlock status=Label(""),help=Label("");
    readonly ProgressBar progress=new(){Height=4,Visibility=Visibility.Collapsed,Maximum=1};
    readonly List<Observations.Frame> timeline=[];
    readonly SystemMonitor timelineCpu=new();
    (DateTime At,long Bytes)? previousBytes;
    bool sampling;
    Observations.Frame SampleTimeline(){
        var now=DateTime.Now;
        double? rate=null;
        try{
            var bytes=System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(x=>x.OperationalStatus==System.Net.NetworkInformation.OperationalStatus.Up&&x.NetworkInterfaceType!=System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                .Sum(x=>{var v=x.GetIPStatistics();return v.BytesReceived+v.BytesSent;});
            if(previousBytes is {} old&&bytes>=old.Bytes&&(now-old.At).TotalSeconds is >0 and <6)rate=(bytes-old.Bytes)*8e-6/(now-old.At).TotalSeconds;
            previousBytes=(now,bytes);
        }catch{}
        return new(now,timelineCpu.GetCpuUsage(),timelineCpu.GetMemory().loadPercent,TemperatureService.ReadCelsius(),rate,null,-1,false,null);
    }
    readonly DispatcherTimer live=new(){Interval=TimeSpan.FromSeconds(5)};
    readonly string page;
    string current="";
    bool busy;
    static AppSettings S=>AppSettings.Current;
    static TextBlock Label(string value,string color="TextBrush")
    {
        var text=new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,5)};
        text.SetResourceReference(TextBlock.ForegroundProperty,color);
        return text;
    }
    internal ToolkitView(string key)
    {
        page=key;
        var spec=Pages[key];
        SetResourceReference(ForegroundProperty,"TextBrush");
        var dock=new DockPanel{Margin=new Thickness(0,0,12,0)};
        Content=dock;
        var head=new StackPanel();
        DockPanel.SetDock(head,Dock.Top);dock.Children.Add(head);
        head.Children.Add(new PageHeader{Title=spec.Title,Glyph=spec.Glyph});
        if(spec.Tabs.Length>1)head.Children.Add(tabs);head.Children.Add(help);head.Children.Add(actions);head.Children.Add(status);head.Children.Add(progress);
        status.SetResourceReference(TextBlock.ForegroundProperty,"AccentLightBrush");
        help.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
        scroll.Content=body;dock.Children.Add(scroll);
        foreach(var title in spec.Tabs)
        {
            var tab=new RadioButton{Content=title,Margin=new Thickness(1,2,4,2)};
            tab.SetResourceReference(StyleProperty,"Tab");
            tab.Checked+=(_,_)=>Select(title);tabs.Children.Add(tab);
        }
        live.Tick+=async (_,_)=>{
            if(IsVisible&&!busy&&!sampling&&current=="Performance timeline"){
                sampling=true;
                try{
                    var frame=await Task.Run(SampleTimeline);
                    if(!IsVisible||busy||current!="Performance timeline")return;
                    timeline.Add(frame);if(timeline.Count>60)timeline.RemoveAt(0);
                    DrawTimeline();
                    status.Text=$"Live  ·  {frame.At:T}  ·  every 2 seconds  ·  session only";
                }catch{status.Text="Live sample unavailable. Retrying…";}finally{sampling=false;}
            }
            if(IsVisible&&!busy&&current=="Camera & microphone")await Run(AccessReport,false);};
        Unloaded+=(_,_)=>live.Stop();
        Loaded+=(_,_)=>{if(current=="Performance timeline")live.Start();if(page=="kitwatch"){live.Start();if(!busy)_=Run(AccessReport,false);}};
        ((RadioButton)tabs.Children[0]).IsChecked=true;
    }
    bool Ask(string message)=>SkinDialog.Show(Window.GetWindow(this),message,current,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
    async Task Run(Func<Task> job,bool show=true)
    {
        if(busy)return;
        busy=true;tabs.IsEnabled=actions.IsEnabled=body.IsEnabled=false;
        if(show){status.Text="Working...";progress.Visibility=Visibility.Visible;progress.IsIndeterminate=true;}
        try{await job();if(status.Text=="Working...")status.Text="Updated "+DateTime.Now.ToShortTimeString();}
        catch(Exception ex)
        {
            status.Text="Check unavailable.";
            if(body.Children.Count==0)
            {
                string hint=current switch{
                    "SSD health" or "USB monitor"=>"Windows device management did not provide these counters. Some adapters hide hardware readings.",
                    "Boot tracker" or "Crash detective"=>"Windows Event Log may be disabled, restricted or missing records. No conclusion can be drawn from this check.",
                    "Camera & microphone"=>"Windows privacy records could not be read. No conclusion can be drawn about current use.",
                    _=>"Check Windows permissions and feature availability, then refresh."
                };
                Card(current+" unavailable",hint+"\n"+ex.Message[..Math.Min(320,ex.Message.Length)]);
                if(current=="USB monitor")Card("Saved connection history",string.Join("\n",Reports.Read("UsbEvents").Take(40)));
                if(current=="Camera & microphone")Card("Saved alert history",string.Join("\n",Reports.Read("AccessEvents").Take(40)));
            }
            else status.Text=ex.Message[..Math.Min(320,ex.Message.Length)];
        }
        finally{progress.Visibility=Visibility.Collapsed;busy=false;tabs.IsEnabled=actions.IsEnabled=body.IsEnabled=true;if(queued is {} pending){queued=null;OpenTool(pending);}}
    }
    Button ButtonFor(Panel panel,string text,Func<Task> job,string glyph="\uE72C",bool main=false)
    {
        var b=new Button{Content=text,Margin=new Thickness(0,3,6,3)};
        Icon.SetGlyph(b,glyph);
        if(main)b.SetResourceReference(StyleProperty,"Primary");
        b.Click+=async (_,_)=>await Run(job);
        panel.Children.Add(b);return b;
    }
    // A single column definition per field keeps every reading aligned even as names wrap.
    internal static FrameworkElement ReportTable(string[] headers,double[] widths,IEnumerable<string[]> data,string empty="No readings yet."){
        var rows=data.ToArray();
        if(rows.Length==0)return Label(empty,"SubTextBrush");
        var grid=new Grid{Margin=new Thickness(0,8,0,0),UseLayoutRounding=true,Tag="ReportTable"};
        foreach(var width in widths)grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(width,GridUnitType.Star)});
        void Put(UIElement element,int r,int c){Grid.SetRow(element,r);Grid.SetColumn(element,c);grid.Children.Add(element);}
        for(int r=0;r<=rows.Length;r++){
            grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            bool header=r==0;
            var row=header?headers:rows[r-1];
            var line=new Border{CornerRadius=new CornerRadius(header?7:0),BorderThickness=new Thickness(0,0,0,header?0:1)};
            line.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
            if(header)line.SetResourceReference(Border.BackgroundProperty,"CardBrush");
            Grid.SetColumnSpan(line,headers.Length);Put(line,r,0);
            for(int c=0;c<headers.Length;c++){
                var value=row[c];
                var text=Label(value,header?"SubTextBrush":"TextBrush");
                text.VerticalAlignment=VerticalAlignment.Center;
                text.FontSize=header?12:13;
                text.FontWeight=header||c==0?FontWeights.SemiBold:FontWeights.Normal;
                text.Margin=new Thickness(9,header?8:11,8,header?8:11);
                System.Windows.Documents.Typography.SetNumeralAlignment(text,FontNumeralAlignment.Tabular);
                if(headers[c]=="Count")text.TextAlignment=TextAlignment.Center;
                if(!header&&headers[c]=="Status"){
                    bool ok=value.Equals("OK",StringComparison.OrdinalIgnoreCase)||value.Equals("Healthy",StringComparison.OrdinalIgnoreCase);
                    var state=new DockPanel{VerticalAlignment=VerticalAlignment.Center};
                    var dot=new Ellipse{Width=8,Height=8,Margin=new Thickness(9,0,0,0),Fill=new SolidColorBrush(ok?Color.FromRgb(33,190,139):Color.FromRgb(238,158,48))};
                    state.Children.Add(dot);state.Children.Add(text);Put(state,r,c);
                }else if(!header&&headers[c]=="Device"){
                    var device=new DockPanel{VerticalAlignment=VerticalAlignment.Center};
                    string lower=value.ToLowerInvariant();
                    string icon=lower.Contains("bluetooth")?"\uE702":lower.Contains("camera")||lower.Contains("cam")?"\uE722":lower.Contains("keyboard")?"\uE765":lower.Contains("mouse")?"\uE962":"\uE88E";
                    var glyph=Label(icon,"AccentLightBrush");glyph.FontSize=17;glyph.VerticalAlignment=VerticalAlignment.Center;
                    glyph.Margin=new Thickness(8,0,2,0);glyph.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont");
                    device.Children.Add(glyph);device.Children.Add(text);Put(device,r,c);
                }else Put(text,r,c);
            }
        }
        return grid;
    }
    internal static FrameworkElement Devices(IEnumerable<(string Name,int Count,string Status)> source){
        var rows=source.Select(item=>{
            var state=item.Status.Split("   /   ",2);
            return new[]{item.Name,item.Count.ToString(),state[0],state.Length>1&&state[1]!="no power data"?state[1]:"Not reported"};
        }).ToArray();
        bool power=rows.Any(row=>row[3]!="Not reported");
        return ReportTable(power?["Device","Count","Status","Power"]:["Device","Count","Status"],power?[44,12,18,26]:[60,16,24],rows,"No connected USB devices reported.");
    }
    void StorageCards(string report){
        if(string.IsNullOrWhiteSpace(report)){Card("Physical drives","The storage provider supplied no readings.");return;}
        foreach(var part in report.Replace("\r","").Split("\n\n",StringSplitOptions.RemoveEmptyEntries)){
            var lines=part.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            if(lines.Length==0)continue;
            var drive=lines[0].Split("   /   ",4);
            if(drive.Length!=4){Card("Physical drives",part);continue;}
            var stats=new List<string[]>();var notes=new List<string>();
            foreach(var line in lines.Skip(1)){
                var pair=line.Split("   ",2,StringSplitOptions.TrimEntries);
                if(pair.Length!=2){notes.Add(line);continue;}
                var (name,unit)=pair[0] switch{"Temperature"=>("Temperature"," °C"),"Wear"=>("Wear","%"),"PowerOnHours"=>("Power-on time"," h"),"ReadErrorsUncorrected"=>("Uncorrected read errors",""),"WriteErrorsUncorrected"=>("Uncorrected write errors",""),_=>(pair[0],"")};
                stats.Add([name,pair[1]+unit]);
            }
            var panel=new StackPanel();
            panel.Children.Add(ReportTable(["Type","Status","Operation"],[28,32,40],[drive[1..]]));
            if(stats.Count>0)panel.Children.Add(ReportTable(["Counter","Reading"],[65,35],stats));
            Card(drive[0],string.Join("\n",notes),panel);
        }
    }
    void Card(string title,string detail="",UIElement? control=null,Panel? target=null)
    {
        var stack=new StackPanel();
        var h=Label(title,"AccentLightBrush");h.FontWeight=FontWeights.SemiBold;h.FontSize=16;stack.Children.Add(h);
        if(detail.Length>0)stack.Children.Add(Label(detail,"SubTextBrush"));
        if(control!=null)stack.Children.Add(control);
        var border=new Border{Child=stack,Margin=new Thickness(0,5,6,9),Padding=new Thickness(18,14,18,14),CornerRadius=new CornerRadius(12),BorderThickness=new Thickness(1)};
        border.SetResourceReference(Border.PaddingProperty,"SurfacePadding");
        border.SetResourceReference(Border.BorderThicknessProperty,"SurfaceEdge");
        border.SetResourceReference(Border.CornerRadiusProperty,"PanelRadius");
        border.SetResourceReference(Border.BackgroundProperty,"PanelBrush");
        border.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");(target??body).Children.Add(border);
    }
    void Chart(string title,IEnumerable<(string Time,double Value)> source,string units,Panel? target=null)
    {
        var list=source.Where(x=>double.IsFinite(x.Value)).ToList();
        if(list.Count==0){Card(title,"No readings available yet.",target:target);return;}
        var graph=new Canvas{Height=88,ClipToBounds=true};
        var min=list.Min(x=>x.Value);var max=list.Max(x=>x.Value);
        graph.SizeChanged+=(_,_)=>{
            graph.Children.Clear();
            var line=new Polyline{StrokeThickness=2.3,StrokeLineJoin=PenLineJoin.Round};
            line.SetResourceReference(Shape.StrokeProperty,"AccentLightBrush");graph.Children.Add(line);
            for(int i=0;i<list.Count;i++){
                var item=list[i];
                double x=5+(graph.ActualWidth-10)*i/Math.Max(1,list.Count-1),y=max==min?44:80-(item.Value-min)*72/(max-min);
                line.Points.Add(new Point(x,y));
                if(list.Count>100&&i%10!=0&&i!=list.Count-1)continue;
                var point=new Ellipse{Width=7,Height=7,ToolTip=$"{item.Time}   {item.Value:0.##} {units}"};
                point.SetResourceReference(Shape.FillProperty,"AccentLightBrush");
                Canvas.SetLeft(point,x-3);Canvas.SetTop(point,y-3);graph.Children.Add(point);
            }
        };
        Card($"{title}    {list[^1].Value:0.##} {units}",$"{list[0].Time} to {list[^1].Time}    /    range {min:0.##} to {max:0.##} {units}    /    {list.Count} samples",graph,target);
    }
    void HistoryToggle()
    {
        ButtonFor(actions,S.HistoryEnabled?"Pause device history":"Enable device history",()=>{
            if(Ask(S.HistoryEnabled?"Stop device history and keep existing data?":"While FusionDeck runs, save local CPU, RAM, network totals, temperature, fan, power and battery samples every minute, plus USB device names on changes? Keep 1,440 performance samples, 14 weeks of cooling data and recent connection events."))
            {
                S.HistoryEnabled=!S.HistoryEnabled;S.Save();Observations.Configure();Select(current);
            }
            return Task.CompletedTask;
        },"\uE823");
    }
    string? queued;
    internal void OpenTool(string name){
        if(busy){queued=name;return;}
        var button=tabs.Children.OfType<RadioButton>().First(t=>Equals(t.Content,name));
        if(!button.IsChecked.GetValueOrDefault())button.IsChecked=true;
    }
    void Select(string title)
    {
        if(title=="Performance timeline"){timeline.Clear();live.Interval=TimeSpan.FromSeconds(2);if(IsLoaded)live.Start();}
        else if(current=="Performance timeline")live.Stop();
        current=title;actions.Children.Clear();body.Children.Clear();scroll.ScrollToTop();status.Text="";
        var info=title switch{
            "App updates"=>"WinGet community source. Review exact versions before installing. Some apps, pins and unknown versions may be absent.",
            "Built-in apps"=>"Optional Store apps for this account only. No framework, driver or system component removal.",
            "Shader caches"=>"Close games first. Rebuilding shaders can make the next launch slower.",
            "What woke my PC?"=>"Windows wake events and timers. Current blockers may differ from last night's blockers.",
            "Sleep options"=>"Power settings apply to the active plan. Disabling hibernation also affects Fast Startup.",
            "Charger detective"=>"Review AC changes and battery drain while connected. Power source changes can have several causes.",
            "Cooling health"=>"Weekly comparisons at similar CPU use, temperature, fan mode and power source. This cannot diagnose thermal paste.",
            "Battery wear"=>"Firmware readings can fluctuate. Compare monthly full-charge capacity with design capacity.",
            "SSD health"=>"Windows storage health and supported reliability counters. Temperature in degrees C, wear in percent used.",
            "USB monitor"=>"Connected USB devices and sampled changes. Windows may omit wattage and connections shorter than 20 seconds.",
            "Wi-Fi doctor"=>"Check signal, band and nearby channels. Windows may require location permission. Network counts do not measure airtime.",
            "Camera & microphone"=>"Windows-reported access refreshes every five seconds. Some apps are missing or stale. No audio or video is captured.",
            "Smart gaming mode"=>"Choose a running game and a Windows power mode. The profile ends when the game closes.",
            "Boot tracker"=>"Windows boot events and applications flagged for slow startup. Times are in seconds.",
            "Crash detective"=>"Recent app failures and unexpected shutdowns. Event descriptions can include local file paths.",
            "Change history"=>"Review activity and restore supported Windows tweaks from saved backups. Deleted files and app removals cannot be undone here.",
            _=>"One-minute samples in time order. Gaps during sleep or while monitoring is off are omitted."
        };
        help.Text=info;UpdateMode();status.ToolTip=info;
        ButtonFor(actions,title switch{"App updates"=>"Check for updates","Shader caches"=>"Review caches","Wi-Fi doctor"=>"Check Wi-Fi",_=>"Refresh"},Refresh,"\uE72C",true);
        if(title is "Cooling health" or "USB monitor" or "Performance timeline" or "What woke my PC?" or "Charger detective")HistoryToggle();
        if(title=="Wi-Fi doctor")ButtonFor(actions,"Test connection",PingTest,"\uE701");
        if(title=="Camera & microphone")ButtonFor(actions,S.AccessAlerts?"Stop alerts":"Enable alerts",()=>{
            if(Ask(S.AccessAlerts?"Stop monitoring and retain recorded alerts?":"Check Windows camera and microphone use every 5 seconds, show tray alerts with app names and keep 200 recent changes locally?"))
            {S.AccessAlerts=!S.AccessAlerts;S.Save();Observations.Configure();Select(title);}
            return Task.CompletedTask;
        },"\uEA8F");
        if(title is "App updates" or "Shader caches" or "Built-in apps" or "Wi-Fi doctor")
            Card("Ready to check",info);
        else if(!busy)_=Run(Refresh);
        else Dispatcher.InvokeAsync(()=>{if(!busy)_=Run(Refresh);},DispatcherPriority.Background);
    }
    internal void UpdateMode()=>help.Visibility=S.AdvancedView||current is "Built-in apps" or "Shader caches" or "App updates" or "Sleep options" or "Smart gaming mode"?Visibility.Visible:Visibility.Collapsed;
    async Task Refresh()
    {
        body.Children.Clear();
        switch(current)
        {
            case "App updates":await Updates();break;
            case "Built-in apps":await StoreApps();break;
            case "Shader caches":await Shaders();break;
            case "Wi-Fi doctor":
                var parts=(await Task.Run(Wifi)).Split("\n\nRecent disconnections",2);
                if(parts[0].Contains("ms-settings:privacy-location",StringComparison.OrdinalIgnoreCase)||parts[0].Contains("location permission",StringComparison.OrdinalIgnoreCase)||parts[0].Contains("WlanQueryInterface returns error 5")){
                    var panel=new WrapPanel();
                    ButtonFor(panel,"Open location settings",()=>{
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:privacy-location"){UseShellExecute=true});
                        return Task.CompletedTask;
                    },"\uE713");
                    Card("Location access required","Windows needs location permission to show signal and channels. After allowing access, select Check Wi-Fi.",panel);
                }else Card("Wireless connection",parts[0]);
                if(parts.Length>1)Card("Recent disconnections",control:Details("Show events",parts[1].Trim()));
                break;
            case "Camera & microphone":await AccessReport();break;
            case "Sleep options":await SleepOptions();break;
            case "Smart gaming mode":await Games();break;
            case "Change history":Changes();break;
            default:await Diagnostics();break;
        }
        if(body.Children.Count==0)Card("No readings available","Windows did not supply data for this check.");
    }
}
