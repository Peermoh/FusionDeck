using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using PCOptimizer.Helpers;
using PCOptimizer.Services;
using PCOptimizer.Views;

namespace PCOptimizer;

/// <summary>
/// Section pages (Cooling, Performance, …) in the approved layout: a header band with live readings, the
/// "FusionDeck noticed" note for this section, then one card per tool with a glass picture, what it does and
/// – where FusionDeck knows it without asking the hardware – its current state.
/// </summary>
public partial class MainWindow
{
    static ControlTemplate? cardTemplate;
    static ControlTemplate CardTemplate()=>cardTemplate??=(ControlTemplate)XamlReader.Parse(
        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>"+
        "<Border x:Name='bd' Background='{DynamicResource CardBrush}' BorderBrush='{DynamicResource BorderBrush}' BorderThickness='1' CornerRadius='{DynamicResource CardRadius}' Padding='18,16,18,14'>"+
        "<ContentPresenter/></Border><ControlTemplate.Triggers>"+
        "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bd' Property='Background' Value='{DynamicResource CardHoverBrush}'/><Setter TargetName='bd' Property='BorderBrush' Value='{DynamicResource AccentBrush}'/></Trigger>"+
        "<Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='bd' Property='BorderBrush' Value='{DynamicResource AccentLightBrush}'/><Setter TargetName='bd' Property='BorderThickness' Value='2'/></Trigger>"+
        "<Trigger Property='IsPressed' Value='True'><Setter TargetName='bd' Property='Opacity' Value='0.85'/></Trigger>"+
        "</ControlTemplate.Triggers></ControlTemplate>");

    static TextBlock Words(string text,double size,bool strong=false,string brush="SubTextBrush")
    {
        var t=new TextBlock{Text=text,FontSize=size,TextWrapping=TextWrapping.Wrap,FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal};
        t.SetResourceReference(TextBlock.ForegroundProperty,brush);
        return t;
    }
    static bool LightSkin(){try{return Application.Current.FindResource("BgBrush") is SolidColorBrush b&&Aurora.Light(b.Color);}catch{return false;}}
    static FontFamily IconFamily(){try{return (FontFamily)Application.Current.FindResource("IconFont");}catch{return new FontFamily("Segoe MDL2 Assets");}}
    static Color Hex(string hex){try{return (Color)ColorConverter.ConvertFromString(hex);}catch{return Colors.Gray;}}

    internal static UserControl MakeLauncher(string title,LaunchItem[] items,Action<LaunchItem> open,string? group=null)
    {
        var view=new UserControl();
        var page=new StackPanel{Margin=new Thickness(0,0,12,16),MaxWidth=1500};
        view.Content=new ScrollViewer{Content=page,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};

        // ── header band
        string? art=GlassArt.NameFor(title,group??"");
        var (light,dark)=GlassArt.ColorsOf(art);
        var band=new Border{Padding=new Thickness(26,22,26,22),Margin=new Thickness(0,0,0,16),BorderThickness=new Thickness(1)};
        band.SetResourceReference(Border.CornerRadiusProperty,"CardRadius");
        band.Background=new LinearGradientBrush(new GradientStopCollection{
            new(Color.FromArgb(90,dark.R,dark.G,dark.B),0),new(Color.FromArgb(28,dark.R,dark.G,dark.B),.6),new(Color.FromArgb(70,dark.R,dark.G,dark.B),1)},new Point(0,0),new Point(1,1));
        band.BorderBrush=new SolidColorBrush(Color.FromArgb(110,light.R,light.G,light.B));
        var bandGrid=new Grid();
        bandGrid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        bandGrid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var left=new StackPanel();
        var titleRow=new StackPanel{Orientation=Orientation.Horizontal};
        titleRow.Children.Add(new Image{Width=76,Height=76,Margin=new Thickness(-6,-6,8,-6),Source=GlassArt.Tile(art,null,"",IconFamily())});
        var heading=Words(title,34,true,"TextBrush");heading.VerticalAlignment=VerticalAlignment.Center;heading.TextWrapping=TextWrapping.NoWrap;
        titleRow.Children.Add(heading);
        left.Children.Add(titleRow);
        var about=ToolText.For(title)?.Description;
        if(!string.IsNullOrEmpty(about)){var a=Words(about,15.5,false,"TextBrush");a.Opacity=.86;a.Margin=new Thickness(0,12,0,0);a.MaxWidth=720;a.HorizontalAlignment=HorizontalAlignment.Left;left.Children.Add(a);}
        var chips=new WrapPanel{Margin=new Thickness(0,16,0,0)};
        left.Children.Add(chips);
        bandGrid.Children.Add(left);
        var bigArt=new Image{Width=170,Height=170,Margin=new Thickness(24,-10,10,-10),Opacity=.95,Source=GlassArt.Tile(art,null,"",IconFamily()),VerticalAlignment=VerticalAlignment.Center};
        Grid.SetColumn(bigArt,1);
        bandGrid.Children.Add(bigArt);
        band.Child=bandGrid;
        page.Children.Add(band);

        // ── the note for this section (from the Insight engine)
        var notice=new ContentControl();
        page.Children.Add(notice);

        // ── tool cards
        var grid=new UniformGrid{Columns=3,Margin=new Thickness(0,0,-14,0)};
        page.Children.Add(grid);
        object? lastRule=null;
        var statusLines=new List<(LaunchItem Item,TextBlock Line,Border Pill,TextBlock PillText)>();
        foreach(var item in items)
        {
            var body=new DockPanel();
            var top=new DockPanel();
            var pic=new Image{Width=66,Height=66,Margin=new Thickness(-6,-6,10,0),VerticalAlignment=VerticalAlignment.Top,Source=LauncherArt.Picture(item,null,IconFamily())};
            DockPanel.SetDock(pic,Dock.Left);top.Children.Add(pic);
            var words=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            words.Children.Add(Words(item.Label,17,true,"TextBrush"));
            var d=Words(ToolText.For(item.Label)?.Description??LauncherArt.Caption(item),13);d.Margin=new Thickness(0,4,0,0);d.MaxHeight=60;d.TextTrimming=TextTrimming.CharacterEllipsis;
            words.Children.Add(d);
            top.Children.Add(words);
            DockPanel.SetDock(top,Dock.Top);body.Children.Add(top);
            var rule=new Border{Height=1,Margin=new Thickness(0,12,0,10),Opacity=.7};
            rule.SetResourceReference(Border.BackgroundProperty,"BorderBrush");
            DockPanel.SetDock(rule,Dock.Top);body.Children.Add(rule);
            var foot=new DockPanel{VerticalAlignment=VerticalAlignment.Bottom};
            var pillText=new TextBlock{FontSize=12.5,FontWeight=FontWeights.SemiBold};
            var pill=new Border{CornerRadius=new CornerRadius(11),Padding=new Thickness(10,3,10,3),Child=pillText,Visibility=Visibility.Collapsed};
            DockPanel.SetDock(pill,Dock.Right);foot.Children.Add(pill);
            var line=Words("",12.5);line.TextWrapping=TextWrapping.NoWrap;line.TextTrimming=TextTrimming.CharacterEllipsis;line.VerticalAlignment=VerticalAlignment.Center;
            foot.Children.Add(line);
            body.Children.Add(foot);
            var card=new Button{Content=body,Tag=item,Template=CardTemplate(),Margin=new Thickness(0,0,14,14),HorizontalContentAlignment=HorizontalAlignment.Stretch,
                VerticalContentAlignment=VerticalAlignment.Stretch,Cursor=System.Windows.Input.Cursors.Hand,MinHeight=150,ToolTip=LauncherArt.Caption(item)};
            System.Windows.Automation.AutomationProperties.SetName(card,item.Label);
            card.Click+=(_,_)=>open(item);
            Motion.Lift(card);
            grid.Children.Add(card);
            statusLines.Add((item,line,pill,pillText));
        }

        void Fit()
        {
            double w=view.ActualWidth;
            grid.Columns=w>=700?3:w>=480?2:1;
            bigArt.Visibility=w>=860?Visibility.Visible:Visibility.Collapsed;
        }
        view.SizeChanged+=(_,_)=>Fit();

        void Refresh()
        {
            foreach(var (item,line,pill,text) in statusLines)
            {
                var (words,tag,hue)=CardState(item);
                line.Text=words;
                pill.Visibility=tag==null?Visibility.Collapsed:Visibility.Visible;
                if(tag==null)continue;
                // on / off reads by its mark too, not by colour alone
                text.Text=tag is "Off" or "Not set"?"\u25CB "+tag:tag=="On"?"\u25CF On":item.Label=="Fan mode"?"\u2713 "+tag:tag;
                var c=Hex(hue??"#7A7DA6");
                // light skins: a darker shade of the colour, dark skins: a lighter one (keeps the pill text readable)
                text.Foreground=new SolidColorBrush(LightSkin()
                    ?Color.FromRgb((byte)(c.R*.55),(byte)(c.G*.55),(byte)(c.B*.55))
                    :Color.FromRgb((byte)Math.Min(255,c.R+60),(byte)Math.Min(255,c.G+60),(byte)Math.Min(255,c.B+60)));
                pill.Background=new SolidColorBrush(Color.FromArgb(50,c.R,c.G,c.B));
                pill.BorderBrush=new SolidColorBrush(Color.FromArgb(hue==null?(byte)0:(byte)110,c.R,c.G,c.B));
                pill.BorderThickness=new Thickness(1);
            }
            var note=group==null?null:Notice(group,view);
            notice.Content=note;
            // a new note for this section: a short glow so it gets a look (not repeated for the same note)
            var rule=(note as FrameworkElement)?.Tag;
            if(note is FrameworkElement shown&&!Equals(rule,lastRule))shown.Dispatcher.BeginInvoke(()=>Motion.Attention(shown),System.Windows.Threading.DispatcherPriority.Loaded);
            lastRule=rule;
            if(view.IsVisible)_=FillChips(chips,group,items.Length);
        }
        void Changed()=>view.Dispatcher.BeginInvoke(Refresh);
        view.Loaded+=(_,_)=>{InsightEngine.Changed+=Changed;Refresh();Fit();_=FillChips(chips,group,items.Length);};
        view.Unloaded+=(_,_)=>InsightEngine.Changed-=Changed;
        return view;
    }

    /// <summary>What a tool card says at the bottom: only things FusionDeck already knows (no hardware reads).</summary>
    static (string Line,string? Pill,string? Hue) CardState(LaunchItem item)
    {
        var s=AppSettings.Current;
        try
        {
            switch(item.Label)
            {
                case "Fan mode":
                    return s.AsusFanMode is >=0 and <=2?("Set by FusionDeck",AsusAcpi.ModeName(s.AsusFanMode),"#22B8CF"):("The laptop decides","Not set",null);
                case "Temperature limit":
                    return s.ThermalGuardEnabled?($"Guard set to {s.ThermalThreshold} °C","On","#2FB344"):("Guard is off","Off",null);
                case "Junk cleaner":
                    if(JunkReport.Current is {} found&&JunkReport.Completed!=default)
                        return ($"Checked {(JunkReport.Completed.Date==DateTime.Today?"today "+JunkReport.Completed.ToString("t"):JunkReport.Completed.ToString("d MMM"))}",Format.Bytes(found.Sum(x=>x.SizeBytes)),"#94D82D");
                    return ("Not checked yet",null,null);
            }
        }
        catch{}
        return (LauncherArt.Caption(item),null,null);
    }

    static UIElement? Notice(string group,FrameworkElement owner)
    {
        var note=InsightEngine.Current().FirstOrDefault(i=>i.Group==group);
        if(note==null)return null;
        var c=Hex(note.Hue);
        var box=new Border{Padding=new Thickness(18,14,18,14),Margin=new Thickness(0,0,0,16),BorderThickness=new Thickness(1),
            Background=new SolidColorBrush(Color.FromArgb(34,c.R,c.G,c.B)),BorderBrush=new SolidColorBrush(Color.FromArgb(120,c.R,c.G,c.B))};
        box.SetResourceReference(Border.CornerRadiusProperty,"CardRadius");
        box.Tag=note.Rule;
        var row=new DockPanel();
        var pic=InsightsView.Picture(note.Picture,52);pic.Margin=new Thickness(-4,-4,12,-4);pic.VerticalAlignment=VerticalAlignment.Center;
        DockPanel.SetDock(pic,Dock.Left);row.Children.Add(pic);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,0,0)};
        var later=new Button{Content="Not now",Margin=new Thickness(0,0,8,0),Padding=new Thickness(14,7,14,7)};
        later.Click+=(_,_)=>InsightEngine.NotNow(note.Rule);
        var act=new Button{Content=note.ActionLabel,Padding=new Thickness(14,7,14,7)};
        act.SetResourceReference(StyleProperty,"Primary");
        act.Click+=(_,_)=>InsightsView.Act(note,owner);
        buttons.Children.Add(later);buttons.Children.Add(act);
        DockPanel.SetDock(buttons,Dock.Right);row.Children.Add(buttons);
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        text.Children.Add(Words("FusionDeck noticed: "+note.Title,15,true,"TextBrush"));
        var detail=Words(note.Detail,13);detail.Margin=new Thickness(0,3,0,0);
        text.Children.Add(detail);
        var why=new TextBlock{Text="Why? See the readings on the Insights page ›",FontSize=13,Margin=new Thickness(0,4,0,0),Cursor=System.Windows.Input.Cursors.Hand,
            Foreground=new SolidColorBrush(LightSkin()?Color.FromRgb((byte)(c.R*.5),(byte)(c.G*.5),(byte)(c.B*.5)):Color.FromRgb((byte)Math.Min(255,c.R+40),(byte)Math.Min(255,c.G+40),(byte)Math.Min(255,c.B+40)))};
        why.MouseLeftButtonUp+=(_,_)=>(Window.GetWindow(owner) as MainWindow)?.Navigate("insights");
        text.Children.Add(why);
        row.Children.Add(text);
        box.Child=row;
        return box;
    }

    /// <summary>A reading in the header band: big bold value over a small grey label (tone = a skin brush such as "GoodBrush").</summary>
    static Border Chip(string value,string label,string? tone=null)
    {
        var stack=new StackPanel();
        var v=new TextBlock{Text=value,FontSize=24,FontWeight=FontWeights.SemiBold};
        v.SetResourceReference(TextBlock.ForegroundProperty,tone??"TextBrush");
        stack.Children.Add(v);
        var l=Words(label,12);l.Margin=new Thickness(0,2,0,0);
        stack.Children.Add(l);
        var chip=new Border{Child=stack,Padding=new Thickness(18,10,22,10),Margin=new Thickness(0,0,12,8),MinWidth=150,
            CornerRadius=new CornerRadius(14),BorderThickness=new Thickness(tone==null?1:1.5)};
        chip.SetResourceReference(Border.BackgroundProperty,"PopupBrush");
        chip.SetResourceReference(Border.BorderBrushProperty,tone??"BorderBrush");
        return chip;
    }

    /// <summary>Live readings in the header band (read off the UI thread).</summary>
    static async Task FillChips(WrapPanel chips,string? group,int tools)
    {
        double? temp=null;int? rpm=null;int mode=-1;bool? ac=null;int? charge=null;
        if(group is "cooling" or "speed" or "gaming" or "battery")
            await Task.Run(()=>{
                try{temp=TemperatureService.ReadCelsius();}catch{}
                try{var a=AsusAcpi.Instance;if(a!=null){rpm=a.FanRpm(AsusAcpi.CpuFan);mode=a.EffectiveMode().Mode;}}catch{}
                try{
                    var ps=System.Windows.Forms.SystemInformation.PowerStatus;
                    if(ps.BatteryChargeStatus!=System.Windows.Forms.BatteryChargeStatus.NoSystemBattery){
                        ac=ps.PowerLineStatus==System.Windows.Forms.PowerLineStatus.Online;
                        if(ps.BatteryLifePercent is >=0 and <=1)charge=(int)Math.Round(ps.BatteryLifePercent*100);
                    }
                }catch{}
            });
        chips.Children.Clear();
        string heat(double t)=>t<60?"cool":t<80?"warm":"hot";
        string? heatColour(double t)=>t<60?null:t<80?"WarnBrush":"BadBrush";
        if(group is "cooling" or "speed" or "gaming"&&temp is >0)chips.Children.Add(Chip($"{temp:0} \u00b0C","CPU now \u00b7 "+heat(temp.Value),heatColour(temp.Value)));
        if(group is "cooling" or "gaming"&&rpm!=null)chips.Children.Add(Chip($"{rpm:N0} RPM","fan"+(mode>=0?" \u00b7 "+AsusAcpi.ModeName(mode):"")));
        if(group=="speed"&&mode>=0)chips.Children.Add(Chip(AsusAcpi.ModeName(mode),"fan mode"));
        if(group=="battery"&&charge!=null)chips.Children.Add(Chip($"{charge} %",ac==true?"plugged in":"on battery",ac==true?"GoodBrush":null));
        bool guard=AppSettings.Current.ThermalGuardEnabled,sensed=temp is >0;
        if(group=="cooling")chips.Children.Add(Chip(guard?"\u25CF On":"\u25CB Off",guard&&!sensed?"temperature guard · no reading":"temperature guard",guard&&sensed?"GoodBrush":null));
        chips.Children.Add(Chip(tools.ToString(),tools==1?"tool here":"tools here"));
    }
}
