using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using PCOptimizer.Helpers;
using PCOptimizer.Services;
using Tone=PCOptimizer.Helpers.ListUi.Tone;

namespace PCOptimizer.Views;

/// <summary>
/// Crash analysis: stat tiles, a 30/90-day strip of unexpected shutdowns, then one card per incident group with
/// the most likely cause (from <see cref="CrashCause"/>), the records it was based on, a next step, and the
/// Windows records as a compact table. Everything stays TextBlocks in Grids so Export… keeps every row.
/// </summary>
internal sealed partial class ToolkitView
{
    // ---- shared compact parts (also used by other report pages) ---------------------------------------------

    /// <summary>A framed box in the report-card style, without a title line.</summary>
    static Border ReportBox(UIElement child,Thickness? margin=null)
    {
        var border=new Border{Child=child,Margin=margin??new Thickness(0,5,6,9),Padding=new Thickness(18,14,18,14),CornerRadius=new CornerRadius(12),BorderThickness=new Thickness(1)};
        border.SetResourceReference(Border.PaddingProperty,"SurfacePadding");
        border.SetResourceReference(Border.BorderThicknessProperty,"SurfaceEdge");
        border.SetResourceReference(Border.CornerRadiusProperty,"PanelRadius");
        border.SetResourceReference(Border.BackgroundProperty,"PanelBrush");
        border.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        return border;
    }

    /// <summary>Stat tiles that share the full width: big bold value, small grey label, coloured when it matters.</summary>
    static UniformGrid StatTiles(params (string Label,string Value,Tone Tone,string Tip)[] tiles)
    {
        var grid=new UniformGrid{Rows=1,Margin=new Thickness(0,8,0,0)};
        foreach(var (label,value,tone,tip) in tiles)
        {
            var stack=new StackPanel();
            var v=new TextBlock{Text=value,FontSize=24,FontWeight=FontWeights.Bold};
            if(tone==Tone.Neutral)v.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");else v.Foreground=new SolidColorBrush(ToneColour(tone));
            System.Windows.Documents.Typography.SetNumeralAlignment(v,FontNumeralAlignment.Tabular);
            stack.Children.Add(v);
            var l=Secondary(label);l.FontSize=12;stack.Children.Add(l);
            var tile=new Border{Child=stack,Padding=new Thickness(14,10,12,10),Margin=new Thickness(0,0,10,0),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10)};
            tile.SetResourceReference(Border.BackgroundProperty,"CardBrush");
            if(tone is Tone.Warn or Tone.Bad){var c=ToneColour(tone);tile.BorderBrush=new SolidColorBrush(Color.FromArgb(0x90,c.R,c.G,c.B));tile.BorderThickness=new Thickness(1,1,1,3);}
            else tile.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
            if(tip.Length>0)tile.ToolTip=tip;
            grid.Children.Add(tile);
        }
        return grid;
    }

    /// <summary>
    /// A flagged table that shows the first <paramref name="first"/> rows and folds the rest behind "Show all N".
    /// Folded rows keep their text (zero height, not collapsed), so Export… still writes every row.
    /// </summary>
    static FrameworkElement CompactTable(string[] headers,double[] widths,IList<(object[] Cells,Tone? Flag,string Tip)> rows,int first=5)
    {
        var grid=FlagTable(headers,widths,rows);
        if(rows.Count<=first)return grid;
        void Fold(bool open){
            for(int i=first+1;i<grid.RowDefinitions.Count;i++)grid.RowDefinitions[i].Height=open?GridLength.Auto:new GridLength(0);
            foreach(UIElement child in grid.Children)
                if(Grid.GetRow(child)>first){child.Opacity=open?1:0;child.IsHitTestVisible=open;}
        }
        Fold(false);
        var host=new StackPanel();host.Children.Add(grid);
        var more=new Button{Content=$"Show all {rows.Count}",Margin=new Thickness(0,6,0,0),HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(12,4,12,4)};
        bool open=false;
        more.Click+=(_,_)=>{open=!open;Fold(open);more.Content=open?$"Show first {first}":$"Show all {rows.Count}";};
        host.Children.Add(more);
        return host;
    }

    static TextBlock Caps(string text,double top=12){var t=ListUi.ColumnTitle(text);t.Margin=new Thickness(0,top,0,2);return t;}

    // ---- the page ---------------------------------------------------------------------------------------------

    static Tone PriorityTone(string level)=>level=="High priority"?Tone.Bad:level=="Review"?Tone.Warn:Tone.Accent;
    static Border SurePill(CrashCause.Sure sure)=>sure switch{
        CrashCause.Sure.Clear=>StatePill(GlyphCheck,"Clear",Tone.Good,12),
        CrashCause.Sure.Likely=>StatePill(GlyphInfo,"Likely",Tone.Warn,12),
        _=>StatePill("","Unknown",Tone.Neutral,12)};

    async Task CrashPage()
    {
        var found=await Task.Run(WindowsReadings.Incidents);
        if(found.Length==0){Card("No recent incidents","No app crashes, stop errors or unexpected shutdowns in the Windows logs checked.");return;}
        static bool Shutdown(int id)=>id is 41 or 6008;
        var groups=found.GroupBy(x=>Shutdown(x.Id)?(Id:41,Source:"Kernel-Power / EventLog",App:"Windows"):(x.Id,x.Source,App:IncidentName(x)))
            .Select(g=>(g.Key,Items:g.OrderByDescending(e=>e.At).ToList())).OrderByDescending(g=>g.Items[0].At).ToList();
        status.Text="Working out causes from nearby Windows records…";
        var causes=await Task.Run(()=>groups.Select(g=>{
            try{
                return g.Key.Id==41?CrashCause.Shutdowns(g.Items,30)
                    :g.Key.Id==1001?[CrashCause.StopError(g.Items)]:new List<CrashCause.Finding>{CrashCause.App(g.Items)};
            }catch(Exception ex){
                return [new CrashCause.Finding(g.Items[0].At,"No cause recorded",CrashCause.Sure.Unknown,"Windows records near this incident could not be read. "+ex.Message,[],[],[])];
            }
        }).ToList());
        status.Text="";
        int Count(int i)=>groups[i].Key.Id==41?causes[i].Count:groups[i].Items.Count;

        // overview tiles
        int urgent=groups.Select((g,i)=>Advice(g.Key.Id,Count(i)).level).Count(l=>l=="High priority");
        int repeat=groups.Select((g,i)=>Count(i)).Count(c=>c>1);
        var shutdowns=groups.Select((g,i)=>(g,i)).Where(x=>x.g.Key.Id==41).SelectMany(x=>causes[x.i].Select(f=>f.At)).OrderBy(x=>x).ToList();
        int recent=shutdowns.Count(x=>x>=DateTime.Now.AddDays(-30));
        int apps=groups.Where(g=>g.Key.Id is 1000 or 1002).Sum(g=>g.Items.Count);
        int explained=causes.SelectMany(c=>c).Count(f=>f.Confidence!=CrashCause.Sure.Unknown);
        int total=causes.Sum(c=>c.Count);
        var overview=new StackPanel();
        overview.Children.Add(StatTiles(
            ("Incident groups",groups.Count.ToString(),Tone.Neutral,"Records of the same kind and app are grouped."),
            ("High priority",urgent.ToString(),urgent>0?Tone.Bad:Tone.Good,"Repeated unexpected shutdowns and blue screens."),
            ("Repeated",repeat.ToString(),repeat>0?Tone.Warn:Tone.Neutral,"Groups that happened more than once."),
            ("Shutdowns · 30 days",recent.ToString(),recent>1?Tone.Bad:recent==1?Tone.Warn:Tone.Good,"Restarts where Windows did not shut down normally."),
            ("Cause found",$"{explained} of {total}",explained==total?Tone.Good:Tone.Neutral,"Clear or likely cause found in nearby records.")));
        var means=Secondary(urgent>0?$"Start with the {urgent} high-priority group{(urgent==1?"":"s")}. Each card shows the most likely cause and what it is based on."
            :repeat>0?"Nothing urgent. Start with repeated issues that match a problem you noticed.":"Single incidents only. One crash on its own is rarely a sign of a fault.");
        means.Margin=new Thickness(0,10,0,0);overview.Children.Add(means);
        Card("Incident overview",control:overview,help:"Recent app failures, blue screens and unexpected shutdowns from the Windows logs. Causes are worked out from Windows records in the ten minutes before each incident and from FusionDeck's own history, read-only. Event descriptions can include local file paths.");

        if(shutdowns.Count>0)Card("Unexpected shutdowns over time",control:ShutdownStrip(shutdowns));

        StackPanel? older=null;
        int shown=0;
        for(int i=0;i<groups.Count;i++){
            if(shown++==8&&groups.Count>10){
                older=new StackPanel{Visibility=Visibility.Collapsed};
                var more=new Button{Content=$"Show {groups.Count-8} older incidents",Margin=new Thickness(0,4,0,10),HorizontalAlignment=HorizontalAlignment.Left};
                var hidden=older;
                more.Click+=(_,_)=>{hidden.Visibility=Visibility.Visible;more.Visibility=Visibility.Collapsed;};
                body.Children.Add(more);body.Children.Add(older);
            }
            (older??body).Children.Add(IncidentCard(groups[i].Key.Id,groups[i].Key.Source,groups[i].Key.App,groups[i].Items,causes[i]));
        }
    }

    Border IncidentCard(int id,string source,string app,List<WindowsReadings.Event> items,List<CrashCause.Finding> causes)
    {
        var latest=items[0];
        int count=id==41?causes.Count:items.Count;
        var (level,headline,advice)=Advice(id,count);
        var stack=new StackPanel();

        // header: picture, name and source, pills, last seen
        var head=new DockPanel{Margin=new Thickness(0,0,0,6)};
        var pic=ListUi.Glass(id is 41 or 6008?"power":"bug",40);pic.Margin=new Thickness(-2,0,12,0);
        DockPanel.SetDock(pic,Dock.Left);head.Children.Add(pic);
        var pills=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        pills.Children.Add(StatePill(level=="High priority"?GlyphWarn:"",level,PriorityTone(level),12));
        pills.Children.Add(StatePill("",count==1?"Once":$"{count} times",count>1?Tone.Warn:Tone.Neutral,12));
        DockPanel.SetDock(pills,Dock.Right);head.Children.Add(pills);
        var words=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var title=Label(id==41?headline:$"{headline}  ·  {app}","AccentLightBrush");title.FontSize=16;title.FontWeight=FontWeights.SemiBold;title.Margin=new Thickness(0);
        words.Children.Add(title);
        words.Children.Add(Secondary($"{source}  ·  Event {string.Join(" / ",items.Select(x=>x.Id).Distinct())}  ·  last seen {latest.At:g}"));
        head.Children.Add(words);
        stack.Children.Add(head);

        // most likely cause (newest occurrence)
        var cause=causes[0];
        var box=new StackPanel();
        box.Children.Add(Caps("Most likely cause",0));
        var line=new WrapPanel{Margin=new Thickness(0,2,0,2)};
        var bold=Value(cause.Cause);bold.FontSize=15;bold.FontWeight=FontWeights.Bold;bold.Margin=new Thickness(0,0,10,0);bold.VerticalAlignment=VerticalAlignment.Center;
        line.Children.Add(bold);line.Children.Add(SurePill(cause.Confidence));
        box.Children.Add(line);
        if(cause.Explanation.Length>0)box.Children.Add(Secondary(cause.Explanation));
        if(cause.Evidence.Count>0){
            box.Children.Add(Caps("Based on"));
            box.Children.Add(CompactTable(["When","Record","What it says"],[20,20,60],
                cause.Evidence.Select(e=>(new object[]{e.At.ToString("g"),e.Source,e.What},(Tone?)null,"")).ToList(),5));
        }
        if(cause.Steps.Count>0){
            var steps=new WrapPanel{Margin=new Thickness(0,8,0,0)};
            for(int s=0;s<cause.Steps.Count;s++)steps.Children.Add(StepButton(cause.Steps[s],s==0));
            box.Children.Add(steps);
        }
        if(cause.Checked.Count>0){var c=Secondary("Checked: "+string.Join(" · ",cause.Checked));c.FontSize=11.5;c.Margin=new Thickness(0,8,0,0);box.Children.Add(c);}
        var causeBox=new Border{Child=box,Padding=new Thickness(14,10,14,12),Margin=new Thickness(0,4,0,4),CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(1)};
        causeBox.SetResourceReference(Border.BackgroundProperty,"InputBrush");causeBox.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        stack.Children.Add(causeBox);

        // every restart, when there were several
        if(id==41&&causes.Count>1){
            stack.Children.Add(Caps("Each time"));
            stack.Children.Add(CompactTable(["When","Most likely cause","Confidence"],[22,56,22],
                causes.Select(f=>(new object[]{f.At.ToString("g"),f.Cause,SurePill(f.Confidence)},
                    f.Confidence==CrashCause.Sure.Clear?(Tone?)Tone.Bad:null,f.Explanation)).ToList(),5));
        }

        var tip=Secondary(advice);tip.Margin=new Thickness(0,10,0,0);stack.Children.Add(tip);

        // the raw Windows records: date | message, newest first
        stack.Children.Add(Caps($"Windows records  ·  {items.Count}"));
        stack.Children.Add(CompactTable(["Date","Message"],[22,78],items.Select(x=>{
            var msg=x.Message.Replace("\r","").Trim();
            var first=msg.Split('\n',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim()??"";
            if(first.Length>220)first=first[..219].TrimEnd()+"…";
            return (new object[]{x.At.ToString("g"),first.Length>0?first:$"{x.Source} event {x.Id}"},(Tone?)null,msg.Length>900?msg[..900]+"…":msg);
        }).ToList(),5));
        return ReportBox(stack);
    }

    Button StepButton(CrashCause.Step step,bool main)
    {
        var b=new Button{Content=step.Label,Margin=new Thickness(0,0,8,4)};
        Icon.SetGlyph(b,step.Tool!=null?"\uE8A7":step.Changes?"\uE7BA":"\uE8AD");
        if(main)b.SetResourceReference(StyleProperty,"Primary");
        b.Click+=(_,_)=>{
            if(step.Changes&&!Ask(step.Ask))return;
            if(step.Tool is {} tool){OpenFeature(tool);return;}
            if(step.Run is not {} run)return;
            if(step.Args.Length>0&&step.Args.Contains(":\\")&&!System.IO.Directory.Exists(step.Args)){status.Text="No crash dump folder on this PC – Windows did not save a small dump.";return;}
            try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(run,step.Args){UseShellExecute=true});}
            catch(Exception ex){status.Text="Could not open it: "+ex.Message;}
        };
        return b;
    }

    /// <summary>Opens another FusionDeck tool by its title: a search feature, a tab on this page or a tab on another report page.</summary>
    void OpenFeature(string tool)
    {
        if(Pages.TryGetValue(page,out var spec)&&spec.Tabs.Contains(tool)){OpenTool(tool);return;}
        if(FeatureIndex.ByTitle(tool) is {} f){Jump.To(f);return;}
        var key=Pages.FirstOrDefault(p=>p.Value.Tabs.Contains(tool)).Key;
        if(key!=null&&Window.GetWindow(this) is MainWindow mw){
            mw.Navigate(key);
            if(mw.PageHost.Content is ToolkitView other)other.OpenTool(tool);
        }
        else status.Text=tool+" is not available on this PC.";
    }

    /// <summary>A strip of days (last 30, or 90 when older ones exist) with a dot for each unexpected shutdown.</summary>
    static FrameworkElement ShutdownStrip(List<DateTime> when)
    {
        int days=when.Any(x=>x<DateTime.Today.AddDays(-29))?90:30;
        var start=DateTime.Today.AddDays(-(days-1));
        var inRange=when.Where(x=>x>=start).ToList();
        var panel=new StackPanel{Margin=new Thickness(0,6,0,0)};
        var canvas=new Canvas{Height=40,ClipToBounds=true};
        canvas.SizeChanged+=(_,_)=>{
            canvas.Children.Clear();
            double w=canvas.ActualWidth;if(w<20)return;
            double step=(w-12)/days;
            var baseLine=new Line{X1=6,X2=w-6,Y1=30,Y2=30,StrokeThickness=1.5};
            baseLine.SetResourceReference(Shape.StrokeProperty,"BorderBrush");canvas.Children.Add(baseLine);
            for(int d=0;d<days;d++){
                var day=start.AddDays(d);
                bool week=day.DayOfWeek==DayOfWeek.Monday;
                var tick=new Line{X1=6+step*(d+.5),X2=6+step*(d+.5),Y1=week?24:27,Y2=33,StrokeThickness=1};
                tick.SetResourceReference(Shape.StrokeProperty,week?"SubTextBrush":"BorderBrush");canvas.Children.Add(tick);
            }
            foreach(var g in inRange.GroupBy(x=>x.Date)){
                int d=(int)(g.Key-start).TotalDays;int n=0;
                foreach(var t in g.OrderBy(x=>x)){
                    var dot=new Ellipse{Width=10,Height=10,ToolTip=$"{t:ddd d MMM  HH:mm}  ·  unexpected shutdown"};
                    dot.Fill=new SolidColorBrush(ToneColour(Tone.Bad));
                    Canvas.SetLeft(dot,6+step*(d+.5)-5);Canvas.SetTop(dot,Math.Max(0,19-n*11));canvas.Children.Add(dot);n++;
                }
            }
        };
        panel.Children.Add(canvas);
        var ends=new Grid();
        ends.ColumnDefinitions.Add(new ColumnDefinition());ends.ColumnDefinitions.Add(new ColumnDefinition());
        var left=Secondary(start.ToString("d MMM"));left.FontSize=11.5;
        var right=Secondary("Today");right.FontSize=11.5;right.TextAlignment=TextAlignment.Right;Grid.SetColumn(right,1);
        ends.Children.Add(left);ends.Children.Add(right);panel.Children.Add(ends);
        var busiest=inRange.GroupBy(x=>x.Date).OrderByDescending(g=>g.Count()).FirstOrDefault();
        var summary=Value($"{inRange.Count} in the last {days} days"+(busiest!=null&&busiest.Count()>1?$"  ·  {busiest.Count()} on {busiest.Key:ddd d MMM}":"")
            +(when.Count>inRange.Count?$"  ·  {when.Count-inRange.Count} older":""));
        summary.Margin=new Thickness(0,6,0,0);panel.Children.Add(summary);
        return panel;
    }
}
