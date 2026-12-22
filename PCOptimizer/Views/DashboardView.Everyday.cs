using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using PCOptimizer.Controls;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>
/// The Everyday Home in the approved layout: greeting and search, the health ring with what the Smart Scan found
/// and one "Fix" button (which still shows what it will do and asks first), "FusionDeck noticed", live readings
/// with small graphs, and quick tools. Gaming and Expert keep their own layouts.
/// </summary>
public partial class DashboardView
{
    readonly StackPanel everyday=new(){Margin=new Thickness(0,0,7,8)};
    readonly Grid everydayNoticed=new();
    readonly UniformGrid foundTiles=new(){Columns=4};
    readonly LiquidGauge healthGauge=new(){Width=184,Height=184,Label="PC HEALTH",SpokenName="PC health",HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    readonly LiquidGauge diskGauge=new(){Width=46,Height=46,ShowNumber=false,Waves=false,HighIsGood=false,GoodAt=75,WarnAt=90,SpokenName="Storage used",VerticalAlignment=VerticalAlignment.Center};
    readonly Button fixThings=new(){Padding=new Thickness(20,14,20,14),FontSize=18,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,8)};
    readonly UniformGrid nowGrid=new(){Columns=2},quickGrid=new(){Columns=3};
    readonly Grid middle=new(),bandGrid=new();
    FrameworkElement? bandRight,bandDial;
    readonly Dictionary<string,ActivityTrace> nowTraces=new();
    readonly TextBlock greeting=Text("",30,true);
    readonly List<(Func<string> State,TextBlock Line)> quickStates=new();

    static Border Panel(UIElement child,double padding=18)
    {
        var box=new Border{Child=child,BorderThickness=new Thickness(1),Margin=new Thickness(0,0,14,14),Padding=new Thickness(padding)};
        box.SetResourceReference(Border.BackgroundProperty,"CardBrush");box.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        box.SetResourceReference(Border.CornerRadiusProperty,"CardRadius");return box;
    }
    static Image Glass(string? name,double size)=>new(){Width=size,Height=size,Source=GlassArt.Tile(name,null,"",new FontFamily("Segoe MDL2 Assets"))};

    void BuildEveryday()
    {
        // ── greeting and search
        var top=new DockPanel{Margin=new Thickness(0,0,14,16)};
        var search=new Button{Padding=new Thickness(16,10,16,10),MinWidth=320,HorizontalContentAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,
            ToolTip="Find any tool, setting or help topic (Ctrl+K)"};
        var searchText=new StackPanel{Orientation=Orientation.Horizontal};
        var lens=Text("\uE721",15);lens.SetResourceReference(FontFamilyProperty,"IconFont");lens.Margin=new Thickness(0,0,10,0);
        searchText.Children.Add(lens);searchText.Children.Add(Text("Search tools and help…   Ctrl+K",14));
        search.Content=searchText;
        search.Click+=(_,_)=>Shell?.FocusSearch();
        DockPanel.SetDock(search,Dock.Right);top.Children.Add(search);
        var hello=new StackPanel();hello.Children.Add(greeting);
        var calm=Text("Everything is watched · nothing changes without you",14);calm.Margin=new Thickness(0,2,0,0);hello.Children.Add(calm);
        top.Children.Add(hello);
        everyday.Children.Add(top);

        // ── health band
        var band=new Border{Padding=new Thickness(26,22,26,22),Margin=new Thickness(0,0,14,16),BorderThickness=new Thickness(1)};
        band.SetResourceReference(Border.CornerRadiusProperty,"CardRadius");
        band.Background=new LinearGradientBrush(new GradientStopCollection{new(Color.FromArgb(120,0x3B,0x2A,0x8C),0),new(Color.FromArgb(50,0x1E,0x2A,0x5C),.55),new(Color.FromArgb(110,0x12,0x5A,0x7A),1)},new Point(0,0),new Point(1,1));
        band.BorderBrush=new SolidColorBrush(Color.FromArgb(90,0xA7,0x8B,0xFA));
        var g=bandGrid;
        g.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});g.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var dial=new Grid{Width=190,Height=190,Margin=new Thickness(0,0,26,0),VerticalAlignment=VerticalAlignment.Center};
        // the health "water" gauge: fills to the Smart Scan score, coloured by how good it is (number and label drawn inside)
        dial.Children.Add(healthGauge);
        g.Children.Add(dial);
        var centre=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        centre.Children.Add(Mirror(HeroTitle,26,true));
        var line=Mirror(ReportLine,14);line.Margin=new Thickness(0,4,0,14);centre.Children.Add(line);
        centre.Children.Add(foundTiles);
        Grid.SetColumn(centre,1);g.Children.Add(centre);
        var right=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(24,0,0,0),Width=250};
        fixThings.SetResourceReference(StyleProperty,"Primary");
        fixThings.SetBinding(IsEnabledProperty,new Binding("IsEnabled"){Source=FixBtn});
        fixThings.Click+=(_,_)=>Fix_Click(this,new());
        right.Children.Add(fixThings);
        var note=Text("You see each change before it happens",13);note.TextAlignment=TextAlignment.Center;note.Margin=new Thickness(0,0,0,12);right.Children.Add(note);
        var row=new UniformGrid{Columns=2};
        var scan=ActionButton("Smart scan","\uE721",()=>Scan_Click(this,new()));
        scan.SetBinding(IsEnabledProperty,new Binding("IsEnabled"){Source=ScanBtn});
        row.Children.Add(scan);row.Children.Add(ActionButton("Review","\uE8A5",ShowReport));
        right.Children.Add(row);
        Grid.SetColumn(right,2);g.Children.Add(right);bandRight=right;bandDial=dial;
        band.Child=g;
        everyday.Children.Add(band);

        // ── noticed + right now
        middle.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.35,GridUnitType.Star)});
        middle.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        middle.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        middle.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        middle.Children.Add(everydayNoticed);
        var now=new StackPanel();
        now.Children.Add(Head("Right now",Text("",12),17));
        NowCard("CPU temperature","\uE9CA",Mirror(TempText,26,true),"#FFB968",Mirror(TempDetail,12));
        NowCard("Memory","\uE964",Mirror(RamSummary,26,true),"#AE99FF",Mirror(RamDetail,12));
        NowCard("CPU load","\uE950",Mirror(CpuText,26,true),"#52E6D8",Text("Across all cores",12));
        NowCard("Storage used","\uEDA2",Mirror(DiskText,26,true),"#67CCFF",Mirror(DiskDetail,12),diskGauge);
        now.Children.Add(nowGrid);
        var nowCard=Panel(now);Grid.SetColumn(nowCard,1);middle.Children.Add(nowCard);
        everyday.Children.Add(middle);

        // ── quick tools
        var quick=new StackPanel();
        quick.Children.Add(Head("Quick tools",Text("",12),17));
        Quick("Junk cleaner","care",()=>JunkReport.Current is {} j&&JunkReport.Completed!=default?Format.Bytes(j.Sum(x=>x.SizeBytes))+" found":"Not checked yet");
        Quick("Startup apps","speed",()=>"What starts with Windows");
        Quick("Fan mode","cooling",()=>AppSettings.Current.AsusFanMode is >=0 and <=2?AsusAcpi.ModeName(AppSettings.Current.AsusFanMode):"The laptop decides");
        Quick("Battery controls","battery",()=>"Charge limit and care");
        Quick("Network repair","connections",()=>"Fix a broken connection");
        Quick("App firewall","protect",()=>"Which apps go online");
        quick.Children.Add(quickGrid);
        everyday.Children.Add(Panel(quick));

        // follow the score and the scan list
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock)).AddValueChanged(ScoreText,(_,_)=>ShowRing());
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock)).AddValueChanged(DiskText,(_,_)=>ShowDisk());
        ShowDisk();
        DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty,typeof(ItemsControl)).AddValueChanged(Findings,(_,_)=>FillFound());
        greeting.Text=Greeting();
        ShowRing();FillFound();
    }

    static string Greeting()
    {
        int h=DateTime.Now.Hour;
        return h<5?"Good night":h<12?"Good morning":h<18?"Good afternoon":"Good evening";
    }

    void NowCard(string name,string glyph,TextBlock value,string hex,TextBlock detail,FrameworkElement? side=null)
    {
        var col=new StackPanel();
        var head=new StackPanel{Orientation=Orientation.Horizontal};
        var i=Text(glyph,15,true);i.SetResourceReference(FontFamilyProperty,"IconFont");i.Foreground=new SolidColorBrush(SkinService.C(hex));i.Margin=new Thickness(0,0,8,0);
        head.Children.Add(i);head.Children.Add(Text(name,13));
        col.Children.Add(head);
        value.Margin=new Thickness(0,6,0,0);
        if(side!=null)
        {   // a small picture beside the reading (e.g. the storage "water" gauge)
            var line=new DockPanel();side.Margin=new Thickness(8,4,0,0);DockPanel.SetDock(side,Dock.Right);
            line.Children.Add(side);line.Children.Add(value);col.Children.Add(line);
        }
        else col.Children.Add(value);
        detail.Foreground=new SolidColorBrush(SkinService.C(hex));detail.TextTrimming=TextTrimming.CharacterEllipsis;detail.TextWrapping=TextWrapping.NoWrap;col.Children.Add(detail);
        var trace=new ActivityTrace{Ink=i.Foreground,Height=34,Margin=new Thickness(0,6,0,0)};
        nowTraces[name]=trace;col.Children.Add(trace);
        var card=new Border{Child=col,Padding=new Thickness(14,12,14,10),Margin=new Thickness(0,0,10,10),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12)};
        card.SetResourceReference(Border.BackgroundProperty,"InputBrush");card.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        nowGrid.Children.Add(card);
    }
    /// <summary>Feeds the small graphs on the Everyday Home.</summary>
    internal void PushNow(string name,double? value){if(nowTraces.TryGetValue(name,out var t))t.Push(value);}

    void Quick(string label,string group,Func<string> state)
    {
        var item=MainWindow.Catalog.TryGetValue(group,out var list)?list.FirstOrDefault(x=>x.Label==label):null;
        var row=new DockPanel();
        var pic=Glass(GlassArt.NameFor(label,item?.Page??""),54);pic.Margin=new Thickness(-4,-4,10,-4);
        DockPanel.SetDock(pic,Dock.Left);row.Children.Add(pic);
        var words=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        words.Children.Add(Text(label,15,true));
        var line=Text(state(),12.5);line.SetResourceReference(ForegroundProperty,"AccentLightBrush");words.Children.Add(line);
        row.Children.Add(words);
        var b=new Button{Content=row,Padding=new Thickness(14,10,14,10),Margin=new Thickness(0,0,10,10),HorizontalContentAlignment=HorizontalAlignment.Left,Height=78};
        b.Click+=(_,_)=>Shell?.OpenTool(group,label);
        System.Windows.Automation.AutomationProperties.SetName(b,label);
        quickGrid.Children.Add(b);
        quickStates.Add((state,line));
    }

    /// <summary>The health gauge follows the score; "…" or "!" (not known) shows an empty gauge with a dash.</summary>
    void ShowRing()=>healthGauge.Value=int.TryParse(ScoreText.Text,out var s)?Math.Clamp(s,0,100):double.NaN;

    void ShowDisk()=>diskGauge.Value=double.TryParse(DiskText.Text.TrimEnd('%',' '),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.CurrentCulture,out var v)?Math.Clamp(v,0,100):double.NaN;

    /// <summary>Up to four tiles from the last Smart Scan: what needs a look first, then what is fine.</summary>
    void FillFound()
    {
        foundTiles.Children.Clear();
        var list=(Findings.ItemsSource as IEnumerable<Finding>)?.ToList();
        // count only what the Fix button really does: junk files and a power-saver plan
        int act=list?.Count(f=>f.Level is "important" or "look"&&Topic(f.Title).Name is "Junk files" or "Power plan")??0;
        fixThings.Content=act>0?$"\u2728  Fix {act} thing{(act==1?"":"s")}":"\u2728  Clean up";
        if(list==null||list.Count==0)
        {
            var wait=Text("Run Smart scan to check this PC. It only looks – nothing is changed.",14);
            wait.Margin=new Thickness(0,6,0,0);foundTiles.Children.Add(wait);foundTiles.Columns=1;return;
        }
        var shown=list.Take(4).ToList();
        foundTiles.Columns=Math.Max(1,shown.Count);
        foreach(var f in shown)foundTiles.Children.Add(FoundTile(f));
        foreach(var (state,line) in quickStates)line.Text=state();
        FillNoticed();
    }

    static (string Name,string? Picture,string Page) Topic(string title)
    {
        string t=title.ToLowerInvariant();
        if(t.Contains("junk"))return ("Junk files","trash","cleaner");
        if(t.Contains("start"))return ("Start-up apps","rocket","startup");
        if(t.Contains("memory"))return ("Memory","chip","performance");
        if(t.Contains("drive")||t.Contains("free"))return ("Storage","chart","tools");
        if(t.Contains("battery"))return ("Battery","battery","battery");
        if(t.Contains("antivirus"))return ("Antivirus","shield","protect");
        if(t.Contains("vault"))return ("Vault","shield","vault");
        if(t.Contains("power plan"))return ("Power plan","bolt","performance");
        if(t.Contains("hot")||t.Contains("fan"))return ("Fan & cooling","fan","cooling");
        if(t.Contains("device"))return ("Devices","chip","hardware");
        if(t.Contains("tor")||t.Contains("network"))return ("Network","wifi","connections");
        return ("Check","bulb","");
    }

    Button FoundTile(Finding f)
    {
        var (name,picture,page)=Topic(f.Title);
        // the scan's title without its leading symbol
        string words=f.Title;
        int space=words.IndexOf(' ');
        if(space>0&&!char.IsLetterOrDigit(words[0]))words=words[(space+1)..];
        var (tone,glyph)=f.Level switch
        {
            "important"=>(ListUi.Tone.Bad,"!"),
            "look"=>(ListUi.Tone.Warn,"\u26A0"),
            "ok"=>(ListUi.Tone.Good,"\u2713"),
            _=>(ListUi.Tone.Neutral,"\u2713"),
        };
        bool attention=f.Level is "important" or "look";
        string verdict=f.Verdict;
        if(attention&&ScanHidden(f)){attention=false;tone=ListUi.Tone.Neutral;glyph="\u2713";verdict="Reviewed";} // hidden on "FusionDeck noticed"

        var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
        var head=new TextBlock{Text=name,FontSize=13,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
        head.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
        stack.Children.Add(head);
        var pic=Glass(picture,56);pic.Margin=new Thickness(0,8,0,6);stack.Children.Add(pic);
        var value=new TextBlock{Text=ShortValue(f,name),FontSize=12.5,HorizontalAlignment=HorizontalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,TextAlignment=TextAlignment.Center};
        value.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
        stack.Children.Add(value);
        var pill=ListUi.Pill(glyph+"  "+verdict,tone,12.5);
        pill.CornerRadius=new CornerRadius(10);pill.Padding=new Thickness(10,4,10,4);pill.Margin=new Thickness(0,10,0,0);
        pill.HorizontalAlignment=HorizontalAlignment.Center;
        if(pill.Child is TextBlock pt){pt.TextWrapping=TextWrapping.NoWrap;pt.TextTrimming=TextTrimming.CharacterEllipsis;}
        stack.Children.Add(pill);

        // inner card: padding all round; tiles that need a look get a faint tint and a bar on the left in their tone
        var card=new Border{Child=stack,Padding=new Thickness(14),CornerRadius=new CornerRadius(12),BorderThickness=new Thickness(attention?3:0,0,0,0)};
        if(attention)
        {
            var c=(TryFindResource(tone==ListUi.Tone.Bad?"BadBrush":"WarnBrush") as SolidColorBrush)?.Color??Color.FromRgb(0xF5,0xB0,0x4A);
            card.BorderBrush=new SolidColorBrush(c);
            card.Background=new LinearGradientBrush(Color.FromArgb(0x26,c.R,c.G,c.B),Color.FromArgb(0x08,c.R,c.G,c.B),90);
        }
        var tile=new Button{Content=card,Padding=new Thickness(0),Margin=new Thickness(0,0,10,0),HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch,
            ToolTip=words+(f.Detail.Length>0?"\n"+f.Detail:"")};
        System.Windows.Automation.AutomationProperties.SetName(tile,name+": "+verdict+", "+value.Text);
        tile.Click+=(_,_)=>{if(page.Length>0)Shell?.Navigate(page);else ShowReport();};
        return tile;
    }

    /// <summary>One short reading for a tile ("25 apps", "490 MB", "65% used"), taken from the scan's own title and detail.</summary>
    static string ShortValue(Finding f,string topic)
    {
        string t=f.Title;
        System.Text.RegularExpressions.Match m;
        switch(topic)
        {
            case "Start-up apps":
                m=System.Text.RegularExpressions.Regex.Match(t,@"(\d+)\s*apps?");
                if(m.Success)return m.Groups[1].Value+(m.Groups[1].Value=="1"?" app":" apps");
                break;
            case "Junk files":
                m=System.Text.RegularExpressions.Regex.Match(t,@"\d[\d.,]*\s*(B|KB|MB|GB|TB)\b");
                if(m.Success)return m.Value;
                break;
            case "Storage":
                m=System.Text.RegularExpressions.Regex.Match(t,@"(\d+)%\s*free");
                if(m.Success&&int.TryParse(m.Groups[1].Value,out var free))return $"{100-free}% used";
                break;
            case "Memory":
                m=System.Text.RegularExpressions.Regex.Match(t,@"(\d+)%");
                if(m.Success)return m.Groups[1].Value+"% used";
                break;
            case "Battery":
                m=System.Text.RegularExpressions.Regex.Match(t,@"(\d+)%");
                if(m.Success)return m.Groups[1].Value+"% health";
                break;
            case "Power plan":
                m=System.Text.RegularExpressions.Regex.Match(t,"(?:\"|: )([^\"]+)\"?$");
                if(m.Success)return m.Groups[1].Value.Trim();
                break;
            case "Fan & cooling":
                m=System.Text.RegularExpressions.Regex.Match(t,@"\d+\s*°C");
                if(m.Success)return m.Value;
                break;
        }
        // otherwise the first short phrase of the detail, or of the title
        string from=f.Detail.Length>0&&topic is "Vault" or "Antivirus" or "Devices" or "Check"?f.Detail:t;
        int sp=from.IndexOf(' ');
        if(sp>0&&!char.IsLetterOrDigit(from[0]))from=from[(sp+1)..];
        int cut=from.IndexOfAny(['.','–','(',':',',']);
        if(cut>3)from=from[..cut];
        from=from.Trim();
        return from.Length>26?from[..25].TrimEnd()+"…":from;
    }

    void LayoutEveryday()
    {
        double w=ActualWidth;
        bool narrow=w<900;
        var nowCard=middle.Children[1];
        Grid.SetColumn(nowCard,narrow?0:1);Grid.SetRow(nowCard,narrow?1:0);
        Grid.SetColumnSpan(nowCard,narrow?2:1);Grid.SetColumnSpan(everydayNoticed,narrow?2:1);
        quickGrid.Columns=w<620?1:w<900?2:3;
        if(bandRight!=null&&bandDial!=null)
        {
            bool stack=w<1150;
            Grid.SetColumn(bandRight,stack?1:2);Grid.SetRow(bandRight,stack?1:0);
            bandRight.Margin=stack?new Thickness(0,16,0,0):new Thickness(24,0,0,0);
            bandRight.HorizontalAlignment=stack?HorizontalAlignment.Left:HorizontalAlignment.Stretch;
            bandDial.Visibility=w<700?Visibility.Collapsed:Visibility.Visible;
        }
        if(foundTiles.Children.Count>1)foundTiles.Columns=w<900?2:Math.Min(4,foundTiles.Children.Count);
    }
}
