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
        LaunchItem[] items=group switch{
            "speed"=>[
                new("Power Plan","performance","\uE945","Power plan"),
                new("Gaming Profiles","kitgame","\uE7FC"),
                new("Startup Apps","startup","\uE7E8",null,"Apps"),
                new("Battery History","performance","\uE83F","Battery history"),
                new("Windows Tweaks","performance","\uE713","Windows tweaks"),
                new("Game History","performance","\uE81C","Game history"),
                new("CPU Monitor","thermal","\uE950","Hardware overview"),
                
                new("Memory Usage","performance","\uE964","Top memory users"),
                new("System Restore","performance","\uE777","System Restore"),
                new("Game FPS","performance","\uE9D9","Game FPS"),
                new("Session Reports","performance","\uE9D2","Session reports"),
                new("Before & After","performance","\uEC4A","CPU and RAM before and after"),
                new("Startup Services","startup","\uE90F",null,"Services that start automatically"),
                new("CPU Stress Test","thermal","\uE9CA","CPU stress test")],
            "hardware"=>[
                new("Live Sensors","thermal","\uE9D9","Hardware overview"),new("Fan Mode","thermal","\uE7F8","Fan mode"),
                new("Fan Controller","thermal","\uE713","Fan control method"),new("Fan Curve","thermal","\uE9D2","Fan curve"),
                new("Heat Guard","thermal","\uE7A3","Temperature threshold"),new("CPU Efficiency","thermal","\uE945","CPU efficiency tuning"),
                new("Clock Limits","thermal","\uEC4A","CPU & GPU speed limits"),new("Stress Test","thermal","\uE9CA","CPU stress test"),
                new("Display","asus","\uE7F4","Screen"),new("Performance Mode","asus","\uEC4A","Performance mode"),
                new("GPU Mode","asus","\uE950","GPU mode"),new("CPU Power","asus","\uE945","CPU power limits"),
                new("Keyboard Light","asus","\uE765","Keyboard backlight"),new("RGB Effects","asus","\uE790","Keyboard effects"),
                new("Firmware","asus","\uE772","Manufacturer controls"),new("Battery Controls","asus","\uE83F","Battery & other"),
                new("System Report","sysinfo","\uE946",null,"Full report"),new("Battery Health","sysinfo","\uE83A",null,"Battery health"),
                new("Driver Updates","sysinfo","\uE895",null,"Driver updates")],
            "connections"=>[
                new("Live Traffic","network","\uE9D9","Live app traffic"),new("App Bandwidth","network","\uEC4A","App bandwidth"),
                new("Downloads","network","\uE896","Download with a speed limit"),new("App Focus","network","\uE773","App focus"),
                new("Quick Fixes","network","\uE90F","Quick fixes"),new("Ping & Jitter","network","\uE701","Connection quality"),
                new("DNS Switcher","network","\uE774","DNS benchmark & switcher"),
                new("Tor","torvpn","\uE774",null,"Tor network"),new("WireGuard","torvpn","\uE72E",null,"WireGuard VPN"),
                new("Psiphon","torvpn","\uE909",null,"Psiphon"),new("Windows VPN","torvpn","\uE705",null,"Windows VPNs")],
            "care"=>[
                new("Junk Cleaner","cleaner","\uE74D"),new("Uninstaller","tools","\uE74D",null,"Uninstaller"),
                new("Large Files","tools","\uEDA2",null,"Large files"),new("Duplicate Files","tools","\uE8C8",null,"Duplicate files"),
                new("Optimize Drives","tools","\uE7F1",null,"Optimize drives"),new("Shutdown Timer","tools","\uE823",null,"Shutdown timer"),
                new("Right-click Menu","tools","\uE8A5",null,"Right-click menu")],
            "protect"=>[
                new("Privacy Eraser","privacy","\uE75C",null,"Privacy eraser"),new("Privacy Switches","privacy","\uE713",null,"Privacy switches"),
                new("File Shredder","privacy","\uE74D",null,"File shredder"),new("Password Generator","privacy","\uE8D7",null,"Password generator"),
                new("App Firewall","firewall","\uEA18",null,"Other apps"),new("Windows Apps","firewall","\uE782",null,"Windows apps"),
                new("Live Connections","firewall","\uE774",null,"Live connections"),new("Connection Log","firewall","\uE9D2",null,"Connection log"),
                new("Vault","vault","\uE72E"),new("Passwords","passwords","\uE8D7")],
            "insight"=>[new("Activity Log","log","\uE9D2"),new("Self-test","selftest","\uE73E")],
            _=>[]};
        foreach(var item in items)
            if(AppSettings.Current.VaultMenuVisible||item.Page is not ("vault" or "passwords"))yield return item;
        foreach(var key in Sections[group].Pages.Where(k=>k!="kitgame"&&ToolkitView.Pages.ContainsKey(k))){
            var spec=ToolkitView.Pages[key];
            foreach(var name in spec.Tabs)yield return new(name,key,SectionGlyph.For(name),null,name);
        }
    }

    internal void OpenEntry(string group,LaunchItem item){
        Navigate(item.Page);
        if(PageHost.Content is not UserControl page)return;
        if(item.Option!=null)ToolSelection.For(page)?.Select(item.Option);
        if(item.Tab!=null){
            if(page is ToolkitView toolkit)toolkit.OpenTool(item.Tab);
            else if(Jump.FindByText(page,item.Tab) is RadioButton radio)radio.IsChecked=true;
        }
        parent=group;BackButton.Content=Sections[group].Title;
    }

    UserControl SectionPage(string group){
        var items=Entries(group).ToArray();
        return MakeLauncher(Sections[group].Title,items,item=>OpenEntry(group,item));
    }
    internal static UserControl MakeLauncher(string title,LaunchItem[] items,Action<LaunchItem> open){
        var dock=new DockPanel{Margin=new Thickness(12,8,12,0)};
        var header=new DockPanel{Margin=new Thickness(6,0,8,19)};
        DockPanel.SetDock(header,Dock.Top);dock.Children.Add(header);
        var count=new TextBlock{Text=items.Length+" tools",FontSize=14,VerticalAlignment=VerticalAlignment.Center};
        count.SetResourceReference(ForegroundProperty,"SubTextBrush");DockPanel.SetDock(count,Dock.Right);header.Children.Add(count);
        var heading=new TextBlock{Text=title,FontSize=32,FontWeight=FontWeights.SemiBold};
        heading.SetResourceReference(ForegroundProperty,"TextBrush");header.Children.Add(heading);
        var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        dock.Children.Add(scroll);
        var icons=new UniformGrid{Columns=5,VerticalAlignment=VerticalAlignment.Top,MaxWidth=1500};
        scroll.Content=icons;
        var view=new UserControl{Content=dock};
        var size=items.Length>16?6:5;
        void Fit(){
            var density=Aurora.Style.Layout;
            int cols=Math.Clamp((int)((view.ActualWidth-42)/(density=="Dense"?144:density=="Spacious"?225:164)),1,density=="Dense"?7:density=="Spacious"?4:size);
            if(density=="Balanced"&&cols==4&&items.Length==15&&view.ActualWidth>=810)cols=5;
            icons.Columns=cols;
            int rows=(items.Length+cols-1)/cols;
            var height=Math.Clamp(Math.Floor((view.ActualHeight-80)/rows),156,225);
            foreach(Button button in icons.Children)button.Height=height;
        }
        view.SizeChanged+=(_,_)=>Fit();
        foreach(var item in items){
            var btn=LauncherArt.ButtonFor(item,icons.Children.Count);
            btn.Click+=(_,_)=>open(item);icons.Children.Add(btn);
        }
        return view;
    }
}

internal static class LauncherArt
{
    static readonly string[] palette={"#31E6C0","#AE80FF","#55BBFF","#68E489","#FFAA54","#FF739E","#67E3FF","#9686FF","#42E6C6","#6CA0FF","#FFB453","#57C9FF","#A38CFF","#49DE9F","#FF7283"};
    static Color C(string hex)=>(Color)ColorConverter.ConvertFromString(hex);
    static Brush Paint(Color color)=>new SolidColorBrush(color);
    static Color Shade(Color c,double k)=>Color.FromRgb((byte)(c.R*k),(byte)(c.G*k),(byte)(c.B*k));
    static Color Tint(Color c,double f)=>Color.FromRgb((byte)(c.R+(255-c.R)*f),(byte)(c.G+(255-c.G)*f),(byte)(c.B+(255-c.B)*f));
    internal static DrawingImage Picture(MainWindow.LaunchItem item,Color c,FontFamily font,List<Action> effects){
        var group=new DrawingGroup();
        void Track(Animatable target,DependencyProperty key,int delay,int duration,params double[] values){
            effects.Add(()=>{
                var animation=new DoubleAnimationUsingKeyFrames{BeginTime=TimeSpan.FromMilliseconds(delay),FillBehavior=FillBehavior.Stop};
                for(int i=0;i<values.Length;i++)animation.KeyFrames.Add(new EasingDoubleKeyFrame(values[i],TimeSpan.FromMilliseconds(i*duration/(values.Length-1)),new SineEase{EasingMode=EasingMode.EaseInOut}));
                target.BeginAnimation(key,animation);
            });
        }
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
                case "Power Plan":case "CPU Power":
                    Line("M29 24 A34 34 0 1 0 75 26",bright,5);
                    Fill("M56 6 L23 55 46 55 39 91 78 40 54 40 65 6 Z",gradient,true);break;
                case "Gaming Profiles":
                    Fill("M12 43 Q17 22 33 25 L44 29 56 29 67 25 Q83 22 88 43 L94 68 Q94 88 79 80 L63 65 37 65 21 80 Q6 88 6 68 Z",gradient,true);
                    Line("M20 46 H39 M29.5 37 V55",ink,6);Dot(67,51,4,ink);Dot(77,41,4,ink);Line("M44 57 H56",pearl,3);break;
                case "Startup Apps":
                    var rocket=new TranslateTransform();
                    Track(rocket,TranslateTransform.XProperty,0,930,0,-4,9,4,0);
                    Track(rocket,TranslateTransform.YProperty,0,930,0,4,-9,-4,0);
                    d.PushTransform(rocket);
                    Fill("M28 46 L13 51 6 67 30 64 M53 72 L49 87 33 94 36 70",bright);
                    Fill("M24 55 Q50 9 90 10 Q91 50 45 76 Z",gradient,true);
                    Dot(64,36,11,ink);Dot(64,36,7,pearl);Line("M27 73 L13 87 M37 80 L29 89 M19 64 L11 71",bright,4);d.Pop();break;
                case "Battery History":case "Battery Controls":
                    Box(8,27,78,46,10,gradient,true);Box(89,41,6,18,3,bright);Box(13,32,68,36,6,ink);
                    for(int i=0;i<4;i++){
                        var cell=new ScaleTransform(1,1,24+16*i,63);
                        Track(cell,ScaleTransform.ScaleYProperty,0,1100,1,.05,i<1?1:.05,i<2?1:.05,i<3?1:.05,1,1);
                        d.PushTransform(cell);
                        if(i==3){
                            var fill=new SolidColorBrush(Shade(c,.42));
                            effects.Add(()=>fill.BeginAnimation(SolidColorBrush.ColorProperty,new ColorAnimation(c,TimeSpan.FromMilliseconds(160)){BeginTime=TimeSpan.FromMilliseconds(740),AutoReverse=true,FillBehavior=FillBehavior.Stop}));
                            Box(66,37,10,26,3,fill);
                        }else Box(18+16*i,37,12,26,3,gradient);
                        d.Pop();
                    }break;
                case "Windows Tweaks":case "Fan Controller":case "Privacy Switches":
                    for(int n=0;n<3;n++){int y=26+24*n,x=n==1?67:32;Box(12,y-3,76,6,3,bright);var knob=new TranslateTransform();Track(knob,TranslateTransform.XProperty,80*n,710,0,n==1?-33:33,0);d.PushTransform(knob);Dot(x,y,13,ink);Dot(x,y,10,gradient);Dot(x-2,y-3,3,pearl);d.Pop();}break;
                case "Game History":case "Activity Log":case "Connection Log":
                    Line("M16 36 A36 36 0 1 1 18 68",gradient,8);
                    Fill("M5 21 L13 45 37 37 Z",pearl);var hand=new RotateTransform(0,51,51);Track(hand,RotateTransform.AngleProperty,0,1050,0,-180,-360);d.PushTransform(hand);Line("M51 29 V51 L66 62",pearl,6);d.Pop();Dot(51,51,5,bright);break;
                case "CPU Monitor":case "CPU Efficiency":
                    for(int j=0;j<5;j++){int a=27+j*11;Box(a-2,9,4,82,2,bright);Box(9,a-2,82,4,2,bright);}
                    Box(18,18,64,64,11,gradient,true);Box(26,26,48,48,7,ink);Box(33,33,34,34,5,gradient);Line("M39 46 V39 H50",pearl,2);break;
                case "Fan Control":case "Fan Mode":case "Cooling health":
                    for(int j=0;j<5;j++){d.PushTransform(new RotateTransform(72*j,50,50));Fill("M49 46 C23 22 44 3 64 11 Q72 14 64 23 Q55 29 54 46 Z",gradient,true);d.Pop();}
                    Dot(50,50,11,ink);Dot(50,50,7,pearl);break;
                case "Memory Usage":
                    Box(6,28,88,43,6,gradient,true);for(int i=0;i<4;i++)Box(12+20*i,35,16,25,3,ink);
                    for(int j=0;j<13;j++)if(j!=7)Box(12+6*j,65,3.5,11,1,pearl);break;
                case "System Restore":
                    Fill("M50 7 L84 20 V45 Q84 75 50 93 Q16 75 16 45 V20 Z",gradient,true);
                    Line("M35 42 A17 17 0 1 1 36 61",ink,5);Fill("M29 31 L32 49 49 43 Z",ink);break;
                case "Game FPS":case "Live Traffic":case "Live Sensors":case "Performance timeline":
                    Box(8,18,84,57,9,gradient,true);Box(13,23,74,46,6,ink);
                    var signal=new ScaleTransform(1,1,50,48);
                    Track(signal,ScaleTransform.ScaleYProperty,0,960,1,.2,1.18,.4,1.1,.55,1);
                    d.PushTransform(signal);Line("M21 48 H33 L41 32 52 61 62 41 68 48 H79",bright,4);d.Pop();Box(44,74,12,9,1,bright);Box(29,82,42,5,2,pearl);break;
                case "Session Reports":case "System Report":
                    Fill("M22 10 H61 L80 29 V88 H22 Z",gradient,true);Fill("M61 10 V30 H80 Z",pearl);
                    Box(33,54,8,21,2,ink);Box(47,43,8,32,2,ink);Box(61,35,8,40,2,ink);Line("M33 27 H48",ink,4);break;
                case "Before & After":
                    Line("M13 33 H84 L68 17 M87 67 H16 L32 83",gradient,9);break;
                case "Startup Services":
                    Glyph("\uE713",78,78,gradient);Dot(50,50,11,bright);Dot(50,50,6,ink);break;
                case "GPU Mode":
                    Box(8,27,84,46,6,gradient,true);Box(24,73,38,5,1,bright);
                    foreach(int x in new[]{32,68}){Dot(x,50,16,ink);Dot(x,50,12,bright);Dot(x,50,6,ink);}
                    Line("M7 23 V77",pearl,4);break;
                case "Heat Guard":
                    Box(39,10,22,59,11,gradient,true);Dot(50,70,20,bright);Box(46,26,8,47,4,ink);Dot(50,70,11,ink);
                    Line("M69 22 H79 M69 34 H74 M69 46 H79",pearl,3);break;
                case "Clock Limits":
                    Dot(50,50,37,gradient);Dot(50,50,30,ink);Line("M50 30 V50 L68 59",pearl,5);Dot(50,50,5,bright);break;
                case "Battery Health":
                    Fill("M50 85 L16 52 C-6 24 31 1 50 28 C69 1 106 24 84 52 Z",gradient,true);
                    Line("M21 48 H36 L43 35 54 63 62 48 H79",ink,4);break;
                case "Ping & Jitter":
                    Line("M10 52 H26 L36 28 47 79 61 18 72 52 H90",gradient,6);Dot(10,52,5,pearl);Dot(90,52,5,pearl);break;
                case "Tor":
                    Fill("M47 10 Q47 26 23 42 C-5 75 43 106 70 82 Q95 62 73 38 L56 23 60 8 Z",gradient,true);
                    Line("M49 33 C21 58 36 81 51 79 C70 79 82 57 49 33 M50 43 V77",ink,3);break;
                case "Junk Cleaner":
                    Line("M50 48 L82 13",gradient,10);Fill("M15 54 L39 39 66 66 Q43 91 6 84 L21 71 Z",gradient,true);
                    Line("M28 78 L35 68 M42 76 L47 68",ink,3);break;
                case "CPU Stress Test":case "Stress Test":
                    Fill("M49 5 C81 29 54 44 74 47 L81 32 C107 89 49 108 22 73 Q7 50 32 28 Q30 43 40 46 Q57 31 49 5",gradient,true);
                    Fill("M49 47 Q77 80 51 85 Q27 81 49 47",pearl);break;
                case "App Bandwidth":case "Performance Mode":
                    Line("M11 65 A40 40 0 0 1 89 65",gradient,8);
                    for(int j=0;j<5;j++){d.PushTransform(new RotateTransform(-76+j*38,50,65));Line("M50 33 V39",pearl,3);d.Pop();}
                    var needle=new RotateTransform(0,50,65);Track(needle,RotateTransform.AngleProperty,0,1230,0,-86,21,-10,0);
                    d.PushTransform(needle);Line("M50 65 L70 43",bright,6);d.Pop();Dot(50,65,7,pearl);break;
                default:Glyph(item.Glyph,72,72,gradient);break;
            }
            d.Pop();
        }
        var result=new DrawingImage(group);if(effects.Count==0&&result.CanFreeze)result.Freeze();return result;
    }
    internal static string Caption(MainWindow.LaunchItem item)=>item.Label switch{
        "Power Plan"=>"CPU limits and power modes","Gaming Profiles"=>"Per-game settings","Startup Apps"=>"Launch at sign-in","Battery History"=>"Charge and capacity","Windows Tweaks"=>"System preferences",
        "Game History"=>"Saved FPS charts","CPU Monitor"=>"Live sensor readings","Fan Control"=>"Modes and curves","Memory Usage"=>"RAM by process","System Restore"=>"Recovery points",
        "Game FPS"=>"Frame counter","Session Reports"=>"Record and export","Before & After"=>"Compare CPU and RAM","Startup Services"=>"Background services","CPU Stress Test" or "Stress Test"=>"Load and throttling",
        "Live Sensors"=>"CPU, GPU and fans","Fan Mode"=>"Cooling presets","Fan Controller"=>"Control method","Fan Curve"=>"RPM by temperature","Heat Guard"=>"Thermal thresholds","CPU Efficiency"=>"Curve trial support",
        "Clock Limits"=>"CPU and GPU speed","Display"=>"Refresh rate","Performance Mode"=>"Device presets","GPU Mode"=>"Graphics switching","CPU Power"=>"Processor wattage","Keyboard Light"=>"Backlight level","RGB Effects"=>"Colors and patterns",
        "Firmware"=>"Manufacturer controls","Battery Controls"=>"Charge settings","System Report"=>"Device specifications","Battery Health"=>"Capacity and wear","Driver Updates"=>"Check for updates",
        "Live Traffic"=>"TCP rates by app","App Bandwidth"=>"Upload and download caps","Downloads"=>"Rate-limited transfers","App Focus"=>"Priority profiles","Quick Fixes"=>"Connection repairs","Ping & Jitter"=>"Latency and loss","DNS Switcher"=>"Compare providers",
        "Tor"=>"Routing and bridges","WireGuard"=>"Tunnel profiles","Psiphon"=>"Connection controls","Windows VPN"=>"Saved VPNs",
        "Junk Cleaner"=>"Review temporary files","Uninstaller"=>"Installed software","Large Files"=>"Sort by size","Duplicate Files"=>"Compare file contents","Optimize Drives"=>"Storage maintenance","Shutdown Timer"=>"Schedule a power action","Right-click Menu"=>"Explorer shortcuts",
        "Privacy Eraser"=>"Review local traces","Privacy Switches"=>"Windows permissions","File Shredder"=>"Permanent deletion","Password Generator"=>"Create strong passwords","App Firewall"=>"Per-app network rules","Windows Apps"=>"System network rules","Live Connections"=>"Active endpoints","Connection Log"=>"Past connections","Vault"=>"Protected files","Passwords"=>"Saved sign-ins",
        "Activity Log"=>"FusionDeck actions","Self-test"=>"Component checks","General"=>"Startup behavior","Gadget"=>"Desktop readings","Skin"=>"Interface layout","Hotkeys"=>"Keyboard shortcuts","About FusionDeck"=>"Version and location","Reset everything"=>"Review changes",
        _ when ToolkitView.Pages.TryGetValue(item.Page,out var spec)=>spec.Title,
        _=>item.Page=="settings"?"Application preferences":item.Page
    };
    public static Button ButtonFor(MainWindow.LaunchItem item,int index){
        var color=C(palette[index%palette.Length]);
        var effects=new List<Action>();
        var image=new Image{Width=108,Height=108,Source=Picture(item,color,(FontFamily)Application.Current.FindResource("IconFont"),effects),RenderTransformOrigin=new Point(.5,.5)};
        var label=new TextBlock{Text=item.Label,FontSize=15,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,Margin=new Thickness(4,2,4,0)};
        label.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
        var panel=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Background=Brushes.Transparent};
        panel.Children.Add(image);panel.Children.Add(label);
        var caption=new TextBlock{Text=Caption(item),FontSize=12,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,4,3,0)};
        caption.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
        caption.SetResourceReference(UIElement.VisibilityProperty,"AdvancedDetails");
        panel.Children.Add(caption);
        var button=new Button{Content=panel,Tag=item,Height=170,Padding=new Thickness(0),Margin=new Thickness(2,0,2,0),Cursor=System.Windows.Input.Cursors.Hand};
        button.SetResourceReference(FrameworkElement.StyleProperty,"LauncherButton");
        button.SetResourceReference(FrameworkElement.MinHeightProperty,"ToolHeight");
        button.ToolTip=caption.Text;
        System.Windows.Automation.AutomationProperties.SetName(button,item.Label);
        var scale=new ScaleTransform();var turn=new RotateTransform();var lift=new TranslateTransform();
        var transforms=new TransformGroup();transforms.Children.Add(scale);transforms.Children.Add(turn);transforms.Children.Add(lift);var drift=new TranslateTransform();transforms.Children.Add(drift);image.RenderTransform=transforms;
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
            Animate(lift,TranslateTransform.YProperty,active?-7:0,230);
            if(!active||!Motion.Enabled)return;
            foreach(var effect in effects)effect();
            if(effects.Count>0)return;
            var movement=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
            bool spin=item.Label.StartsWith("Fan")||item.Label is "Startup Services" or "System Restore" or "Driver Updates" or "Cooling health" or "Clock Limits";
            double[] path=spin?[0,180,310,360]:item.Label is "Gaming Profiles" or "Keyboard Light" or "RGB Effects"?[0,-13,11,-8,6,0]:[0,9,-7,3,0];
            for(int k=0;k<path.Length;k++)movement.KeyFrames.Add(new EasingDoubleKeyFrame(path[k],TimeSpan.FromMilliseconds(k*900/(path.Length-1)),new SineEase{EasingMode=EasingMode.EaseInOut}));
            turn.BeginAnimation(RotateTransform.AngleProperty,movement);
            if(!spin){
                var bounce=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
                foreach(var (y,ms) in new[]{(0d,0),(-10d,220),(3d,410),(-5d,580),(0d,820)})
                    bounce.KeyFrames.Add(new EasingDoubleKeyFrame(y,TimeSpan.FromMilliseconds(ms),new SineEase{EasingMode=EasingMode.EaseInOut}));
                drift.BeginAnimation(TranslateTransform.YProperty,bounce);
            }
        }
        button.MouseEnter+=(_,_)=>Hover(true);button.MouseLeave+=(_,_)=>Hover();button.IsKeyboardFocusedChanged+=(_,_)=>Hover();
        button.PreviewMouseLeftButtonDown+=(_,_)=>{Animate(scale,ScaleTransform.ScaleXProperty,.94,80);Animate(scale,ScaleTransform.ScaleYProperty,.94,80);};
        button.PreviewMouseLeftButtonUp+=(_,_)=>Hover();
        button.Loaded+=(_,_)=>{
            if(!Motion.Enabled)return;
            var start=TimeSpan.FromMilliseconds(index%18*18);
            var easing=new CubicEase{EasingMode=EasingMode.EaseOut};
            var surge=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
            surge.KeyFrames.Add(new DiscreteDoubleKeyFrame(16,TimeSpan.Zero));
            surge.KeyFrames.Add(new DiscreteDoubleKeyFrame(16,start));
            surge.KeyFrames.Add(new EasingDoubleKeyFrame(0,start+TimeSpan.FromMilliseconds(330),easing));
            lift.BeginAnimation(TranslateTransform.YProperty,surge);
        };
        return button;
    }
}

