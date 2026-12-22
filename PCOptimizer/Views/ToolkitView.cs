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
        ["kithealth"]=("Device health","\uE9D9",["Compatibility","Cooling health","SSD health","USB monitor"]),
        ["kitwifi"]=("Wi-Fi doctor","\uE701",["Wi-Fi doctor","Bluetooth diagnostics"]),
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
    readonly Action syncLive;
    readonly DispatcherTimer live=new(){Interval=TimeSpan.FromSeconds(5)};
    readonly string page;
    string current="";
    bool busy;
    static AppSettings S=>AppSettings.Current;
    internal static StackPanel DropRows(List<WindowsReadings.Drop>? drops)
    {
        var panel=new StackPanel();
        if(drops==null||drops.Count==0){
            panel.Children.Add(Label(drops==null?"Windows event history unavailable.":"No disconnections recorded."));
            return panel;
        }
        void Row(string when,string reason,string gap,bool header=false){
            var grid=new Grid{Margin=new Thickness(0,6,0,6)};
            foreach(var width in new[]{new GridLength(145),new GridLength(1,GridUnitType.Star),new GridLength(95)})
                grid.ColumnDefinitions.Add(new ColumnDefinition{Width=width});
            foreach(var (text,col) in new[]{(when,0),(reason,1),(gap,2)}){
                var label=Label(text,header?"SubTextBrush":col==2?"AccentLightBrush":"TextBrush");
                if(header||col==2)label.FontWeight=FontWeights.SemiBold;
                if(col==2)label.TextAlignment=TextAlignment.Right;
                Grid.SetColumn(label,col);grid.Children.Add(label);
            }
            var line=new Border{Child=grid,BorderThickness=new Thickness(0,0,0,1)};
            line.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");panel.Children.Add(line);
        }
        Row("Local time","Reason","Reconnect",true);
        foreach(var d in drops)Row(d.Time.ToString("dd MMM yyyy  HH:mm"),string.IsNullOrWhiteSpace(d.Reason)?"Unknown":d.Reason,
            d.Gap is {} gap?$"{gap.TotalSeconds:0} s":"Unknown");
        if(drops.Count(d=>d.Reason.Contains("driver",StringComparison.OrdinalIgnoreCase))>=2)
            panel.Children.Add(Label("Repeated driver disconnects recorded. If Wi-Fi still drops, check the adapter driver under Hardware → Driver Updates.","WarnBrush"));
        return panel;
    }
    static TextBlock Label(string value,string color="TextBrush")
    {
        var text=new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,5)};
        text.SetResourceReference(TextBlock.ForegroundProperty,color);
        return text;
    }
    readonly PageHeader pageHeading=new();
    internal void FocusTool(string? label)
    {
        tabs.Visibility=label==null?Visibility.Visible:Visibility.Collapsed;
        pageHeading.Title=label??Pages[page].Title;
    }
    internal ToolkitView(string key):this(key,null){}
    internal ToolkitView(string key,string? initial)
    {
        page=key;
        RestoreExpired();
        var spec=Pages[key];
        SetResourceReference(ForegroundProperty,"TextBrush");
        var dock=new DockPanel{Margin=new Thickness(0,0,12,0)};
        Content=dock;
        var head=new StackPanel();
        DockPanel.SetDock(head,Dock.Top);dock.Children.Add(head);
        pageHeading.Title=spec.Title;pageHeading.Glyph=spec.Glyph;head.Children.Add(pageHeading);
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
        syncLive = DisplayTimer.Bind(this, live, () => current is "Performance timeline" or "Camera & microphone");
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
            if(IsVisible&&!busy&&!sampling&&current=="Camera & microphone"){sampling=true;try{await AccessLiveTick();}catch{}finally{sampling=false;}}};
        Unloaded+=(_,_)=>{live.Stop();UpdateWatch.Changed-=UpdateWatchChanged;};
        Loaded+=(_,_)=>{UpdateWatch.Changed-=UpdateWatchChanged;UpdateWatch.Changed+=UpdateWatchChanged;};
        Loaded+=(_,_)=>{if(page=="kitwatch"){if(!busy)_=Run(AccessReport,false);}};
        (tabs.Children.OfType<RadioButton>().FirstOrDefault(b=>Equals(b.Content,initial))??(RadioButton)tabs.Children[0]).IsChecked=true;
    }
    void UpdateWatchChanged()=>Dispatcher.InvokeAsync(()=>{
        if(!IsVisible||current!="App updates")return;
        FillUpdatesIntro();
        // A background check brought a new list: show it, unless the user is busy or has ticked apps.
        if(!busy&&UpdateWatch.Current.LastCheckUtc!=updatesShown&&!UpdateWatch.Running
           &&!body.Children.OfType<FrameworkElement>().Any(c=>c.IsKeyboardFocusWithin)){body.Children.Clear();UpdatesCached();}
    });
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
                if(current=="USB monitor")Card("Saved connection history",control:HistoryTable(["Time","Event","Device"],Reports.Read("UsbEvents").Take(40)));
                if(current=="Camera & microphone")Card("Saved alert history",control:HistoryTable(["Time","Event","Application"],Reports.Read("AccessEvents").Take(40)));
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
    internal static FrameworkElement HistoryTable(string[] columns,IEnumerable<string> lines,string separator="   ")
    {
        var rows=lines.Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>{
            var values=x.Split(separator,columns.Length,StringSplitOptions.TrimEntries);
            if(values.Length==1&&columns.Length>1)values=["—",values[0]];
            return Enumerable.Range(0,columns.Length).Select(i=>i<values.Length&&values[i].Length>0?values[i]:"—").ToArray();
        });
        return ReportTable(columns,columns.Select(x=>x switch{"Time"=>1.35,"Application" or "Device" or "Result"=>2,"#"=>0.25,_=>1d}).ToArray(),rows);
    }
    /// <summary>Plain lines of text as a readable list: lines ending in ':' become small headings, the rest bullets.</summary>
    internal static FrameworkElement Lines(string content,string header)
    {
        var list=new StackPanel{Margin=new Thickness(0,6,0,0)};
        int bulletIndent=-1;
        foreach(var raw in content.Replace("\r","").Split('\n'))
        {
            var line=raw.Trim();
            if(line.Length==0)continue;
            int indent=raw.Length-raw.TrimStart().Length;
            // A line indented under the previous item explains it (e.g. why a sleep state isn't available): show it as small text beneath.
            if(bulletIndent>=0&&indent>bulletIndent&&!line.EndsWith(':'))
            {
                var note=Label(line,"SubTextBrush");note.FontSize=12;note.Margin=new Thickness(20,-1,0,3);
                list.Children.Add(note);continue;
            }
            if(line.EndsWith(':'))
            {
                var head=Label(line.TrimEnd(':'),"SubTextBrush");
                head.FontWeight=FontWeights.SemiBold;head.FontSize=12;head.Margin=new Thickness(0,list.Children.Count==0?0:10,0,4);
                list.Children.Add(head);bulletIndent=-1;continue;
            }
            bulletIndent=indent;
            var row=new DockPanel{Margin=new Thickness(0,3,0,3)};
            var dot=Label("•","AccentLightBrush");dot.Margin=new Thickness(2,0,10,0);dot.VerticalAlignment=VerticalAlignment.Top;
            DockPanel.SetDock(dot,Dock.Left);
            var text=Label(line,"TextBrush");text.FontSize=13;
            row.Children.Add(dot);row.Children.Add(text);
            list.Children.Add(row);
        }
        return list;
    }
    internal static FrameworkElement ReportTable(string[] headers,double[] widths,IEnumerable<string[]> data,string empty="No readings yet."){
        var all=data.ToArray();
        if(all.Length==0)return Label(empty,"SubTextBrush");
        // Long lists: show the newest part first, the rest one click away, so pages stay short.
        const int First=20;
        if(all.Length>First){
            var host=new StackPanel();
            host.Children.Add(Table(headers,widths,all.Take(First).ToArray()));
            var more=new Button{Content=$"Show all {all.Length} rows",Margin=new Thickness(0,8,0,0),HorizontalAlignment=HorizontalAlignment.Left};
            more.Click+=(_,_)=>{bool expand=more.Tag==null;
                host.Children.RemoveAt(0);
                host.Children.Insert(0,Table(headers,widths,expand?all:all.Take(First).ToArray()));
                more.Tag=expand?"open":null;
                more.Content=expand?$"Show first {First} rows":$"Show all {all.Length} rows";};
            host.Children.Add(more);
            return host;
        }
        return Table(headers,widths,all);
    }
    static readonly System.Text.RegularExpressions.Regex HealthText=new(@"(\d+)% health \(([\d.,]+) of ([\d.,]+) Wh when new\)");
    static FrameworkElement Table(string[] headers,double[] widths,string[][] rows){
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
                string? full=null;
                if(!header){
                    value=HealthText.Replace(value,"$1% · $2 of $3 Wh");
                    // The same maker or advice on every row is noise: show it once per group.
                    if(r>1&&(headers[c] is "Hardware" or "When to review" or "Next step")&&rows[r-2][c]==row[c])value=headers[c]=="Hardware"?"":"〃";
                    if(value.Length>170){full=value;value=value[..160].TrimEnd()+"…";}
                }
                var text=Label(header?value.ToUpperInvariant():value,header?"SubTextBrush":value=="〃"?"SubTextBrush":"TextBrush");
                if(full!=null){text.ToolTip=new ToolTip{Content=new TextBlock{Text=full.Replace(" | ","\n"),TextWrapping=TextWrapping.Wrap,MaxWidth=480}};}
                text.VerticalAlignment=VerticalAlignment.Center;
                text.FontSize=header?11.5:13.5;
                text.FontWeight=header||c==0?FontWeights.SemiBold:FontWeights.Normal;
                text.Margin=new Thickness(9,header?8:11,8,header?8:11);
                System.Windows.Documents.Typography.SetNumeralAlignment(text,FontNumeralAlignment.Tabular);
                if(headers[c] is "CPU" or "RAM" or "Temp" or "Network" or "Added delay" or "Count" or "Reading" or "Power" or "Size" or "Duration" or "Charge" or "Wear" or "PID" or "Temperature" or "Capacity" or "Load" or "Peak" or "Average" or "Speed" or "Total" or "Free" || headers[c].EndsWith("KiB/s)") || headers[c].EndsWith("(%)"))
                    text.TextAlignment=TextAlignment.Right;
                if(!header&&headers[c]=="Status"){
                    string v=value.ToLowerInvariant();
                    var colour=v is "ok" or "healthy" or "works" or "passed" or "running" or "good"?Color.FromRgb(33,190,139)
                        :v is "not set up" or "optional" or "skipped" or "stopped"?Color.FromRgb(140,148,160)
                        :v is "unavailable" or "failed" or "error" or "bad"?Color.FromRgb(239,68,68)
                        :Color.FromRgb(238,158,48);
                    var state=new DockPanel{VerticalAlignment=VerticalAlignment.Center};
                    var dot=new Ellipse{Width=8,Height=8,Margin=new Thickness(9,0,0,0),Fill=new SolidColorBrush(colour)};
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
            var metrics=stats.GroupBy(x=>x[0]).ToDictionary(g=>g.Key,g=>g.Last()[1]);
            if(metrics.Remove("NVMe wear",out var used))metrics["Wear"]=used;
            string guidance=DriveGuidance(drive[2],metrics);
            var panel=new StackPanel();
            string identity=metrics.Remove("Volumes",out var volumes)?volumes:"Drive letters unverified";
            if(int.TryParse(metrics.GetValueOrDefault("Wear")?.TrimEnd('%'),out var wear)&&wear>=0)
                panel.Children.Add(new ProgressBar{Maximum=100,Value=Math.Max(0,100-wear),Height=7,Margin=new Thickness(0,8,0,6),ToolTip="Estimated rated endurance remaining"});
            panel.Children.Add(DriveReadings(drive,metrics,notes));
            panel.Children.Add(new Expander{Header="What do these readings mean?",HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Content=ReportTable(["Reading","How to interpret it"],[30,70],new string[][]{
                ["Status and operation","Windows health assessment and current operating state. A healthy drive can still fail."],
                ["Wear and data written","Wear estimates endurance consumed. Data written is cumulative host writes. Neither measures free space."],
                ["Spare capacity","Reserve flash blocks available to replace worn blocks."],
                ["Power cycles and hours","Times the drive powered up and total powered hours. These can differ from Windows starts and uptime."],
                ["Unsafe shutdowns","Times the controller lost power without a clean shutdown. Check sudden increases with the drive vendor."],
                ["SMART flags and errors","Critical warning bits and unrecovered errors. Back up and investigate nonzero readings. A dash means unavailable."],
                ["Interface and firmware","Connection type and the version of the drive's internal software."]})});
            Card(identity+"   /   "+drive[0],guidance,panel);
        }
    }
    internal static string DriveGuidance(string health,Dictionary<string,string> stats){
        bool Nonzero(string k)=>stats.TryGetValue(k,out var val)&&val.Any(c=>c is >='1' and <='9');
        if(Nonzero("SMART flags")||Nonzero("Media errors")||Nonzero("Uncorrected read errors")||Nonzero("Uncorrected write errors")||health is "Warning" or "Unhealthy")
            return "Back up now and check the drive with its manufacturer utility. Plan replacement if warnings persist or errors increase.";
        if(!int.TryParse(stats.GetValueOrDefault("Wear")?.TrimEnd('%'),out int wear)||wear<0)
            return "No usable wear estimate. Check the manufacturer utility for endurance information.";
        if(wear>=100)return "Rated endurance used. Verify backups and plan replacement soon. The drive may continue operating.";
        if(wear>=90)return "Approaching rated endurance. Budget for replacement and verify backups.";
        return $"About {100-wear}% of rated endurance remains by reported wear. Keep backups. Wear cannot predict a failure date.";
    }
    internal static Grid DriveReadings(string[] drive,Dictionary<string,string> stats,List<string> notes)
    {
        var grid=new Grid{UseLayoutRounding=true,Margin=new Thickness(0,8,0,0)};
        var fields=new List<(string Name,string Value)>{
            ("Type",drive[1]),("Status",drive[2]),("Operation",drive[3]),
            ("Temperature",stats.GetValueOrDefault("Temperature","—")),
            ("Wear",stats.GetValueOrDefault("Wear","—"))};
        var extra=new[]{"Capacity","Interface","Firmware","Power cycles","Power-on time","Unsafe shutdowns","Media errors","Spare capacity","Data written","SMART flags","Uncorrected read errors","Uncorrected write errors"};
        if(extra.Any(stats.ContainsKey))
            foreach(var key in extra)fields.Add((key,stats.GetValueOrDefault(key,"—")));
        foreach(var pair in stats.Where(p=>fields.All(f=>f.Name!=p.Key)))fields.Add((pair.Key,pair.Value));
        foreach(var (name,value) in fields)
        {
            var tile=new StackPanel{Margin=new Thickness(0,6,12,10)};
            var title=Label(name,"SubTextBrush");
            title.FontSize=13;
            title.Margin=new Thickness(0,0,0,4);
            tile.Children.Add(title);
            var text=Label(string.IsNullOrWhiteSpace(value)?"—":value);
            text.Margin=new Thickness(0);
            text.FontWeight=FontWeights.SemiBold;
            text.FontSize=17;
            if(name=="Unsafe shutdowns")text.ToolTip="Controller-reported power losses. This count alone cannot predict drive life.";
            if(name=="SMART flags")text.ToolTip="Zero means no NVMe critical warning flags were reported.";
            if(name=="Power cycles"&&value!="—")text.ToolTip="Number of times the drive powered on.";
            if(value=="—")text.ToolTip="Windows did not report this value.";
            System.Windows.Documents.Typography.SetNumeralAlignment(text,FontNumeralAlignment.Tabular);
            var line=new DockPanel();
            if(name=="Status")
            {
                bool ok=value is "Healthy" or "OK";
                line.Children.Add(new Ellipse{Width=8,Height=8,Margin=new Thickness(0,0,7,0),
                    Fill=new SolidColorBrush(ok?Color.FromRgb(33,190,139):Color.FromRgb(238,158,48))});
            }
            line.Children.Add(text);
            tile.Children.Add(line);
            grid.Children.Add(tile);
        }
        var footer=new StackPanel();
        foreach(var note in notes)footer.Children.Add(Label(note,"WarnBrush"));
        grid.Children.Add(footer);
        void Fit(double width)
        {
            int columns=width>=740?5:width>=470?3:width>=300?2:1;
            if(grid.ColumnDefinitions.Count==columns)return;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for(int i=0;i<columns;i++)grid.ColumnDefinitions.Add(new ColumnDefinition());
            int rows=(fields.Count+columns-1)/columns;
            for(int i=0;i<=rows;i++)grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            for(int i=0;i<fields.Count;i++)
            {
                Grid.SetColumn(grid.Children[i],i%columns);
                Grid.SetRow(grid.Children[i],i/columns);
            }
            Grid.SetRow(footer,rows);
            Grid.SetColumnSpan(footer,columns);
        }
        Fit(0);
        grid.SizeChanged+=(_,e)=>Fit(e.NewSize.Width);
        return grid;
    }
    void Card(string title,string detail="",UIElement? control=null,Panel? target=null,string help="")
    {
        var stack=new StackPanel();
        var h=Label(title,"AccentLightBrush");h.FontWeight=FontWeights.SemiBold;h.FontSize=16;
        if(help.Length>0){var line=new DockPanel();var q=HelpIcon(help);DockPanel.SetDock(q,Dock.Left);h.Margin=new Thickness(0,3,8,5);line.Children.Add(h);DockPanel.SetDock(h,Dock.Left);line.Children.Add(q);stack.Children.Add(line);}
        else stack.Children.Add(h);
        if(detail.Length>0)stack.Children.Add(detail.Contains('\n')?Lines(detail,"Details"):Secondary(detail));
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
        if(title=="Performance timeline"){timeline.Clear();live.Interval=TimeSpan.FromSeconds(2);}
        else live.Interval=TimeSpan.FromSeconds(5);
        current=title;syncLive();actions.Children.Clear();body.Children.Clear();scroll.ScrollToTop();status.Text="";
        var info=title switch{
            "App updates"=>"WinGet community source. Review exact versions before installing. Some apps, pins and unknown versions may be absent.",
            "Built-in apps"=>"Optional Store apps for this account only. No framework, driver or system component removal.",
            "Shader caches"=>"Close games first. Rebuilding shaders can make the next launch slower.",
            "What woke my PC?"=>"Windows wake events and timers. Current blockers may differ from last night's blockers.",
            "Sleep options"=>"Power settings apply to the active plan. Disabling hibernation also affects Fast Startup.",
            "Charger detective"=>"Review AC changes and battery drain while connected. Power source changes can have several causes.",
            "Compatibility"=>"What works on this PC, what is missing and why. Sensors come from the built-in library; PawnIO unlocks CPU readings.",
            "Cooling health"=>"Weekly comparisons at similar CPU use, temperature, fan mode and power source. This cannot diagnose thermal paste.",
            "SSD health"=>"Windows storage health and supported reliability counters. Temperature in degrees C, wear in percent used.",
            "USB monitor"=>"Connected USB devices and sampled changes. Windows may omit wattage and connections shorter than 20 seconds.",
            "Bluetooth diagnostics"=>"Local device status and recent Windows Bluetooth events. Refresh after a dropout.",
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
        if(title=="Compatibility")ButtonFor(actions,"Export report",ExportReport,"\uEDE1");
        if(title is "Performance timeline" or "Boot tracker" or "Crash detective" or "Change history" or "Cooling health" or "SSD health" or "USB monitor"
            or "What woke my PC?" or "Charger detective" or "Wi-Fi doctor" or "Bluetooth diagnostics" or "Camera & microphone" or "Sleep options")
            actions.Children.Add(ReportExport.Button(title,()=>body));
        if(title=="Camera & microphone")ButtonFor(actions,S.AccessAlerts?"Stop alerts":"Enable alerts",()=>{
            if(Ask(S.AccessAlerts?"Stop monitoring and retain recorded alerts?":"Check Windows camera and microphone use every 5 seconds, show tray alerts with app names and keep 200 recent changes locally?"))
            {S.AccessAlerts=!S.AccessAlerts;S.Save();Observations.Configure();Select(title);}
            return Task.CompletedTask;
        },"\uEA8F");
        if(title=="App updates")UpdatesCached();
        else if(title is "Shader caches" or "Built-in apps" or "Wi-Fi doctor"){
            Card("Ready when you are",title switch{
                "App updates"=>"Press “Check for updates” to list apps that have a newer version. Nothing is installed until you choose.",
                "Shader caches"=>"Press “Review caches” to see how much space game shader caches use.",
                "Built-in apps"=>"Press “Refresh” to list the optional Store apps on this account.",
                "Wi-Fi doctor"=>"Press “Check Wi-Fi” for signal, speed and DNS checks, or “Test connection” for a ping test.",
                _=>"Press the button above to start."});
            if(title=="Wi-Fi doctor"){historyCard=null;ConnectionHistoryCard();}
        }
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
            case "Bluetooth diagnostics":await BluetoothReport();break;
            case "Wi-Fi doctor":
                var (wireless,drops)=await Task.Run(Wifi);
                if(wireless.Contains("ms-settings:privacy-location",StringComparison.OrdinalIgnoreCase)||wireless.Contains("location permission",StringComparison.OrdinalIgnoreCase)&&!wireless.Contains("Signal",StringComparison.OrdinalIgnoreCase)&&!wireless.Contains("Automatic advice")||wireless.Contains("WlanQueryInterface returns error 5")){
                    var panel=new WrapPanel();
                    ButtonFor(panel,"Open location settings",()=>{
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:privacy-location"){UseShellExecute=true});
                        return Task.CompletedTask;
                    },"\uE713");
                    Card("Location access required","FusionDeck is a desktop app and may have no individual switch. In Privacy & security > Location, check Location services and desktop app access if available. Select Check Wi-Fi again. Test connection also works without a channel scan.",panel);
                }else WirelessReport(wireless);
                await WirelessPower();
                Card("Recent disconnections",control:DropRows(drops));
                historyCard=null;ConnectionHistoryCard();
                break;
            case "Camera & microphone":await AccessReport();break;
            case "Sleep options":await SleepOptions();break;
            case "Smart gaming mode":await Games();break;
            case "Change history":Changes();break;
            case "Compatibility":await Compatibility();break;
            default:await Diagnostics();break;
        }
        if(body.Children.Count==0)Card("No readings available","Windows did not supply data for this check.");
    }
}
