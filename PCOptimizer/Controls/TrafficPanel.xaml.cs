using System.IO;
using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCOptimizer.Services;
using PCOptimizer.Helpers;
namespace PCOptimizer.Controls;
public partial class TrafficPanel:UserControl
{
    CancellationTokenSource? monitor,download;
    int limit=1024;
    const string AllApps="All apps (total)";
    (DateTime From,DateTime To)? custom;
    DateTime lastRange=DateTime.MinValue;
    public TrafficPanel(){
        InitializeComponent();
        Loaded+=(_,_)=>{_=ListUploads();RefreshLimits();RefreshRows();};
        Unloaded+=(_,_)=>ticker.Stop();
        DisplayTimer.Bind(this, ticker);
        ticker.Tick+=(_,_)=>RefreshRows();
        try{history=System.Text.Json.JsonSerializer.Deserialize<List<Sample>>(File.ReadAllText(historyPath))??[];}catch{}
        // earlier versions kept only raw samples: start the 7-day minute totals from them once
        try{TrafficHistory.Backfill(history.Select(h=>(h.At,h.Rows)).ToList());}catch{}
        RangeActions.Children.Insert(0,ReportExport.Button("Live traffic",()=>RangeCard));
        RangePlot.Picked+=PickedTime;
        SetLive(false);
        UpdateChoices();
        RefreshRange();
        Unloaded+=(_,_)=>{monitor?.Cancel();download?.Cancel();TrafficHistory.Save(force:true);};
    }
    string? SelectedProcess=>HistoryApp.SelectedItem is string s&&s!=AllApps?s:null;
    void SetLive(bool on){
        Watch.Content=on?"Stop monitor":"Start monitor";
        if(on)Watch.ClearValue(StyleProperty);else Watch.SetResourceReference(StyleProperty,"Primary");
        LiveState.Content=ListUi.StatePill(on,"Live","Stopped");
        if(!on){LiveDown.Text=LiveUp.Text="–";}
    }
    async void Monitor(object s,RoutedEventArgs e){
        if(monitor!=null){monitor.Cancel();return;}
        using var source=monitor=new CancellationTokenSource();
        SetLive(true);
        Note.Text="Sampling connections...";
        using var traffic=new AppTraffic();
        DateTime? previous=null;
        try{
            while(true){
                var rows=await Task.Run(traffic.Sample,source.Token);
                source.Token.ThrowIfCancellationRequested();
                Bars.Children.Clear();
                var at=DateTime.Now;
                history.Add(new(at,Snapshot(rows.OrderByDescending(x=>Compare.SelectedItems.Contains(x.Name)),SelectedProcess)));
                if(history.Count>1200)history.RemoveRange(0,history.Count-1200);
                // bytes = speed × time since the previous reading of this run (the first reading has no earlier one)
                TrafficHistory.Add(at,rows,previous is {} p?(at-p).TotalSeconds:0);
                previous=at;
                TrafficHistory.Save();
                liveRows=rows;
                LiveDown.Text=TrafficHistory.Speed(rows.Sum(r=>r.Down));
                LiveUp.Text=TrafficHistory.Speed(rows.Sum(r=>r.Up));
                UpdateChoices();
                ShowRates();
                if(custom==null&&DateTime.Now-lastRange>TimeSpan.FromSeconds(5))RefreshRange();
                await Task.Delay(1500,source.Token);
            }
        }catch(OperationCanceledException){Note.Text="Stopped";}catch(Exception ex){Note.Text=ex.Message;}
        finally{Save();TrafficHistory.Save(force:true);liveRows=[];Bars.Children.Clear();monitor=null;SetLive(false);RefreshRange();}
    }
    List<AppTraffic.Rate> liveRows=[];
    internal static AppTraffic.Rate[] Snapshot(IEnumerable<AppTraffic.Rate> rows,string? selected)=>
        rows.OrderByDescending(row=>row.Name==selected).Take(64).ToArray();
    internal static AppTraffic.Rate[] VisibleRates(IEnumerable<AppTraffic.Rate> rows,string? selected,bool top)=>
        top?rows.Where(r=>r.Down+r.Up>=0.05).OrderByDescending(r=>r.Down+r.Up).Take(8).ToArray():
        rows.Where(r=>r.Name==selected).ToArray();
    void ScopeChanged(object sender,SelectionChangedEventArgs e){
        if(Compare!=null)Compare.Visibility=Scope.SelectedIndex==2?Visibility.Visible:Visibility.Collapsed;
        ShowRates();
    }
    void ClearSearch(object sender,RoutedEventArgs e)=>ProcessFilter.Clear();
    void ClearCompared(object sender,RoutedEventArgs e)=>Compare.UnselectAll();
    void FilterProcesses(object sender,TextChangedEventArgs e)=>ApplySearch();
    void ApplySearch(){
        if(Compare==null || ProcessFilter==null)return;
        var query=ProcessFilter.Text.Trim();
        var style=new Style(typeof(ListBoxItem),baseCompareStyle??=Compare.ItemContainerStyle);
        if(query.Length>0)style.Setters.Add(new Setter(VisibilityProperty,new System.Windows.Data.Binding{
            Converter=new MatchName(query)}));
        Compare.ItemContainerStyle=style;
    }
    Style? baseCompareStyle;
    sealed class MatchName(string query):System.Windows.Data.IValueConverter{
        public object Convert(object value,Type target,object parameter,System.Globalization.CultureInfo culture)=>
            value is string name && name.Contains(query,StringComparison.OrdinalIgnoreCase)?Visibility.Visible:Visibility.Collapsed;
        public object ConvertBack(object value,Type target,object parameter,System.Globalization.CultureInfo culture)=>throw new NotSupportedException();
    }
    void ShowRates(){
        if(Bars==null||monitor==null)return;
        Bars.Children.Clear();
        // "All apps" in the chart: the single-process view shows the busiest apps instead
        bool top=Scope.SelectedIndex==1||Scope.SelectedIndex==0&&SelectedProcess==null;
        bool multi=Scope.SelectedIndex==2;
        var rows=multi?liveRows.Where(x=>Compare.SelectedItems.Contains(x.Name)).OrderByDescending(x=>x.Down+x.Up).ToArray():VisibleRates(liveRows,SelectedProcess,top);
        Note.Text=multi?$"Select processes above. {rows.Length} of {Compare.SelectedItems.Count} selected IDs have live samples. Graph follows the chart selection.":top?(rows.Length==0?"Waiting for active TCP traffic.":"Apps ranked by current transfer rate."):
            rows.Length==0?"No current TCP sample for this process. Choose another process to view its live speed.":"The chart and live speed show the same process. Apps can use several process IDs.";
        if(rows.Length==0)return;
        var ordered=SpeedOrder.SelectedIndex switch{
            1=>rows.OrderByDescending(x=>x.Down),
            2=>rows.OrderByDescending(x=>x.Up),
            3=>rows.OrderBy(x=>x.Name),
            _=>rows.OrderByDescending(x=>x.Down+x.Up)};
        Bars.Children.Add(Views.ToolkitView.ReportTable(
            ["Process / PID","Down (KiB/s)","Up (KiB/s)","Total (KiB/s)"],[43,19,19,19],
            ordered.Select(r=>new[]{r.Name,$"{r.Down:N1}",$"{r.Up:N1}",$"{r.Down+r.Up:N1}"})));
    }
    internal record Sample(DateTime At,AppTraffic.Rate[] Rows){
        [System.Text.Json.Serialization.JsonIgnore] public string Stamp=>$"{At:yyyy-MM-dd HH:mm:ss}    ·    {Rows.Length} processes";
    }
    void Inspect(object sender,SelectionChangedEventArgs e){
        if(AtTime==null)return;
        AtTime.Content=Moment.SelectedItem is Sample m?Views.ToolkitView.ReportTable(
            ["Process · PID","Down (KiB/s)","Up (KiB/s)"],[48,26,26],
            m.Rows.OrderByDescending(x=>x.Down+x.Up).Select(x=>new[]{x.Name,$"{x.Down:N1}",$"{x.Up:N1}"}),"No TCP activity recorded."):"Select a recorded sample.";
    }
    void CompareChanged(object sender,SelectionChangedEventArgs e)=>ShowRates();
    List<Sample> history=[];
    readonly string historyPath=Path.Combine(AppSettings.Folder,"Traffic.json");
    void Save(){
        try{
            Directory.CreateDirectory(AppSettings.Folder);
            File.WriteAllText(historyPath+".tmp",System.Text.Json.JsonSerializer.Serialize(history));
            File.Move(historyPath+".tmp",historyPath,true);
        }catch(Exception ex){Note.Text=ex.Message;}
    }
    void ClearHistory(object s,RoutedEventArgs e){
        if(!Confirm("Clear all saved traffic history on this PC (recent samples and the 7-day totals) for every app?"))return;
        history.Clear();Save();TrafficHistory.Clear();Moment.Items.Clear();UpdateChoices();ShowRates();RefreshRange();
    }
    void UpdateChoices(){
        var choices=liveRows.Concat(history.AsEnumerable().Reverse().SelectMany(h=>h.Rows)).Select(r=>r.Name).Distinct().ToArray();
        if(history.Count==0){Moment.Items.Clear();AtTime.Content="No recorded samples.";}
        else if(Moment.Items.Count==0){foreach(var sample in history.AsEnumerable().Reverse())Moment.Items.Add(sample);Moment.SelectedIndex=0;}
        else if(!ReferenceEquals(Moment.Items[0],history[^1])){
            Moment.Items.Insert(0,history[^1]);
            while(Moment.Items.Count>history.Count)Moment.Items.RemoveAt(Moment.Items.Count-1);
        }
        var old=HistoryApp.SelectedItem as string;
        if(HistoryApp.ItemsSource is not string[] prev||!choices.Order().SequenceEqual(prev.Skip(1).Order())){
            var selected=Compare.SelectedItems.Cast<string>().ToArray();
            Compare.ItemsSource=choices.Order().ToArray();
            foreach(var id in selected.Intersect(choices))Compare.SelectedItems.Add(id);
            var items=new[]{AllApps}.Concat(choices).ToArray();
            HistoryApp.ItemsSource=items;
            HistoryApp.SelectedItem=old!=null&&items.Contains(old)?old:AllApps;
        }
    }
    void Graph(object s,SelectionChangedEventArgs e){RefreshRange();ShowRates();}

    // ---- time range: chart, totals and per-app breakdown ----

    (DateTime From,DateTime To) CurrentRange(){
        var now=DateTime.Now;
        return Range.SelectedIndex switch{
            0=>(now.AddMinutes(-15),now),2=>(now.AddHours(-6),now),3=>(now.AddDays(-1),now),4=>(now.AddDays(-7),now),
            5 when custom is {} c=>c,_=>(now.AddHours(-1),now)};
    }
    void RangeChanged(object s,SelectionChangedEventArgs e){
        if(CustomRange==null)return;
        bool isCustom=Range.SelectedIndex==5;
        CustomRange.Visibility=isCustom?Visibility.Visible:Visibility.Collapsed;
        if(isCustom){FillDays();if(custom==null){RangeNote.Text="Choose the start and end, then press Show.";return;}}
        else custom=null;
        RefreshRange();
    }
    void FillDays(){
        var days=TrafficHistory.Days();
        if(!days.Contains(DateTime.Today))days.Insert(0,DateTime.Today);
        foreach(var box in new[]{FromDay,ToDay}){
            var keep=(box.SelectedItem as ComboBoxItem)?.Tag;
            box.Items.Clear();
            foreach(var d in days)box.Items.Add(new ComboBoxItem{Tag=d,Content=d==DateTime.Today?"Today":d==DateTime.Today.AddDays(-1)?"Yesterday":d.ToString("ddd d MMM")});
            box.SelectedItem=box.Items.Cast<ComboBoxItem>().FirstOrDefault(i=>Equals(i.Tag,keep))??box.Items[0];
        }
    }
    static bool ParseTime(string text,out TimeSpan time)=>
        TimeSpan.TryParseExact(text.Trim(),[@"h\:mm",@"hh\:mm",@"h\.mm",@"hh\.mm"],System.Globalization.CultureInfo.InvariantCulture,out time)&&time<TimeSpan.FromDays(1);
    void ShowCustom(object s,RoutedEventArgs e){
        if(FromDay.SelectedItem is not ComboBoxItem{Tag:DateTime fd}||ToDay.SelectedItem is not ComboBoxItem{Tag:DateTime td})return;
        if(!ParseTime(FromTime.Text,out var ft)||!ParseTime(ToTime.Text,out var tt)){Warn("Type the times as hours:minutes, for example 09:30 or 18:05.");return;}
        var from=fd+ft;var to=td+tt;
        if(to<=from){Warn("The end must be after the start.");return;}
        custom=(from,to);RefreshRange();
    }
    void Warn(string text){RangeNote.Text=text;RangeNote.SetResourceReference(TextBlock.ForegroundProperty,"WarnBrush");}
    void RefreshRange(){
        if(RangePlot==null||Range.SelectedIndex==5&&custom==null)return;
        lastRange=DateTime.Now;
        var (from,to)=CurrentRange();
        string? proc=SelectedProcess;
        var span=to-from;
        // short ranges: every raw reading (about one every 1.5 s); longer ranges: per-minute totals
        var raw=span<=TimeSpan.FromHours(1)?history.Where(h=>h.At>=from&&h.At<=to).ToList():[];
        List<TrafficHistory.Point> points;TimeSpan gap;
        if(raw.Count>1){
            points=raw.Select(h=>{
                if(proc==null)return new TrafficHistory.Point(h.At,h.Rows.Sum(r=>r.Down),h.Rows.Sum(r=>r.Up));
                var r=h.Rows.FirstOrDefault(x=>x.Name==proc);
                return new TrafficHistory.Point(h.At,r?.Down??0,r?.Up??0);
            }).ToList();
            gap=TimeSpan.FromSeconds(8);
        }else{
            points=TrafficHistory.Series(proc,from,to);
            gap=TimeSpan.FromMinutes(Math.Max(1,Math.Ceiling(span.TotalMinutes/240))*1.5);
        }
        RangePlot.Show(points,from,to,gap);
        var sum=TrafficHistory.Summarize(from,to);
        ShowTiles(sum);
        RangeNote.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
        string when=from.Date==to.Date?$"{from:ddd d MMM, HH:mm} – {to:HH:mm}":$"{from:ddd d MMM HH:mm} – {to:ddd d MMM HH:mm}";
        RangeNote.Text=sum.Samples==0?$"{when}   ·   nothing recorded. Start the monitor to record traffic."
            :$"{when}   ·   estimated from {sum.Samples:N0} samples   ·   {Format.Duration(TimeSpan.FromSeconds(sum.SecondsCovered))} recorded";
        HistoryStatus.Text=proc==null?"Chart: all apps together.":$"Chart: {proc}.";
        if(sum.Samples>0&&sum.SecondsCovered<span.TotalSeconds*0.5)HistoryStatus.Text+="   Gaps are times the monitor was not running.";
        ShowApps(sum);
    }
    void ShowTiles(TrafficHistory.Summary sum){
        Tiles.Children.Clear();
        Tiles.Children.Add(Tile("Downloaded",TrafficHistory.Size(sum.DownKiB),"AccentLightBrush",sum.Samples>0?"total, all apps":""));
        Tiles.Children.Add(Tile("Uploaded",TrafficHistory.Size(sum.UpKiB),"WarnBrush",sum.Samples>0?"total, all apps":""));
        Tiles.Children.Add(Tile("Peak download",TrafficHistory.Speed(sum.PeakDown),"TextBrush",sum.PeakDownAt is {} a?$"at {a:HH:mm}"+(sum.To-sum.From>TimeSpan.FromDays(1)?$" {a:ddd}":""):""));
        Tiles.Children.Add(Tile("Peak upload",TrafficHistory.Speed(sum.PeakUp),"TextBrush",sum.PeakUpAt is {} b?$"at {b:HH:mm}"+(sum.To-sum.From>TimeSpan.FromDays(1)?$" {b:ddd}":""):""));
    }
    static Border Tile(string label,string value,string brush,string note){
        var p=new StackPanel();
        var l=new TextBlock{Text=label,FontSize=12.5};l.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");p.Children.Add(l);
        var v=new TextBlock{Text=value,FontSize=21,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,2,0,0)};v.SetResourceReference(TextBlock.ForegroundProperty,brush);p.Children.Add(v);
        if(note.Length>0){var n=new TextBlock{Text=note,FontSize=11.5};n.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");p.Children.Add(n);}
        var b=new Border{Child=p,CornerRadius=new CornerRadius(10),Padding=new Thickness(12,9,12,9),Margin=new Thickness(0,0,8,0),BorderThickness=new Thickness(1)};
        b.SetResourceReference(Border.BackgroundProperty,"InputBrush");b.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        return b;
    }
    static Grid Columns(){
        var g=new Grid();
        foreach(var w in new[]{new GridLength(44),new GridLength(1,GridUnitType.Star),new GridLength(110),new GridLength(110),new GridLength(150)})
            g.ColumnDefinitions.Add(new ColumnDefinition{Width=w});
        return g;
    }
    void ShowApps(TrafficHistory.Summary sum){
        AppHeader.Children.Clear();AppTotals.Children.Clear();
        if(sum.Apps.Count==0){AppHeader.Visibility=Visibility.Collapsed;return;}
        AppHeader.Visibility=Visibility.Visible;
        void Head(string text,int col,bool right=false){var t=ListUi.ColumnTitle(text);if(right)t.HorizontalAlignment=HorizontalAlignment.Right;t.Margin=new Thickness(right?0:0,0,right?14:0,0);Grid.SetColumn(t,col);AppHeader.Children.Add(t);}
        Head("App",1);Head("Downloaded",2,true);Head("Uploaded",3,true);Head("Share",4);
        double all=Math.Max(1e-9,sum.DownKiB+sum.UpKiB);
        string? selectedApp=SelectedProcess is {} sp?TrafficHistory.AppOf(sp):null;
        foreach(var (a,i) in sum.Apps.Take(25).Select((a,i)=>(a,i))){
            var g=Columns();
            var icon=ListUi.Letter(a.App,30);icon.HorizontalAlignment=HorizontalAlignment.Left;g.Children.Add(icon);
            var name=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var line=new WrapPanel();
            line.Children.Add(new TextBlock{Text=a.App,FontSize=13.5,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center});
            if(i==0&&sum.Apps.Count>1)line.Children.Add(ListUi.Pill("Most data",ListUi.Tone.Accent,11));
            double avgUp=sum.SecondsCovered>0?a.UpKiB/sum.SecondsCovered:0;
            bool bigUpload=a.UpKiB>50*1024&&a.UpKiB>a.DownKiB;
            bool spike=a.PeakUp>=5*1024&&a.PeakUp>20*Math.Max(avgUp,1);
            if(bigUpload)line.Children.Add(ListUi.Pill("Large upload",ListUi.Tone.Warn,11));
            else if(spike)line.Children.Add(ListUi.Pill($"Upload burst {TrafficHistory.Speed(a.PeakUp)}",ListUi.Tone.Warn,11));
            name.Children.Add(line);
            var procs=new TextBlock{FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis,
                Text=a.Processes.Length==1?(a.Processes[0].Contains(" · ")?"Process ID "+a.Processes[0].Split(" · ").Last():a.Processes[0]):$"{a.Processes.Length} process IDs"};
            procs.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");name.Children.Add(procs);
            Grid.SetColumn(name,1);g.Children.Add(name);
            TextBlock Value(string text,string brush,int col){var t=new TextBlock{Text=text,FontSize=13.5,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,14,0)};t.SetResourceReference(TextBlock.ForegroundProperty,brush);Grid.SetColumn(t,col);return t;}
            g.Children.Add(Value(TrafficHistory.Size(a.DownKiB),"AccentLightBrush",2));
            g.Children.Add(Value(TrafficHistory.Size(a.UpKiB),"WarnBrush",3));
            double share=a.Total/all;
            var bar=new Grid{VerticalAlignment=VerticalAlignment.Center};
            bar.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            bar.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(40)});
            var track=new Border{Height=6,CornerRadius=new CornerRadius(3),VerticalAlignment=VerticalAlignment.Center};track.SetResourceReference(Border.BackgroundProperty,"InputBrush");
            var fill=new Border{Height=6,CornerRadius=new CornerRadius(3),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center};fill.SetResourceReference(Border.BackgroundProperty,"AccentBrush");
            var inner=new Grid();inner.Children.Add(track);inner.Children.Add(fill);
            inner.SizeChanged+=(_,e)=>fill.Width=Math.Max(3,e.NewSize.Width*share);
            bar.Children.Add(inner);
            var pct=new TextBlock{Text=$"{share*100:0}%",FontSize=12.5,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};pct.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
            Grid.SetColumn(pct,1);bar.Children.Add(pct);
            Grid.SetColumn(bar,4);g.Children.Add(bar);
            var row=new Border{Child=g,Padding=new Thickness(6,7,6,7),BorderThickness=new Thickness(0,1,0,0),Cursor=System.Windows.Input.Cursors.Hand,Background=Brushes.Transparent,
                ToolTip=a.Processes.Length==1?"Show this app in the chart":"Show the busiest process of this app in the chart"};
            row.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
            row.MouseEnter+=(_,_)=>{if(row.Tag is not "on")row.SetResourceReference(Border.BackgroundProperty,"CardHoverBrush");};
            row.MouseLeave+=(_,_)=>{if(row.Tag is not "on")row.Background=Brushes.Transparent;};
            var app=a;
            row.MouseLeftButtonUp+=(_,_)=>{
                // the chart follows one process: pick this app's busiest one that the chart list knows
                var items=HistoryApp.ItemsSource as string[]??[];
                var pick=app.Processes.FirstOrDefault(p=>items.Contains(p));
                HistoryApp.SelectedItem=pick??AllApps;
            };
            if(selectedApp==a.App){row.Tag="on";ListUi.MarkActive(row,true);row.CornerRadius=new CornerRadius(8);}
            AppTotals.Children.Add(row);
        }
        if(sum.Apps.Count>25){
            var more=new TextBlock{Text=$"+ {sum.Apps.Count-25} more apps with less traffic",FontSize=12.5,Margin=new Thickness(50,6,0,0)};
            more.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");AppTotals.Children.Add(more);
        }
    }
    void PickedTime(DateTime at){
        // a recent raw reading close to the clicked time: open it in the inspector; otherwise that minute's totals
        var near=history.Count==0?null:history.MinBy(h=>Math.Abs((h.At-at).TotalSeconds));
        InspectBox.IsExpanded=true;
        if(near!=null&&Math.Abs((near.At-at).TotalSeconds)<=30){Moment.SelectedItem=near;return;}
        var start=new DateTime(at.Year,at.Month,at.Day,at.Hour,at.Minute,0);
        var span=CurrentRange().To-CurrentRange().From;
        var width=TimeSpan.FromMinutes(Math.Max(1,Math.Ceiling(span.TotalMinutes/240)));
        var sum=TrafficHistory.Summarize(start-width/2,start+width/2+TimeSpan.FromMinutes(1));
        Moment.SelectedItem=null;
        AtTime.Content=Views.ToolkitView.ReportTable(["App","Downloaded","Uploaded"],[48,26,26],
            sum.Apps.Select(x=>new[]{x.App,TrafficHistory.Size(x.DownKiB),TrafficHistory.Size(x.UpKiB)}),$"No traffic recorded around {at:HH:mm}.");
    }
    static readonly SemaphoreSlim UploadGate=new(1,1);
    const string Policies="Get-NetQosPolicy -PolicyStore ActiveStore | Where-Object Name -like 'PCOptimizer-Upload-*'";
    static Task<Helpers.CommandResult> PowerShell(string script,int timeout){
        var encoded=Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(
            "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; "+script));
        return Task.Run(()=>Helpers.ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
            "-NoProfile -NonInteractive -EncodedCommand "+encoded,timeout));
    }
    static async Task<bool> CleanPolicies(){
        var watch=Stopwatch.StartNew();
        if(!await UploadGate.WaitAsync(4500).ConfigureAwait(false))return false;
        try{
            int remaining=4800-(int)watch.ElapsedMilliseconds;
            if(remaining<=0)return false;
            var result=await PowerShell(Policies+" | Remove-NetQosPolicy -PolicyStore ActiveStore -Confirm:$false; if("+Policies+"){throw 'Rules remain'}",remaining).ConfigureAwait(false);
            return result.ExitCode==0;
        }finally{UploadGate.Release();}
    }
    internal static async Task<bool> RemoveUploadCaps(){
        try{
            if(await CleanPolicies().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false))return true;
        }catch(Exception){ /* Report failure without blocking shutdown on the dispatcher. */ }
        _ = Application.Current?.Dispatcher.InvokeAsync(()=>ActivityLog.Add("App bandwidth","Could not verify removal of upload limits. Check App bandwidth or restart Windows."));
        return false;
    }
    sealed record UploadRow(string Name,string AppPathNameMatchCondition,long ThrottleRateAction);
    int refreshId;
    async Task ListUploads(){
        int id=++refreshId;
        ActiveUploads.Children.Clear();
        ActiveUploads.Children.Add(new TextBlock{Text="Checking Windows policies ..."});
        try{
            await UploadGate.WaitAsync();
            // Wait for primary startup cleanup, but a read must never delay exit cleanup.
            UploadGate.Release();
            var result=await PowerShell("$items=@("+Policies+" | Select-Object Name,AppPathNameMatchCondition,ThrottleRateAction); ConvertTo-Json -InputObject $items -Compress",5000);
            if(result.ExitCode!=0)throw new IOException();
            var rows=System.Text.Json.JsonSerializer.Deserialize<UploadRow[]>(result.Output.Trim().TrimStart('\uFEFF'))??[];
            if(id!=refreshId)return;
            ActiveUploads.Children.Clear();
            if(rows.Length==0)ActiveUploads.Children.Add(new TextBlock{Text="No active upload limits."});
            foreach(var row in rows){
                var panel=new DockPanel{Margin=new Thickness(0,3,0,3)};
                var remove=new Button{Content="Remove",Tag=row};
                remove.Click+=Upload;
                DockPanel.SetDock(remove,Dock.Right);
                panel.Children.Add(remove);
                panel.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,Text=$"{row.AppPathNameMatchCondition}   /   {row.ThrottleRateAction/1000000d:N2} Mbps"});
                ActiveUploads.Children.Add(panel);
            }
        }catch{
            if(id!=refreshId)return;
            ActiveUploads.Children.Clear();
            ActiveUploads.Children.Add(new TextBlock{Text="Could not read Windows upload limits."});
        }
    }
    string? uploadFile;
    void PickUpload(object sender,RoutedEventArgs e){
        var d=new Microsoft.Win32.OpenFileDialog{Filter="Applications|*.exe",CheckFileExists=true};
        if(d.ShowDialog()==true){uploadFile=d.FileName;UploadInfo.Text=uploadFile;Cap.IsEnabled=Uncap.IsEnabled=true;}
    }
    internal static string UploadScript(string path,int speed,bool remove){
        if(!Path.IsPathFullyQualified(path)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||speed is <1 or >10000)throw new ArgumentException("Invalid app or speed.");
        string key="PCOptimizer-Upload-"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..24];
        string script="$ErrorActionPreference='Stop'; $name='"+key+"'; $rule=Get-NetQosPolicy -PolicyStore ActiveStore | Where-Object Name -eq $name; ";
        if(remove)return script+"if($rule){Remove-NetQosPolicy -Name $name -PolicyStore ActiveStore -Confirm:$false; 'Limit removed.'}else{'No matching limit.'}";
        return script+"$rate="+(speed*1000000L)+"; if($rule){Set-NetQosPolicy -Name $name -PolicyStore ActiveStore -ThrottleRateActionBitsPerSecond $rate -Confirm:$false | Out-Null}else{New-NetQosPolicy -Name $name -PolicyStore ActiveStore -AppPathNameMatchCondition ([Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('"+Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(path))+"'))) -ThrottleRateActionBitsPerSecond $rate -NetworkProfile All -Confirm:$false | Out-Null}; if(!(Get-NetQosPolicy -Name $name -PolicyStore ActiveStore)){throw 'Policy unavailable'}; 'Windows accepted the upload limit of "+speed+" Mbps.'";
    }
    async void Upload(object sender,RoutedEventArgs e){
        var row=(sender as Button)?.Tag as UploadRow;
        if((row?.AppPathNameMatchCondition??uploadFile) is not {} file)return;
        bool remove=sender==Uncap||row!=null;
        int speed=1;
        if(!remove&&(!int.TryParse(UploadSpeed.Text,out speed)||speed is <1 or >10000)){UploadInfo.Text="Enter 1 to 10000 Mbps.";return;}
        var question=remove?$"Remove the upload limit for {file}?":$"Limit uploads for {file} to {speed} Mbps? FusionDeck removes this temporary policy on exit or at the next launch after a crash.";
        if(!Confirm(question))return;
        ActiveUploads.IsEnabled=Cap.IsEnabled=Uncap.IsEnabled=PickButton.IsEnabled=false;
        try{
            string script;
            if(row==null)script=UploadScript(file,speed,remove);
            else{
                if(!System.Text.RegularExpressions.Regex.IsMatch(row.Name,@"\APCOptimizer-Upload-[a-zA-Z0-9_-]+\z"))
                    throw new IOException("Unexpected upload policy name.");
                script="Remove-NetQosPolicy -PolicyStore ActiveStore -Name '"+row.Name+"' -Confirm:$false; 'Limit removed.'";
            }
            UploadInfo.Text="Checking Windows policy ...";
            await UploadGate.WaitAsync();
            try{
                var result=await PowerShell(script,4000);
                UploadInfo.Text=file+"   /   "+(result.ExitCode==0?result.Output.Trim():"Windows could not change this rule. Check administrator rights and NetQos support.");
            }finally{UploadGate.Release();}
        }catch(Exception ex){UploadInfo.Text=ex.Message;}
        finally{
            ActiveUploads.IsEnabled=PickButton.IsEnabled=true;
            Cap.IsEnabled=Uncap.IsEnabled=uploadFile!=null;
            await ListUploads();
        }
    }
    bool Confirm(string question)=>SkinDialog.Show(Window.GetWindow(this),question,"App bandwidth",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    static readonly List<Network.DownloadLimit> rules=[];
    static bool installing;
    readonly System.Windows.Threading.DispatcherTimer ticker=new(){Interval=TimeSpan.FromSeconds(1)};
    string? executable,focus;
    void RefreshLimits(){
        bool ready=Network.Driver.Ready;
        Limits.IsEnabled=ready;
        SetupDriver.Visibility=ready?Visibility.Collapsed:Visibility.Visible;
        SetupDriver.IsEnabled=!installing;
        DriverState.Text=ready?"Verified components ready. Driver starts with the first matched connection.":"Requires the free WinDivert driver.";
    }
    async void InstallDriver(object sender,RoutedEventArgs e){
        if(installing)return;
        if(SkinDialog.Show(Window.GetWindow(this),"Download WinDivert 2.2.2 from its official GitHub release and install the verified components in Program Files? The signed network driver loads on first use. Its companion DLL is unsigned. Both files are checked by SHA-256. Network filtering may conflict with VPNs or anti-cheat software. No Windows security settings will be changed.","Set up download control",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        installing=true;SetupDriver.IsEnabled=false;DriverState.Text="Downloading and verifying ...";
        try{await Network.Driver.Install(CancellationToken.None);}
        catch(Exception ex){Chosen.Text="Setup failed. "+ex.Message;}
        finally{installing=false;RefreshLimits();}
    }
    static string? Pick(){
        var d=new Microsoft.Win32.OpenFileDialog{Filter="Applications|*.exe",CheckFileExists=true};
        return d.ShowDialog()==true?d.FileName:null;
    }
    void Selection(){
        Chosen.Text=(executable??"Choose a background app")+"   /   "+(focus==null?"Always while enabled":"Only while running "+focus);
        Commit.IsEnabled=executable!=null;
    }
    void Choose(object sender,RoutedEventArgs e){executable=Pick()??executable;Selection();}
    void PickFocus(object sender,RoutedEventArgs e){focus=Pick()??focus;Selection();}
    void ClearFocus(object sender,RoutedEventArgs e){focus=null;Selection();}
    void ApplyRule(object sender,RoutedEventArgs e){
        if(executable==null)return;
        if(!int.TryParse(Mbps.Text,out var speed)||speed is <1 or >1000){Chosen.Text="Enter 1 to 1000 Mbps.";return;}
        if(string.Equals(executable,focus,StringComparison.OrdinalIgnoreCase)){Chosen.Text="Select two different apps.";return;}
        if(rules.Any(r=>string.Equals(executable,r.FileName,StringComparison.OrdinalIgnoreCase))){Chosen.Text="Stop the existing limit for this app first.";return;}
        bool udp=UseUdp.IsChecked==true;
        if(!Confirm($"Limit {(udp?"TCP and UDP including QUIC":"TCP")} downloads for {executable} to {speed} Mbps {(focus==null?"":"while "+focus+" runs ")}until stopped or FusionDeck exits?"))return;
        try{rules.Add(new(executable,speed,focus,udp));RefreshRows();Selection();}
        catch(Exception ex){Chosen.Text=ex.Message;}
    }
    void RefreshRows(){
        if(ActiveRules.Children.Count!=rules.Count||ActiveRules.Children.Cast<DockPanel>().Where((p,i)=>p.Tag!=rules[i]).Any()){
            ActiveRules.Children.Clear();
            foreach(var rule in rules){
                var row=new DockPanel{Tag=rule,Margin=new Thickness(0,3,0,3)};
                var stop=new Button{Content="Stop"};
                stop.Click+=async (_,_)=>{
                    if(!Confirm($"Stop the download limit for {rule.FileName}?"))return;
                    stop.IsEnabled=false;rule.Stop();
                    try{await rule.Completion;}catch(Exception ex){Chosen.Text=ex.Message;}
                    rules.Remove(rule);RefreshRows();
                };
                DockPanel.SetDock(stop,Dock.Right);row.Children.Add(stop);
                row.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,ToolTip=rule.FileName});
                ActiveRules.Children.Add(row);
            }
        }
        foreach(DockPanel row in ActiveRules.Children){
            var r=(Network.DownloadLimit)row.Tag;
            var status=r.Completion.Exception?.GetBaseException().Message;
            ((TextBlock)row.Children[1]).Text=Path.GetFileName(r.FileName)+"   /   "+r.Mbps+" Mbps"+(r.IncludeUdp?" TCP + UDP":" TCP")+(r.Focus==null?"":" while "+Path.GetFileName(r.Focus)+" runs")+"\n"+(status!=null?"Limit stopped. "+status:r.Status);
        }
    }
    internal static async Task<bool> StopLimits(){
        var stopping=rules.ToArray();
        foreach(var rule in stopping)rule.Stop();
        try{await Task.WhenAll(stopping.Select(r=>r.Completion)).WaitAsync(TimeSpan.FromSeconds(3));}
        catch(Exception ex){ActivityLog.Add("App bandwidth","Download shutdown: "+ex.Message);}
        foreach(var rule in stopping)if(rule.Completion.IsCompleted)rules.Remove(rule);
        return stopping.All(r=>r.Completion.IsCompleted);
    }
    void SetLimit(object s,TextChangedEventArgs e){
        if(int.TryParse(((TextBox)s).Text,out int n)&&n>=0)limit=n;
        else if(Progress!=null)Progress.Text="Enter a nonnegative whole number. Last valid limit remains active.";
    }
    void Abort(object s,RoutedEventArgs e)=>download?.Cancel();
    internal static async Task Copy(Stream input,Stream output,Func<int> speed,Action<long> report,CancellationToken token){
        byte[] buffer=new byte[65536];
        long total=0;
        while(true){
            int cap=speed();
            int chunk=cap==0?buffer.Length:(int)Math.Clamp(cap*1024L/5,1,buffer.Length);
            var start=Stopwatch.GetTimestamp();
            int n=await input.ReadAsync(buffer.AsMemory(0,chunk),token);
            if(n==0)break;
            await output.WriteAsync(buffer.AsMemory(0,n),token);
            total+=n;report(total);
            double wait=cap==0?0:n*1000.0/(cap*1024.0)-Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if(wait>=1)await Task.Delay((int)Math.Ceiling(wait),token);
        }
    }
    static string Dur(TimeSpan t)=>t.TotalSeconds<60?$"{Math.Max(1,(int)Math.Ceiling(t.TotalSeconds))} s":t.TotalHours<1?$"{(int)t.TotalMinutes} min {t.Seconds:00} s":Format.Duration(t);
    void DlStatus(string text,ListUi.Tone tone,string? message=null){
        DlState.Content=ListUi.Pill(text,tone,12);
        if(message==null)return;
        Progress.Text=message;
        Progress.SetResourceReference(TextBlock.ForegroundProperty,tone==ListUi.Tone.Bad?"BadBrush":tone==ListUi.Tone.Warn?"WarnBrush":tone==ListUi.Tone.Good?"GoodBrush":"TextBrush");
    }
    async void Download(object s,RoutedEventArgs e){
        DlCard.Visibility=Visibility.Visible;
        DlHops.Children.Clear();DlName.Text="";DlFrom.Text="";DlGot.Text=DlSize.Text=DlSpeed.Text=DlEta.Text="–";DlBar.IsIndeterminate=false;DlBar.Value=0;
        if(!Uri.TryCreate(Link.Text.Trim(),UriKind.Absolute,out var uri)){DlCard.Visibility=Visibility.Collapsed;DlStatus("Failed",ListUi.Tone.Bad,"Paste a full address that starts with https://");return;}
        if(SafeDownload.Problem(uri) is {} why){DlCard.Visibility=Visibility.Collapsed;DlStatus("Failed",ListUi.Tone.Bad,why);return;}
        if(!int.TryParse(Speed.Text,out int n)||n<0){DlCard.Visibility=Visibility.Collapsed;DlStatus("Failed",ListUi.Tone.Bad,"Enter the speed limit as a whole number of KiB/s (0 = no limit).");return;}
        using var c=download=new CancellationTokenSource();
        Go.IsEnabled=false;Cancel.IsEnabled=true;
        DlName.Text="Connecting…";DlFrom.Text=SafeDownload.Show(uri);DlBar.IsIndeterminate=true;
        DlStatus("Connecting",ListUi.Tone.Accent,"");
        SafeDownload? d=null;string? part=null;bool created=false;
        try{
            d=await SafeDownload.OpenAsync(uri,new Progress<string>(m=>Progress.Text=m),c.Token);
            var final=d.FinalUri;
            DlName.Text=d.FileName;
            DlFrom.Text="From "+SafeDownload.Show(final);
            DlSize.Text=d.Length is {} len?TrafficHistory.Size(len/1024.0):"Not given";
            if(d.Hops.Count>0){
                DlHops.Children.Add(Spaced(ListUi.Pill($"Redirected {d.Hops.Count}×",ListUi.Tone.Accent,11.5)));
                bool otherSite=!string.Equals(final.Host,uri.Host,StringComparison.OrdinalIgnoreCase);
                DlHops.Children.Add(Spaced(ListUi.Pill((otherSite?"Different website: ":"Same website: ")+final.Host,otherSite?ListUi.Tone.Warn:ListUi.Tone.Neutral,11.5)));
                DlHops.Children.Add(Spaced(ListUi.Pill("HTTPS on every step",ListUi.Tone.Good,11.5)));
                DlHops.ToolTip="Hops:\n"+string.Join("\n",new[]{uri}.Concat(d.Hops).Select((h,i)=>$"{i}. {SafeDownload.Show(h)}"));
                var steps=string.Join("\n",d.Hops.Select((h,i)=>$"  {i+1}. {SafeDownload.Show(h)}"));
                if(SkinDialog.Show(Window.GetWindow(this),
                    $"This link redirected {d.Hops.Count} time(s):\n{steps}\n\nYou asked for: {uri.Host}\nFinal website: {final.Host}\nFile name: {d.FileName}\nSize: {DlSize.Text}\n\nEvery step used HTTPS. Save this file?",
                    "Download with a speed limit",MessageBoxButton.YesNo,otherSite?MessageBoxImage.Warning:MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes){
                    DlBar.IsIndeterminate=false;DlStatus("Not saved",ListUi.Tone.Neutral,"Nothing was saved.");return;
                }
            }
            DlStatus("Ready",ListUi.Tone.Accent,$"Website: {final.Host}   ·   file: {d.FileName}");
            var dlg=new Microsoft.Win32.SaveFileDialog{FileName=d.FileName,Title="Save "+d.FileName};
            var ext=Path.GetExtension(d.FileName);
            if(ext.Length>1)dlg.Filter=$"{ext.TrimStart('.').ToUpperInvariant()} file (*{ext})|*{ext}|All files (*.*)|*.*";
            if(dlg.ShowDialog(Window.GetWindow(this))!=true){DlBar.IsIndeterminate=false;DlStatus("Not saved",ListUi.Tone.Neutral,"Nothing was saved.");return;}
            if(File.Exists(dlg.FileName)){DlBar.IsIndeterminate=false;DlStatus("Not saved",ListUi.Tone.Warn,"A file with that name already exists. Choose a new name.");return;}
            var target=dlg.FileName;
            part=target+"."+Guid.NewGuid()+".partial";
            await using var input=await d.Response.Content.ReadAsStreamAsync(c.Token);
            DlBar.IsIndeterminate=d.Length==null;
            DlStatus("Downloading",ListUi.Tone.Accent,$"Saving to {target}");
            var window=new Queue<(long at,long bytes)>();
            await using(var file=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true)){
                created=true;
                var clock=Stopwatch.StartNew();var started=Stopwatch.GetTimestamp();
                await Copy(input,file,()=>limit,bytes=>{
                    if(clock.ElapsedMilliseconds<250)return;
                    clock.Restart();
                    long now=Stopwatch.GetTimestamp();
                    window.Enqueue((now,bytes));
                    while(window.Count>1&&Stopwatch.GetElapsedTime(window.Peek().at,now).TotalSeconds>3)window.Dequeue();
                    var (t0,b0)=window.Peek();
                    double secs=Stopwatch.GetElapsedTime(t0,now).TotalSeconds;
                    double rate=secs>0.2?(bytes-b0)/secs:bytes/Math.Max(0.25,Stopwatch.GetElapsedTime(started,now).TotalSeconds);
                    DlGot.Text=TrafficHistory.Size(bytes/1024.0);
                    DlSpeed.Text=TrafficHistory.Speed(rate/1024);
                    if(d.Length is {} total&&total>0){
                        DlBar.Value=Math.Min(100,bytes*100.0/total);
                        DlEta.Text=rate>1?Dur(TimeSpan.FromSeconds((total-bytes)/rate)):"–";
                    }else DlEta.Text="Unknown";
                },c.Token);
            }
            c.Token.ThrowIfCancellationRequested();
            File.Move(part,target);created=false;
            DlBar.IsIndeterminate=false;DlBar.Value=100;DlEta.Text="Done";
            DlGot.Text=TrafficHistory.Size(new FileInfo(target).Length/1024.0);
            DlStatus("Saved",ListUi.Tone.Good,"Saved "+target);
        }
        catch(SafeDownload.Refused ex){DlStatus("Stopped",ListUi.Tone.Bad,ex.Message);}
        catch(OperationCanceledException){DlStatus(c.IsCancellationRequested?"Cancelled":"Timed out",ListUi.Tone.Warn,c.IsCancellationRequested?"Cancelled. Nothing was saved.":"The website stopped answering. Nothing was saved.");}
        catch(HttpRequestException ex){DlStatus("Failed",ListUi.Tone.Bad,"Could not reach the website. "+(ex.InnerException?.Message??ex.Message));}
        catch(IOException ex){DlStatus("Failed",ListUi.Tone.Bad,"The transfer broke off or the file could not be written. "+ex.Message);}
        catch(Exception ex){DlStatus("Failed",ListUi.Tone.Bad,ex.Message);}
        finally{
            d?.Dispose();
            DlBar.IsIndeterminate=false;
            if(created&&part!=null)try{File.Delete(part);}catch{Progress.Text+=" Partial file remains: "+part;}
            Go.IsEnabled=true;Cancel.IsEnabled=false;download=null;
        }
    }
    static FrameworkElement Spaced(FrameworkElement e){e.Margin=new Thickness(0,0,6,4);return e;}
}
