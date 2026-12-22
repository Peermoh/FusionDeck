using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using PCOptimizer.Helpers;
using PCOptimizer.Services;
using PCOptimizer.Views;

namespace PCOptimizer;

public partial class MainWindow
{
    internal record LaunchItem(string Label,string Page,string Glyph,string? Option=null,string? Tab=null);
    internal static IEnumerable<LaunchItem> Entries(string group)
    {
        return Catalog[group].Where(VisibleTool);
    }
    static bool VisibleTool(LaunchItem item)=>(AppSettings.Current.VaultMenuVisible||item.Page is not ("vault" or "passwords"))&&DeviceCaps.ToolVisible(item.Option??item.Tab)&&DeviceCaps.ToolVisible(item.Label);
    static readonly Lazy<Dictionary<string,List<LaunchItem>>> Tools=new(BuildCatalog);
    internal static Dictionary<string,List<LaunchItem>> Catalog=>Tools.Value;
    static Dictionary<string,List<LaunchItem>> BuildCatalog()
    {
        var result=Sections.Keys.ToDictionary(group=>group,group=>new List<LaunchItem>(group switch{
            "speed"=>[
                new("Power plan","performance","\uE945","Power plan"),
                new("CPU power limits","asus","\uE945","CPU power limits"),
                new("Speed limits","thermal","\uEC4A","CPU & GPU speed limits"),
                new("CPU undervolt","thermal","\uE945","CPU efficiency tuning"),
                new("Memory usage","performance","\uE964","Top memory users"),
                new("Windows tweaks","performance","\uE713","Windows tweaks"),
                new("Startup apps","startup","\uE7E8",null,"Apps"),
                new("Startup services","startup","\uE90F",null,"Services that start automatically")],
            "cooling"=>[
                new("Live sensors","thermal","\uE9D9","Hardware overview"),
                new("Fan mode","thermal","\uE7F8","Fan mode"),
                new("Fan control","thermal","\uE713","Fan control method"),
                new("Fan curve","thermal","\uE9D2","Fan curve"),
                new("Temperature limit","thermal","\uE7A3","Temperature threshold"),
                new("Stress test","thermal","\uE9CA","CPU stress test")],
            "gaming"=>[
                new("Game profiles","kitgame","\uE7FC",null,"Smart gaming mode"),
                new("Game FPS","performance","\uE9D9","Game FPS"),
                new("Game history","performance","\uE81C","Game history"),
                new("Session reports","performance","\uE9D2","Session reports")],
            "battery"=>[
                new("Battery controls","sysinfo","\uE83F",null,"Battery controls"),
                new("Battery health","sysinfo","\uE83A",null,"Battery health"),
                new("Battery history","performance","\uE83F","Battery history"),
                new("Shutdown timer","tools","\uE823",null,"Shutdown timer")],
            "hardware"=>[
                new("System report","sysinfo","\uE946",null,"Full report"),
                new("GPU mode","asus","\uE950","GPU mode"),
                new("Display","asus","\uE7F4","Screen"),
                new("Keyboard light","asus","\uE765","Keyboard backlight"),
                new("RGB effects","asus","\uE790","Keyboard effects"),
                new("Firmware","asus","\uE772","Manufacturer controls"),
                new("Driver updates","sysinfo","\uE895",null,"Driver updates")],
            "connections"=>[
                new("Live traffic","network","\uE9D9","Live app traffic"),
                new("Live connections","firewall","\uE774",null,"Live connections"),
                new("Connection log","firewall","\uE9D2",null,"Connection log"),
                new("App bandwidth","network","\uEC4A","App bandwidth"),
                new("Downloads","network","\uE896","Download with a speed limit"),
                new("App focus","network","\uE773","App focus"),
                new("Network repair","network","\uE90F","Quick fixes"),
                new("Ping & jitter","network","\uE701","Connection quality"),
                new("DNS switcher","network","\uE774","DNS benchmark & switcher"),
                new("Tor","torvpn","\uE774",null,"Tor network"),
                new("WireGuard","torvpn","\uE72E",null,"WireGuard VPN"),
                new("Psiphon","torvpn","\uE909",null,"Psiphon"),
                new("Windows VPN","torvpn","\uE705",null,"Windows VPNs")],
            "care"=>[
                new("Junk cleaner","cleaner","\uE74D"),
                new("Uninstaller","tools","\uE74D",null,"Uninstaller"),
                new("Large files","tools","\uEDA2",null,"Large files"),
                new("Duplicate files","tools","\uE8C8",null,"Duplicate files"),
                new("Optimize drives","tools","\uE7F1",null,"Optimize drives"),
                new("Right-click menu","tools","\uE8A5",null,"Right-click menu"),
                new("System Restore","performance","\uE777","System Restore")],
            "protect"=>[
                new("Privacy eraser","privacy","\uE75C",null,"Privacy eraser"),
                new("Privacy switches","privacy","\uE713",null,"Privacy switches"),
                new("File shredder","privacy","\uE74D",null,"File shredder"),
                new("Password generator","privacy","\uE8D7",null,"Password generator"),
                new("App firewall","firewall","\uEA18",null,"Other apps"),
                new("Windows apps","firewall","\uE71D",null,"Windows apps"),
                new("Vault","vault","\uE72E"),
                new("Passwords","passwords","\uE8D7")],
            "insight"=>[
                new("Performance comparison","performance","\uEC4A","CPU and RAM before and after"),
                new("Activity log","log","\uE9D2"),
                new("Self-test","selftest","\uE73E")],
            _=>[]}));
        foreach(var (group,section) in Sections)
        foreach(var key in section.Pages.Where(k=>k!="kitgame"&&ToolkitView.Pages.ContainsKey(k)))
        foreach(var tab in ToolkitView.Pages[key].Tabs)
        {
            string owner=tab switch{"Cooling health"=>"cooling","Shader caches"=>"gaming",_=>group};
            string label=tab=="Crash detective"?"Crash analysis":tab;
            result[owner].Add(new(label,key,SectionGlyph.For(tab),null,tab));
        }
        return result;
    }

    internal static string CategoryTitle(string key)=>Sections[key].Title;
    internal readonly List<(string Group,LaunchItem Tool)> RecentTools=new();
    void RememberTool(string group,LaunchItem item)
    {
        parent=group;
        BackButton.Content=Sections[group].Title;
        foreach(var rb in NavPanel.Children.OfType<RadioButton>().Where(b=>Sections.ContainsKey((string)b.Tag)))
        {
            bool on=(string)rb.Tag==group&&rb.IsChecked!=true;
            if(on)rb.SetResourceReference(ForegroundProperty,"TextBrush");
            else rb.ClearValue(ForegroundProperty);
            MarkSection(rb,on);
        }
        if(item.Page is "vault" or "passwords")return;
        RecentTools.RemoveAll(x=>x.Tool==item);
        RecentTools.Insert(0,(group,item));
        if(RecentTools.Count>5)RecentTools.RemoveAt(5);
    }
    LaunchItem? openingTool;
    internal void OpenEntry(string group,LaunchItem item){
        if(!VisibleTool(item))return;
        openingTool=item;
        try{Navigate(item.Page);}finally{openingTool=null;}
        if(PageHost.Content is not UserControl page)return;
        if(item.Option!=null)ToolSelection.For(page)?.Select(item.Option);
        if(item.Tab!=null){
            if(page is ToolkitView toolkit)toolkit.OpenTool(item.Tab);
            else if(Jump.FindTab(page,item.Tab) is RadioButton radio)radio.IsChecked=true;
            // Never leave the user stuck on the wrong section with the tab bar hidden.
            else if(page.FindName("FeatureTabs") is FrameworkElement tabs)tabs.Visibility=Visibility.Visible;
        }
        if(page.FindName("ToolPageHeading") is PCOptimizer.Controls.PageHeader title)title.Title=item.Label;
        RememberTool(group,item);BackCaption();BuildCrumbs(showing);
    }

    UserControl SectionPage(string group){
        var items=Entries(group).ToArray();
        return MakeLauncher(Sections[group].Title,items,item=>OpenEntry(group,item),group);
    }
}

internal static class LauncherArt
{
    static readonly string[] palette={"#31E6C0","#AE80FF","#55BBFF","#68E489","#FFAA54","#FF739E","#67E3FF","#9686FF","#42E6C6","#6CA0FF","#FFB453","#57C9FF","#A38CFF","#49DE9F","#FF7283"};
    static Color C(string hex)=>(Color)ColorConverter.ConvertFromString(hex);
    static Brush Paint(Color color)=>new SolidColorBrush(color);
    static Color Shade(Color c,double k)=>Color.FromRgb((byte)(c.R*k),(byte)(c.G*k),(byte)(c.B*k));
    static Color Tint(Color c,double f)=>Color.FromRgb((byte)(c.R+(255-c.R)*f),(byte)(c.G+(255-c.G)*f),(byte)(c.B+(255-c.B)*f));
    /// <summary>The glass tile for a tool or menu entry (the style chosen for 1.4.45); <paramref name="tint"/> recolours it for accent or plain menu icons.</summary>
    internal static DrawingImage Picture(MainWindow.LaunchItem item,Color? tint,FontFamily font)=>
        GlassArt.Tile(GlassArt.NameFor(item.Label,item.Page),tint,item.Glyph,font);
    /// <summary>The older round pictures, kept for reference; no longer shown.</summary>
    internal static DrawingImage ClassicPicture(MainWindow.LaunchItem item,Color c,FontFamily font){
        var group=new DrawingGroup();
        using(var d=group.Open()){
            var high=Tint(c,.64);var low=Shade(c,.58);var ink=Paint(Shade(c,.24));
            var gradient=new LinearGradientBrush(high,low,72);gradient.GradientStops.Add(new GradientStop(c,.57));
            var pearl=Paint(high);var bright=Paint(c);
            var rim=new Pen(pearl,1.2){LineJoin=PenLineJoin.Round};
            var glow=new RadialGradientBrush(Color.FromArgb(53,c.R,c.G,c.B),Color.FromArgb(0,c.R,c.G,c.B));
            d.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,112,112));
            d.DrawEllipse(glow,null,new Point(56,57),56,55);
            d.PushTransform(new TranslateTransform(6,6));
            void Box(double x,double y,double w,double h,double r,Brush fill,bool stroke=false)=>d.DrawRoundedRectangle(fill,stroke?rim:null,new Rect(x,y,w,h),r,r);
            void Dot(double x,double y,double r,Brush fill)=>d.DrawEllipse(fill,null,new Point(x,y),r,r);
            void Fill(string s,Brush brush,bool edge=false)=>d.DrawGeometry(brush,edge?rim:null,Geometry.Parse(s));
            void Line(string s,Brush brush,double w)=>d.DrawGeometry(null,new Pen(brush,w){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round},Geometry.Parse(s));
            void Glyph(string text,double width,double height,Brush brush){
                var ft=new FormattedText(text,System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface(font,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal),70,brush,1);
                var shape=ft.BuildGeometry(new Point());var b=shape.Bounds;if(b.IsEmpty||b.Width==0||b.Height==0)return;
                var scale=Math.Min(width/b.Width,height/b.Height);
                d.PushTransform(new MatrixTransform(scale,0,0,scale,50-(b.X+b.Width/2)*scale,50-(b.Y+b.Height/2)*scale));
                d.DrawGeometry(brush,new Pen(brush,1.35/scale){LineJoin=PenLineJoin.Round},shape);d.Pop();
            }
            switch(item.Label){
                case "Power plan":case "CPU power limits":
                    Line("M29 24 A34 34 0 1 0 75 26",bright,5);
                    Fill("M56 6 L23 55 46 55 39 91 78 40 54 40 65 6 Z",gradient,true);break;
                case "Game profiles":
                    Fill("M12 43 Q17 22 33 25 L44 29 56 29 67 25 Q83 22 88 43 L94 68 Q94 88 79 80 L63 65 37 65 21 80 Q6 88 6 68 Z",gradient,true);
                    Line("M20 46 H39 M29.5 37 V55",ink,6);Dot(67,51,4,ink);Dot(77,41,4,ink);Line("M44 57 H56",pearl,3);break;
                case "Startup apps":
                    var rocket=new TranslateTransform();
                    
                    
                    d.PushTransform(rocket);
                    Fill("M28 46 L13 51 6 67 30 64 M53 72 L49 87 33 94 36 70",bright);
                    Fill("M24 55 Q50 9 90 10 Q91 50 45 76 Z",gradient,true);
                    Dot(64,36,11,ink);Dot(64,36,7,pearl);Line("M27 73 L13 87 M37 80 L29 89 M19 64 L11 71",bright,4);d.Pop();break;
                case "Battery history":case "Battery controls":
                    Box(8,27,78,46,10,gradient,true);Box(89,41,6,18,3,bright);Box(13,32,68,36,6,ink);
                    for(int i=0;i<4;i++){
                        var cell=new ScaleTransform(1,1,24+16*i,63);
                        
                        d.PushTransform(cell);
                        if(i==3){
                            var fill=new SolidColorBrush(Shade(c,.42));
                            Box(66,37,10,26,3,fill);
                        }else Box(18+16*i,37,12,26,3,gradient);
                        d.Pop();
                    }break;
                case "Windows tweaks":case "Fan control":case "Privacy switches":
                    for(int n=0;n<3;n++){int y=26+24*n,x=n==1?67:32;Box(12,y-3,76,6,3,bright);var knob=new TranslateTransform();d.PushTransform(knob);Dot(x,y,13,ink);Dot(x,y,10,gradient);Dot(x-2,y-3,3,pearl);d.Pop();}break;
                case "Game history":case "Activity log":case "Connection log":
                    Line("M16 36 A36 36 0 1 1 18 68",gradient,8);
                    Fill("M5 21 L13 45 37 37 Z",pearl);var hand=new RotateTransform(0,51,51);d.PushTransform(hand);Line("M51 29 V51 L66 62",pearl,6);d.Pop();Dot(51,51,5,bright);break;
                case "CPU Monitor":case "CPU undervolt":
                    for(int j=0;j<5;j++){int a=27+j*11;Box(a-2,9,4,82,2,bright);Box(9,a-2,82,4,2,bright);}
                    Box(18,18,64,64,11,gradient,true);Box(26,26,48,48,7,ink);Box(33,33,34,34,5,gradient);Line("M39 46 V39 H50",pearl,2);break;
                case "Fan Control":case "Fan mode":case "Cooling health":
                    for(int j=0;j<5;j++){d.PushTransform(new RotateTransform(72*j,50,50));Fill("M49 46 C23 22 44 3 64 11 Q72 14 64 23 Q55 29 54 46 Z",gradient,true);d.Pop();}
                    Dot(50,50,11,ink);Dot(50,50,7,pearl);break;
                case "Memory usage":
                    Box(6,28,88,43,6,gradient,true);for(int i=0;i<4;i++)Box(12+20*i,35,16,25,3,ink);
                    for(int j=0;j<13;j++)if(j!=7)Box(12+6*j,65,3.5,11,1,pearl);break;
                case "System Restore":
                    Fill("M50 7 L84 20 V45 Q84 75 50 93 Q16 75 16 45 V20 Z",gradient,true);
                    Line("M35 42 A17 17 0 1 1 36 61",ink,5);Fill("M29 31 L32 49 49 43 Z",ink);break;
                case "Game FPS":case "Live traffic":case "Live sensors":case "Performance timeline":
                    Box(8,18,84,57,9,gradient,true);Box(13,23,74,46,6,ink);
                    var signal=new ScaleTransform(1,1,50,48);
                    
                    d.PushTransform(signal);Line("M21 48 H33 L41 32 52 61 62 41 68 48 H79",bright,4);d.Pop();Box(44,74,12,9,1,bright);Box(29,82,42,5,2,pearl);break;
                case "Session reports":case "System report":
                    Fill("M22 10 H61 L80 29 V88 H22 Z",gradient,true);Fill("M61 10 V30 H80 Z",pearl);
                    Box(33,54,8,21,2,ink);Box(47,43,8,32,2,ink);Box(61,35,8,40,2,ink);Line("M33 27 H48",ink,4);break;
                case "Performance comparison":
                    Line("M13 33 H84 L68 17 M87 67 H16 L32 83",gradient,9);break;
                case "Startup services":
                    Glyph("\uE713",78,78,gradient);Dot(50,50,11,bright);Dot(50,50,6,ink);break;
                case "GPU mode":
                    Box(8,27,84,46,6,gradient,true);Box(24,73,38,5,1,bright);
                    foreach(int x in new[]{32,68}){Dot(x,50,16,ink);Dot(x,50,12,bright);Dot(x,50,6,ink);}
                    Line("M7 23 V77",pearl,4);break;
                case "Temperature limit":
                    Box(39,10,22,59,11,gradient,true);Dot(50,70,20,bright);Box(46,26,8,47,4,ink);Dot(50,70,11,ink);
                    Line("M69 22 H79 M69 34 H74 M69 46 H79",pearl,3);break;
                case "Speed limits":
                    Dot(50,50,37,gradient);Dot(50,50,30,ink);Line("M50 30 V50 L68 59",pearl,5);Dot(50,50,5,bright);break;
                case "Battery health":
                    Fill("M50 85 L16 52 C-6 24 31 1 50 28 C69 1 106 24 84 52 Z",gradient,true);
                    Line("M21 48 H36 L43 35 54 63 62 48 H79",ink,4);break;
                case "Ping & jitter":
                    Line("M10 52 H26 L36 28 47 79 61 18 72 52 H90",gradient,6);Dot(10,52,5,pearl);Dot(90,52,5,pearl);break;
                case "Tor":
                    Fill("M47 10 Q47 26 23 42 C-5 75 43 106 70 82 Q95 62 73 38 L56 23 60 8 Z",gradient,true);
                    Line("M49 33 C21 58 36 81 51 79 C70 79 82 57 49 33 M50 43 V77",ink,3);break;
                case "Junk cleaner":
                    Line("M50 48 L82 13",gradient,10);Fill("M15 54 L39 39 66 66 Q43 91 6 84 L21 71 Z",gradient,true);
                    Line("M28 78 L35 68 M42 76 L47 68",ink,3);break;
                case "CPU Stress Test":case "Stress test":
                    Fill("M49 5 C81 29 54 44 74 47 L81 32 C107 89 49 108 22 73 Q7 50 32 28 Q30 43 40 46 Q57 31 49 5",gradient,true);
                    Fill("M49 47 Q77 80 51 85 Q27 81 49 47",pearl);break;
                case "App bandwidth":case "Performance Mode":
                    Line("M11 65 A40 40 0 0 1 89 65",gradient,8);
                    for(int j=0;j<5;j++){d.PushTransform(new RotateTransform(-76+j*38,50,65));Line("M50 33 V39",pearl,3);d.Pop();}
                    var needle=new RotateTransform(0,50,65);
                    d.PushTransform(needle);Line("M50 65 L70 43",bright,6);d.Pop();Dot(50,65,7,pearl);break;
                default:Glyph(item.Glyph,72,72,gradient);break;
            }
            d.Pop();
        }
        var result=new DrawingImage(group);if(result.CanFreeze)result.Freeze();return result;
    }
    internal static string Caption(MainWindow.LaunchItem item)=>item.Label switch{
        "Power plan"=>"CPU limits and power modes","Game profiles"=>"Per-game settings","Startup apps"=>"Launch at sign-in","Battery history"=>"Charge and capacity","Windows tweaks"=>"System preferences",
        "Game history"=>"Saved FPS charts","CPU Monitor"=>"Live sensor readings","Fan Control"=>"Modes and curves","Memory usage"=>"RAM by process","System Restore"=>"Recovery points",
        "Game FPS"=>"Frame counter","Session reports"=>"Record and export","Performance comparison"=>"Compare CPU and RAM","Startup services"=>"Background services","CPU Stress Test" or "Stress test"=>"Load and throttling",
        "Live sensors"=>"CPU, GPU and fans","Fan mode"=>"Cooling presets","Fan control"=>"Control method","Fan curve"=>"RPM by temperature","Temperature limit"=>"Thermal thresholds","CPU undervolt"=>"Curve trial support",
        "Speed limits"=>"CPU and GPU speed","Display"=>"Refresh rate","Performance Mode"=>"Device presets","GPU mode"=>"Graphics switching","CPU power limits"=>"Processor wattage","Keyboard light"=>"Backlight level","RGB effects"=>"Colors and patterns",
        "Firmware"=>"Manufacturer controls","Battery controls"=>"Charge settings","System report"=>"Device specifications","Battery health"=>"Capacity and wear","Driver updates"=>"Check for updates",
        "Live traffic"=>"TCP rates by app","App bandwidth"=>"Upload and download caps","Downloads"=>"Rate-limited transfers","App focus"=>"Priority profiles","Network repair"=>"Connection repairs","Ping & jitter"=>"Latency and loss","DNS switcher"=>"Compare providers",
        "Tor"=>"Routing and bridges","WireGuard"=>"Tunnel profiles","Psiphon"=>"Connection controls","Windows VPN"=>"Saved VPNs",
        "Junk cleaner"=>"Review temporary files","Uninstaller"=>"Installed software","Large files"=>"Sort by size","Duplicate files"=>"Compare file contents","Optimize drives"=>"Storage maintenance","Shutdown timer"=>"Schedule a power action","Right-click menu"=>"Explorer shortcuts",
        "Privacy eraser"=>"Review local traces","Privacy switches"=>"Windows permissions","File shredder"=>"Permanent deletion","Password generator"=>"Create strong passwords","App firewall"=>"Per-app network rules","Windows apps"=>"System network rules","Live connections"=>"Active endpoints","Connection log"=>"Past connections","Vault"=>"Protected files","Passwords"=>"Saved sign-ins",
        "Activity log"=>"FusionDeck actions","Self-test"=>"Component checks","General"=>"Startup behavior","Gadget"=>"Desktop readings","Skin"=>"Interface layout","Hotkeys"=>"Keyboard shortcuts","About FusionDeck"=>"Version and location","Reset everything"=>"Review changes",
        _ when ToolkitView.Pages.TryGetValue(item.Page,out var spec)=>spec.Title,
        _=>item.Page=="settings"?"Application preferences":item.Page
    };
    public static Button ButtonFor(MainWindow.LaunchItem item,int index){
        var color=C(palette[index%palette.Length]);

        var image=new Image{Width=108,Height=108,Source=Picture(item,null,(FontFamily)Application.Current.FindResource("IconFont")),RenderTransformOrigin=new Point(.5,.5)};
        var label=new TextBlock{Text=item.Label,FontSize=15,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,Margin=new Thickness(4,2,4,0)};
        label.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
        var panel=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Background=Brushes.Transparent};
        panel.Children.Add(image);panel.Children.Add(label);
        var caption=new TextBlock{Text=Caption(item),FontSize=12,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,4,3,0)};
        caption.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
        panel.Children.Add(caption);
        var button=new Button{Content=panel,Tag=item,Height=170,Padding=new Thickness(0),Margin=new Thickness(2,0,2,0),Cursor=System.Windows.Input.Cursors.Hand};
        button.SetResourceReference(FrameworkElement.StyleProperty,"LauncherButton");
        button.SetResourceReference(FrameworkElement.MinHeightProperty,"ToolHeight");
        button.ToolTip=caption.Text;
        System.Windows.Automation.AutomationProperties.SetName(button,item.Label);
        var scale=new ScaleTransform();
        image.RenderTransform=scale;
        var glow=new System.Windows.Media.Effects.DropShadowEffect{Color=color,BlurRadius=22,ShadowDepth=0,Opacity=0};
        image.Effect=glow;
        void Animate(Animatable obj,DependencyProperty prop,double value,int ms){
            if(!Motion.Enabled){obj.BeginAnimation(prop,null);return;}
            var from=(double)obj.GetValue(prop);
            obj.BeginAnimation(prop,new DoubleAnimation(from,value,TimeSpan.FromMilliseconds(ms)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
        }
        void Hover(bool entered=false){
            bool active=entered||button.IsMouseOver||button.IsKeyboardFocused;
            if(active)label.Foreground=Paint(color);else label.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
            var amount=active?1.14:1;
            Animate(scale,ScaleTransform.ScaleXProperty,amount,230);Animate(scale,ScaleTransform.ScaleYProperty,amount,230);
            Animate(glow,System.Windows.Media.Effects.DropShadowEffect.OpacityProperty,active?.78:0,200);
        }
        button.MouseEnter+=(_,_)=>Hover(true);button.MouseLeave+=(_,_)=>Hover();button.IsKeyboardFocusedChanged+=(_,_)=>Hover();
        button.PreviewMouseLeftButtonDown+=(_,_)=>{Animate(scale,ScaleTransform.ScaleXProperty,.94,80);Animate(scale,ScaleTransform.ScaleYProperty,.94,80);};
        button.PreviewMouseLeftButtonUp+=(_,_)=>Hover();
        return button;
    }
}

