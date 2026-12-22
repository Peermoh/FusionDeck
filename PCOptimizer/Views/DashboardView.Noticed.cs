using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PCOptimizer.Helpers;
using PCOptimizer.Services;
using Tone=PCOptimizer.Helpers.ListUi.Tone;

namespace PCOptimizer.Views;

/// <summary>
/// The Everyday Home "FusionDeck noticed" card. It fills its row next to "Right now": up to three compact rows of
/// what is worth a look (background checks and the last Smart Scan), or a green "All clear", and then a compact
/// grid of what was checked. It never says "nothing needs you" while a health tile says "Worth a look".
/// </summary>
public partial class DashboardView
{
    static Color ToneOf(Tone tone)
    {
        string key=tone switch{Tone.Good=>"GoodBrush",Tone.Warn=>"WarnBrush",Tone.Bad=>"BadBrush",Tone.Accent=>"AccentLightBrush",_=>"SubTextBrush"};
        return Application.Current?.TryFindResource(key) is SolidColorBrush b?b.Color:tone switch{
            Tone.Good=>Color.FromRgb(0x4A,0xDE,0x80),Tone.Warn=>Color.FromRgb(0xF5,0xB0,0x4A),Tone.Bad=>Color.FromRgb(0xF8,0x71,0x71),
            Tone.Accent=>Color.FromRgb(0x9D,0xA9,0xFF),_=>Color.FromRgb(0x9A,0x9E,0xB0)};
    }
    void WatchChanged()=>Dispatcher.BeginInvoke(FillNoticed,System.Windows.Threading.DispatcherPriority.Background);

    /// <summary>State of one check, in the order the "what was checked" chips are sorted.</summary>
    internal enum CheckKind { Important, Found, Failed, Ok, Pending }
    /// <summary>One chip of the "what was checked" grid: name, state and a tiny second line ("2 min ago", "can't read").</summary>
    internal record CheckedItem(string Name,CheckKind Kind,string Note,string Detail);

    static string Ago(DateTime at)
    {
        var d=DateTime.Now-at;
        return d.TotalMinutes<1?"just now":d.TotalMinutes<60?$"{(int)d.TotalMinutes} min ago":d.TotalHours<24?$"{(int)d.TotalHours} h ago":at.ToString("d MMM");
    }

    /// <summary>What was checked: the temperature reading, the last Smart Scan and the background checks (InsightWatch); problems first.</summary>
    List<CheckedItem> CheckedItems()
    {
        var items=new List<CheckedItem>();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(CheckedItem item){if(names.Add(item.Name))items.Add(item);}
        if(TempText.Text is {Length:>0} temp&&temp!="–"&&double.TryParse(new string(temp.TakeWhile(c=>char.IsDigit(c)||c=='.').ToArray()),out var t))
            Add(new("Temperature",t>=88?CheckKind.Found:CheckKind.Ok,temp+" now",temp));
        if((Findings.ItemsSource as IEnumerable<Finding>)?.ToList() is {Count:>0} scan)
            foreach(var g in scan.GroupBy(f=>Topic(f.Title).Name).Where(g=>g.Key!="Check"))
            {
                var worst=g.OrderBy(f=>f.Level switch{"important"=>0,"look"=>1,"ignore"=>2,_=>3}).First();
                var kind=worst.Level switch{"important"=>CheckKind.Important,"look"=>CheckKind.Found,_=>CheckKind.Ok};
                bool reviewed=kind!=CheckKind.Ok&&ScanHidden(worst);
                if(reviewed)kind=CheckKind.Ok; // the user hid it on Home: no longer counted as "worth a look", but says so
                Add(new(g.Key,kind,(reviewed?"Reviewed · ":"Smart Scan · ")+ShortValue(worst,g.Key),Clean(worst.Title)+(worst.Detail.Length>0?"\n"+worst.Detail:"")));
            }
        try{
            foreach(var c in InsightWatch.Status.Where(c=>c.State!=InsightWatch.CheckState.Off))
                Add(c.State switch{
                    InsightWatch.CheckState.Found=>new(c.Name,CheckKind.Found,"Found"+(c.CheckedAt is {} f?" · "+Ago(f):""),c.Explain),
                    InsightWatch.CheckState.Ok=>new(c.Name,CheckKind.Ok,c.CheckedAt is {} at?Ago(at):"OK",c.Explain),
                    InsightWatch.CheckState.Failed=>new(c.Name,CheckKind.Failed,ShortReason(c.Reason),"Couldn't check: "+c.Reason),
                    _=>new(c.Name,CheckKind.Pending,"not checked yet",c.Explain)});
        }catch{}
        return items.OrderBy(i=>i.Kind switch{CheckKind.Important=>0,CheckKind.Found=>1,CheckKind.Failed=>2,CheckKind.Ok=>3,_=>4}).ToList();
    }

    static string ShortReason(string? reason)
    {
        if(string.IsNullOrWhiteSpace(reason))return "couldn't check";
        var r=reason.Trim();
        int cut=r.IndexOfAny(['.','–','(',':']);
        if(cut>3)r=r[..cut].Trim();
        return r.Length>28?r[..27].TrimEnd()+"…":r.Length>0?char.ToLowerInvariant(r[0])+r[1..]:r;
    }

    static string Clean(string title)
    {
        int space=title.IndexOf(' ');
        return space>0&&!char.IsLetterOrDigit(title[0])?title[(space+1)..]:title;
    }

    // ---------- hiding a row: "Reviewed" (until it changes) or "Not now" (7 days) ----------

    /// <summary>Key for a Smart Scan result: its topic and its title without numbers, so "25 apps" and "26 apps" are the same item.</summary>
    static string ScanKey(Finding f)=>"scan:"+Topic(f.Title).Name+"|"+new string(Clean(f.Title).Where(c=>!char.IsDigit(c)).ToArray()).Trim();
    static string ScanSignature(Finding f)=>InsightEngine.Signature(f.Level+"\n"+Clean(f.Title)+"\n"+f.Detail);
    static bool ScanReviewed(Finding f)=>InsightEngine.IsReviewed(ScanKey(f),ScanSignature(f),f.Level=="important");
    /// <summary>A Smart Scan result the user hid on Home (reviewed and unchanged, or "not now" for 7 days).</summary>
    static bool ScanHidden(Finding f)
    {
        try{return ScanReviewed(f)||InsightEngine.Snoozed(ScanKey(f));}catch{return false;}
    }

    string announce="";DateTime announcedAt;
    void Announce(string text){announce=text;announcedAt=DateTime.Now;}

    void HideInsight(Insight item,bool reviewed)
    {
        Announce(reviewed?$"Hidden \u201C{item.Title}\u201D until something changes.":$"Hidden \u201C{item.Title}\u201D for 7 days.");
        if(reviewed)InsightEngine.MarkReviewed(item);else InsightEngine.NotNow(item.Rule);
        FillFound();
    }

    void HideScan(Finding f,bool reviewed)
    {
        Announce(reviewed?$"Hidden \u201C{Clean(f.Title)}\u201D until something changes.":$"Hidden \u201C{Clean(f.Title)}\u201D for 7 days.");
        if(reviewed)InsightEngine.MarkReviewed(ScanKey(f),ScanSignature(f));else InsightEngine.NotNowKey(ScanKey(f));
        FillFound();
    }

    /// <summary>The small ✕ at the end of a row: a menu with the two ways to hide it.</summary>
    static Button HideButton(string what,Action<bool> hide,bool canReview=true)
    {
        var b=new Button{Content="\uE711",FontSize=11,Padding=new Thickness(7,6,7,6),Margin=new Thickness(6,0,0,0),VerticalAlignment=VerticalAlignment.Center,ToolTip="Hide this"};
        b.SetResourceReference(FontFamilyProperty,"IconFont");
        System.Windows.Automation.AutomationProperties.SetName(b,"Hide "+what);
        b.Click+=(_,_)=>
        {
            var menu=new ContextMenu{PlacementTarget=b,Placement=PlacementMode.Bottom};
            var done=new MenuItem{Header="Reviewed \u2013 hide until something changes"};done.Click+=(_,_)=>hide(true);
            var later=new MenuItem{Header="Not now \u2013 remind me in 7 days"};later.Click+=(_,_)=>hide(false);
            if(canReview)menu.Items.Add(done); // important items can only be put off, never hidden for good
            menu.Items.Add(later);
            menu.IsOpen=true;
        };
        return b;
    }

    /// <summary>Rows hidden on Home right now (for the "N hidden · Show" link), with the entries that bring them back.</summary>
    (int Count,List<string> Reviewed,List<string> Snoozed) HiddenRows()
    {
        var reviewed=new List<string>();var snoozed=new List<string>();
        try{
            foreach(var i in InsightWatch.Findings().Where(i=>InsightEngine.IsOn(i.Rule)))
            {
                if(InsightEngine.IsReviewed(i))reviewed.Add(InsightEngine.ReviewKey(i));
                else if(InsightEngine.Snoozed(i.Rule))snoozed.Add(i.Rule);
            }
        }catch{}
        foreach(var f in (Findings.ItemsSource as IEnumerable<Finding>)?.Where(f=>f.Level is "important" or "look")??[])
        {
            if(ScanReviewed(f))reviewed.Add(ScanKey(f));
            else if(InsightEngine.Snoozed(ScanKey(f)))snoozed.Add(ScanKey(f));
        }
        reviewed=reviewed.Distinct().ToList();snoozed=snoozed.Distinct().ToList();
        return (reviewed.Count+snoozed.Count,reviewed,snoozed);
    }

    Border EverydayNoticed(List<Insight> all)
    {
        // what is worth a look: background notes first, then Smart Scan results not already covered (hidden ones left out)
        var insights=all.Where(i=>!InsightEngine.IsReviewed(i)).ToList();
        var rows=new List<UIElement>();
        foreach(var item in insights)rows.Add(NoticeRow(InsightsView.Picture(item.Picture,40),item.Title,item.Evidence.FirstOrDefault()??item.Detail,
            item.LevelText,item.Level==InsightLevel.Important?Tone.Bad:item.Level==InsightLevel.Worth?Tone.Warn:Tone.Accent,item.ActionLabel,()=>InsightsView.Act(item,this),
            HideButton(item.Title,r=>HideInsight(item,r),item.Level!=InsightLevel.Important)));
        int fromChecks=rows.Count;
        var scan=(Findings.ItemsSource as IEnumerable<Finding>)?.Where(f=>f.Level is "important" or "look").ToList()??[];
        foreach(var f in scan)
        {
            var (name,picture,page)=Topic(f.Title);
            if(insights.Any(i=>i.Title.Contains(name,StringComparison.OrdinalIgnoreCase)))continue;
            if(ScanHidden(f))continue;
            rows.Add(NoticeRow(Glass(picture,40),Clean(f.Title),f.Detail,f.Verdict,f.Level=="important"?Tone.Bad:Tone.Warn,"Open "+name,
                ()=>{if(page.Length>0)Shell?.Navigate(page);else ShowReport();},HideButton(Clean(f.Title),r=>HideScan(f,r),f.Level!="important")));
        }
        int fromScan=rows.Count-fromChecks;

        var dock=new DockPanel{LastChildFill=true};
        var head=new DockPanel{Margin=new Thickness(0,0,0,10)};
        var pic=InsightsView.Picture("bulb",46);pic.Margin=new Thickness(-4,-4,10,-4);
        DockPanel.SetDock(pic,Dock.Left);head.Children.Add(pic);
        var open=ActionButton(rows.Count>3?$"See all {rows.Count}":"Open Insights","\uEA80",()=>Shell?.Navigate("insights"));
        open.VerticalAlignment=VerticalAlignment.Center;
        DockPanel.SetDock(open,Dock.Right);head.Children.Add(open);
        var words=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        words.Children.Add(Text("FusionDeck noticed",17,true));
        words.Children.Add(Text(NoticedSummary(rows.Count,fromChecks,fromScan)+" · nothing leaves your PC",12));
        head.Children.Add(words);
        DockPanel.SetDock(head,Dock.Top);dock.Children.Add(head);

        var top=new StackPanel();
        if(rows.Count>0)
        {
            var count=Text(rows.Count==1?"1 thing worth a look":$"{rows.Count} things worth a look",14,true);
            count.Foreground=new SolidColorBrush(ToneOf(Tone.Warn));count.Margin=new Thickness(2,0,0,8);
            top.Children.Add(count);
            foreach(var r in rows.Take(3))top.Children.Add(r);
        }
        else
        {
            var counts=InsightWatch.Counts();
            bool allGood=counts.Ran>0&&counts.Failed==0&&counts.Ran==counts.On&&counts.On>0;
            string bandHead=allGood?"All clear":counts.On==0?"All checks are off":counts.Ran==0?"Not checked yet":counts.Failed>0?$"{counts.Failed} check{(counts.Failed==1?"":"s")} couldn't run":"Nothing found so far";
            string body=allGood?"Nothing worth a look right now. FusionDeck keeps checking in the background."
                :counts.On==0?"Turn checks on in Insights to let FusionDeck notice things for you."
                :counts.Ran==0?"The first background checks start a minute or two after FusionDeck opens."
                :counts.Failed>0?"Nothing found in the checks that ran. See Insights for why the others couldn't run."
                :"Some checks haven't run yet. FusionDeck keeps checking in the background.";
            var clear=new DockPanel{Margin=new Thickness(0,0,0,10)};
            var c=allGood?ToneOf(Tone.Good):ToneOf(Tone.Neutral);
            var tick=Text(allGood?"\uE73E":"\uE946",18,true);tick.SetResourceReference(FontFamilyProperty,"IconFont");tick.Foreground=new SolidColorBrush(c);tick.Margin=new Thickness(0,0,10,0);
            DockPanel.SetDock(tick,Dock.Left);clear.Children.Add(tick);
            var ok=new StackPanel();
            var title=Text(bandHead,16,true);title.Foreground=new SolidColorBrush(c);ok.Children.Add(title);
            ok.Children.Add(Text(body,12.5));
            clear.Children.Add(ok);
            var band=new Border{Child=clear,Padding=new Thickness(14,10,14,10),CornerRadius=new CornerRadius(12),BorderThickness=new Thickness(1),
                Background=new SolidColorBrush(Color.FromArgb(0x22,c.R,c.G,c.B)),BorderBrush=new SolidColorBrush(Color.FromArgb(0x55,c.R,c.G,c.B))};
            top.Children.Add(band);
        }

        // "N hidden · Show" and the spoken confirmation of the last hide
        var hidden=HiddenRows();
        var live=Text(DateTime.Now-announcedAt<TimeSpan.FromSeconds(8)?announce:"",12);
        live.Margin=new Thickness(2,0,0,0);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(live,System.Windows.Automation.AutomationLiveSetting.Polite);
        if(hidden.Count>0||live.Text.Length>0)
        {
            var line=new DockPanel{Margin=new Thickness(0,0,0,4)};
            if(hidden.Count>0)
            {
                var show=LinkButton($"{hidden.Count} hidden \u00B7 Show",()=>{Announce($"Showing {hidden.Count} hidden again.");InsightEngine.Unhide(hidden.Reviewed,hidden.Snoozed);FillFound();});
                show.ToolTip="Bring back what you hid with Reviewed or Not now";
                DockPanel.SetDock(show,Dock.Right);line.Children.Add(show);
            }
            line.Children.Add(live);
            top.Children.Add(line);
            if(live.Text.Length>0)
                live.Loaded+=(_,_)=>{try{(System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(live)??System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(live))
                    ?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);}catch{}};
        }
        DockPanel.SetDock(top,Dock.Top);dock.Children.Add(top);

        // what was checked: chips that fill the rest of the card
        var items=CheckedItems();
        var rest=new DockPanel{Margin=new Thickness(0,12,0,0)};
        var bar=new DockPanel{Margin=new Thickness(0,0,0,8)};
        var check=ActionButton("Check now","\uE72C",async ()=>{try{await InsightWatch.CheckNow();}catch{}FillNoticed();});
        check.Padding=new Thickness(9,4,9,4);check.FontSize=12;check.Margin=new Thickness(8,0,0,0);
        DockPanel.SetDock(check,Dock.Right);bar.Children.Add(check);
        if(items.Count>0)
        {
            var sums=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            int ok=items.Count(i=>i.Kind==CheckKind.Ok),found=items.Count(i=>i.Kind is CheckKind.Found or CheckKind.Important),failed=items.Count(i=>i.Kind==CheckKind.Failed);
            void Sum(int n,string glyph,Tone tone,string what){if(n==0)return;var p=ListUi.Pill($"{n} {glyph}",tone,11.5);p.Padding=new Thickness(8,1,8,2);p.Margin=new Thickness(4,0,0,0);p.ToolTip=$"{n} {what}";sums.Children.Add(p);}
            Sum(ok,"\u2713",Tone.Good,"fine");Sum(found,"\u26A0",Tone.Warn,"worth a look");Sum(failed,"\u2013",Tone.Neutral,"couldn't check");
            DockPanel.SetDock(sums,Dock.Right);bar.Children.Add(sums);
        }
        bar.Children.Add(ListUi.ColumnTitle("What was checked"));
        DockPanel.SetDock(bar,Dock.Top);rest.Children.Add(bar);
        if(items.Count==0)rest.Children.Add(Text("Run Smart scan to see each check here. It only looks – nothing is changed.",12.5));
        else
        {
            var more=LinkButton("Show all \u203A",()=>Shell?.Navigate("insights"));
            more.ToolTip="See every check and its result in Insights";
            var fit=new ChipFit(more){Columns=3,MinRows=2,ClipToBounds=true};
            foreach(var item in items)fit.Children.Add(CheckChip(item));
            fit.Children.Add(more);
            rest.Children.Add(fit);
        }
        dock.Children.Add(rest);

        var card=Surface(dock,18);
        card.VerticalAlignment=VerticalAlignment.Stretch;
        return card;
    }

    /// <summary>"25 checks ran · 3 worth a look (2 from checks, 1 from the scan) · 2 couldn't run · last run 18:17" – counts what the list shows.</summary>
    static string NoticedSummary(int shown,int fromChecks,int fromScan)
    {
        try
        {
            var c=InsightWatch.Counts();
            if(InsightWatch.Running||c.Ran==0)
            {
                string s=InsightWatch.Summary();
                return shown>0?$"{s} · {shown} worth a look":s;
            }
            string what=shown==0?"nothing to look at"
                :fromChecks>0&&fromScan>0?$"{shown} worth a look ({fromChecks} from checks, {fromScan} from the scan)"
                :$"{shown} worth a look";
            string when=c.Last is {} t?(t.Date==DateTime.Today?$"last run {t:HH:mm}":$"last run {t:d MMM HH:mm}"):"";
            return string.Join(" · ",new[]{$"{c.Ran} checks ran",what,c.Failed>0?$"{c.Failed} couldn't run":"",when}.Where(x=>x.Length>0));
        }
        catch{return "Learned on this PC from its own history";}
    }

    static Button LinkButton(string text,Action click)
    {
        var b=new Button{Content=text,FontSize=12.5,Padding=new Thickness(6,2,6,2),Background=Brushes.Transparent,BorderThickness=new Thickness(0),
            Cursor=System.Windows.Input.Cursors.Hand,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right};
        b.SetResourceReference(ForegroundProperty,"AccentLightBrush");
        b.Click+=(_,_)=>click();
        return b;
    }

    UIElement NoticeRow(FrameworkElement picture,string title,string evidence,string level,Tone tone,string action,Action open,Button hide)
    {
        var row=new DockPanel();
        picture.Margin=new Thickness(-4,-4,10,-4);
        DockPanel.SetDock(picture,Dock.Left);row.Children.Add(picture);
        var right=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        var pill=ListUi.Pill(level,tone,11.5);pill.Margin=new Thickness(8,0,8,0);right.Children.Add(pill);
        var go=ActionButton("Open","",open);go.ToolTip=action;go.Margin=new Thickness(0);go.Padding=new Thickness(12,6,12,6);right.Children.Add(go);
        right.Children.Add(hide);
        DockPanel.SetDock(right,Dock.Right);row.Children.Add(right);
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var t=Text(title,14,true);t.TextWrapping=TextWrapping.NoWrap;t.TextTrimming=TextTrimming.CharacterEllipsis;text.Children.Add(t);
        var e=Text(evidence,12);e.TextWrapping=TextWrapping.NoWrap;e.TextTrimming=TextTrimming.CharacterEllipsis;e.ToolTip=evidence;text.Children.Add(e);
        row.Children.Add(text);
        var box=new Border{Child=row,Padding=new Thickness(12,8,10,8),Margin=new Thickness(0,0,0,8),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12)};
        box.SetResourceReference(Border.BackgroundProperty,"InputBrush");box.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        return box;
    }

    /// <summary>One "what was checked" chip: a tinted rounded tile with the state in a small circle, the name and a tiny second line.</summary>
    static Border CheckChip(CheckedItem item)
    {
        var (tone,glyph,tint,edge)=item.Kind switch
        {
            CheckKind.Important=>(Tone.Bad,"!",(byte)0x24,(byte)0x55),
            CheckKind.Found=>(Tone.Warn,"\u26A0",(byte)0x22,(byte)0x55),
            CheckKind.Ok=>(Tone.Good,"\u2713",(byte)0x14,(byte)0x30),
            CheckKind.Failed=>(Tone.Neutral,"\u2013",(byte)0x16,(byte)0x30),
            _=>(Tone.Neutral,"\u25CB",(byte)0,(byte)0),
        };
        var c=ToneOf(tone);
        var circle=new Border{Width=20,Height=20,CornerRadius=new CornerRadius(10),Background=new SolidColorBrush(Color.FromArgb(0x33,c.R,c.G,c.B)),
            Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center,
            Child=new TextBlock{Text=glyph,FontSize=11,FontWeight=FontWeights.Bold,Foreground=new SolidColorBrush(c),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
        var row=new DockPanel();
        DockPanel.SetDock(circle,Dock.Left);row.Children.Add(circle);
        var words=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var name=new TextBlock{Text=item.Name,FontSize=12.5,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis};
        name.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");words.Children.Add(name);
        var note=new TextBlock{Text=item.Note,FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis};
        note.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");words.Children.Add(note);
        row.Children.Add(words);
        var chip=new Border{Child=row,CornerRadius=new CornerRadius(10),Padding=new Thickness(10,6,10,6),Margin=new Thickness(0,0,8,8),BorderThickness=new Thickness(1),
            ToolTip=item.Name+" \u2013 "+item.Detail};
        if(item.Kind==CheckKind.Pending)chip.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        else{chip.Background=new SolidColorBrush(Color.FromArgb(tint,c.R,c.G,c.B));chip.BorderBrush=new SolidColorBrush(Color.FromArgb(edge,c.R,c.G,c.B));}
        string state=item.Kind switch{CheckKind.Important=>"important",CheckKind.Found=>"worth a look",CheckKind.Ok=>"fine",CheckKind.Failed=>"couldn't check",_=>"not checked yet"};
        System.Windows.Automation.AutomationProperties.SetName(chip,$"{item.Name}: {state}, {item.Note}");
        return chip;
    }

    /// <summary>
    /// Lays the chips out in <see cref="Columns"/> equal columns and shows as many rows as fit the height it is given
    /// (asking for only <see cref="MinRows"/> rows itself, so it fills the card instead of making it taller), then a
    /// "+N more · Show all ›" link (the last child) for the rest.
    /// </summary>
    sealed class ChipFit(Button more):Panel
    {
        public int Columns{get;set;}=3;
        public int MinRows{get;set;}=2;
        double rowH;

        int ChipCount=>Children.Count-1;

        protected override Size MeasureOverride(Size available)
        {
            double w=double.IsInfinity(available.Width)?600:available.Width;
            double colW=w/Columns;
            rowH=0;
            for(int i=0;i<ChipCount;i++){Children[i].Measure(new Size(colW,double.PositiveInfinity));rowH=Math.Max(rowH,Children[i].DesiredSize.Height);}
            more.Measure(new Size(w,double.PositiveInfinity));
            int rows=(ChipCount+Columns-1)/Columns;
            double h=Math.Min(rows,MinRows)*rowH+(rows>MinRows?more.DesiredSize.Height:0);
            return new Size(double.IsInfinity(available.Width)?colW*Columns:w,h);
        }

        protected override Size ArrangeOverride(Size final)
        {
            double colW=final.Width/Columns;
            int rows=(ChipCount+Columns-1)/Columns;
            int fit=rowH>0?(int)Math.Floor((final.Height+.5)/rowH):rows;
            int shownRows=rows<=fit?rows:Math.Max(1,(int)Math.Floor((final.Height-more.DesiredSize.Height+.5)/rowH));
            int shown=Math.Min(ChipCount,shownRows*Columns);
            var away=new Rect(-10000,-10000,0,0);
            for(int i=0;i<ChipCount;i++)
                Children[i].Arrange(i<shown?new Rect(i%Columns*colW,i/Columns*rowH,colW,rowH):away);
            int left=ChipCount-shown;
            string text=$"+{left} more \u00B7 Show all \u203A";
            if(left>0&&!Equals(more.Content,text))more.Content=text; // only changed while shown, so its height never changes
            if(left>0)more.Arrange(new Rect(final.Width-more.DesiredSize.Width,shownRows*rowH,more.DesiredSize.Width,more.DesiredSize.Height));
            else more.Arrange(away);
            return final;
        }
    }
}
