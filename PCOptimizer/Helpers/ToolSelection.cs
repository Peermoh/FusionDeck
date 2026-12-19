using System.Windows;
using System.Windows.Controls;
using System.Runtime.CompilerServices;
using PCOptimizer.Views;
using PCOptimizer.Controls;

namespace PCOptimizer.Helpers;

// Keep live controls mounted. A separate host owns selection visibility, leaving
// each device's own support rules and each ongoing task's state intact.
internal sealed class ToolSelection
{
    sealed class StatusVisibility:System.Windows.Data.IValueConverter{
        public object Convert(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>value is int n&&n>0?Visibility.Visible:Visibility.Collapsed;
        public object ConvertBack(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>System.Windows.Data.Binding.DoNothing;
    }
    static readonly ConditionalWeakTable<UserControl,ToolSelection> instances=new();
    readonly Dictionary<string,Action> choices=new();
    readonly List<FrameworkElement> parts=new();
    readonly List<MainWindow.LaunchItem> options=new();
    readonly Dictionary<string,FrameworkElement> hardware=new();
    UserControl? settingsHome;
    readonly DockPanel detail=new();
    void ShowHome(){
        if(settingsHome==null)return;
        settingsHome.Visibility=Visibility.Visible;detail.Visibility=Visibility.Collapsed;
    }
    readonly TextBlock hint=new(){TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    readonly ScrollViewer scroll;
    readonly HashSet<FrameworkElement> shown=new();
    internal string Current {get;private set;}="";
    internal IEnumerable<string> Names=>choices.Keys;
    internal static ToolSelection? For(DependencyObject view) =>
        view is UserControl u && u is PerformanceView or NetworkView or AsusView or ThermalView or SettingsView
        ? instances.GetValue(u,p=>new ToolSelection(p)):null;
    internal static void Mount(UserControl view){var selector=For(view);if(view is SettingsView)selector?.ShowHome();else selector?.Select(null);}

    static T Child<T>(Panel p) where T:UIElement=>p.Children.OfType<T>().First();
    static T[] Items<T>(Panel p) where T:UIElement=>p.Children.OfType<T>().ToArray();
    static void Wide(UIElement element){Grid.SetColumn(element,0);Grid.SetColumnSpan(element,2);}
    FrameworkElement Part(FrameworkElement item){
        if(parts.Contains(item))return item;
        parts.Add(item);return item;
    }
    Border Host(FrameworkElement child){
        var parent=(Panel)child.Parent;
        var i=parent.Children.IndexOf(child);
        parent.Children.RemoveAt(i);
        var wrap=new Border{Child=child};
        parent.Children.Insert(i,wrap);Part(wrap);
        return wrap;
    }
    // Split compound cards at their tagged headings, preserving the original controls.
    StackPanel[] Split(UserControl control){
        Part(control);
        var body=(StackPanel)((Border)control.Content).Child;
        var original=Items<FrameworkElement>(body);
        body.Children.Clear();
        var groups=new List<StackPanel>();
        foreach(var item in original){
            if(groups.Count==0 || item.Tag is string tag && tag.StartsWith("Jump:") ||
               item is StackPanel row && Items<TextBlock>(row).Any(t=>t.Tag is string s && s.StartsWith("Jump:"))){
                var group=new StackPanel();groups.Add(group);body.Children.Add(group);Part(group);
            }
            groups[^1].Children.Add(item);
        }
        return groups.ToArray();
    }
    void Add(string name,string glyph,string description,params FrameworkElement[] elements){
        options.Add(new(name,"settings",glyph,name));
        foreach(var item in elements)Part(item);
        choices.Add(name,()=>{
            shown.Clear();shown.UnionWith(elements);
            foreach(var part in parts)part.Visibility=shown.Contains(part)?Visibility.Visible:Visibility.Collapsed;
            hint.Text=description;
            if(settingsHome!=null)settingsHome.Visibility=Visibility.Collapsed;
            detail.Visibility=Visibility.Visible;
            if(hardware.TryGetValue(name,out var card)&&card.Visibility!=Visibility.Visible)
                hint.Text=name+" is unavailable on this device. Recheck device support or select another tool.";
            scroll.ScrollToTop();
        });
    }
    internal bool Select(string? key){
        key=key switch{
            "Theme"=>"Theme (Fluent skin)","Start with Windows (in the tray)"=>"General",
            "Windows power mode"=>"Power plan","CPU stress test - is the CPU being limited?"=>"CPU stress test",
            "Updates for Tor, WireGuard, Psiphon."=>"Component updates",null=>choices.Keys.First(),_=>key};
        if(!choices.TryGetValue(key,out var action))return false;
        Current=key;action();return true;
    }
    ToolSelection(UserControl view){
        var root=(FrameworkElement)view.Content;
        scroll=root as ScrollViewer??Child<ScrollViewer>((Panel)root);
        var body=(StackPanel)scroll.Content;
        var cards=Items<Border>(body);
        if(view is PerformanceView perf){
            var grid=(Grid)root;
            var memory=Child<Border>(grid);
            Wide(scroll);Wide(memory);
            perf.Status.Text="";
            perf.Status.SetBinding(UIElement.VisibilityProperty,new System.Windows.Data.Binding("Text.Length"){Source=perf.Status,Converter=new StatusVisibility()});
            var reports=Child<ReportsPanel>(body);var groups=Split(reports);
            Add("Power plan","\uE945","Choose a plan, create a gaming preset or change Windows power mode.",scroll,cards[1]);
            Add("Windows tweaks","\uE713","Review and apply individual Windows settings.",scroll,Child<WindowsTweaks>(body));
            Add("Session reports","\uE7FC","Start or stop recording a gaming session and export reports.",scroll,reports,groups[0]);
            Add("Game history","\uE81C","Review saved sessions and frame rates.",scroll,reports,groups[1]);
            Add("Battery history","\uE83F","Compare charge and capacity over time or export readings.",scroll,reports,groups[2]);
            Add("CPU and RAM before and after","\uE9D2","Measure the impact of a change under the same load.",scroll,Child<LoadSample>(body));
            Add("Game FPS","\uE9D9","Configure frame rate monitoring.",scroll,cards[0]);
            Add("System Restore","\uE777","Create a restore point before making changes.",scroll,cards[2]);
            Add("Top memory users","\uE950","Inspect running processes and memory use.",memory);
        }else if(view is NetworkView net){
            var traffic=Child<TrafficPanel>(body);var groups=Split(traffic);
            var grid=Child<Grid>(body);var left=Child<StackPanel>(grid);var pair=Items<Border>(left);var dns=Child<Border>(grid);
            Wide(left);Wide(dns);
            Add("Live app traffic","\uE9D9","Follow one process or compare active TCP transfers.",traffic,groups[0]);
            Add("App bandwidth","\uEC4A","Set application limits and priority conditions.",traffic,groups[1]);
            Add("Download with a speed limit","\uE896","Save a direct HTTPS download at a chosen speed.",traffic,groups[2]);
            Add("App focus","\uE773","Choose an app and manage automatic profiles.",cards[0]);
            Add("Quick fixes","\uE90F","Review connection repair actions and their output.",grid,left,pair[0],cards[1]);
            Add("Connection quality","\uE701","Test latency, jitter and packet loss.",grid,left,pair[1],cards[1]);
            Add("DNS benchmark & switcher","\uE774","Compare DNS response times and choose a provider.",grid,dns,net.CurrentDns,cards[1]);
        }else if(view is AsusView){
            var hw=Child<HardwarePanel>(body);var groups=Split(hw);
            Add("Keyboard effects","\uE765","Choose lighting effects for compatible keyboards.",hw,groups[0]);
            Add("Manufacturer controls","\uE772","Check firmware providers and device capabilities.",hw,groups[1],Host(cards[6]));
            var names=new[]{"Screen","Performance mode","GPU mode","CPU power limits","Keyboard backlight","Battery & other"};
            var icons=new[]{"\uE7F4","\uEC4A","\uE950","\uE945","\uE706","\uE83F"};
            for(int i=0;i<names.Length;i++){
                var card=cards[i];Add(names[i],icons[i],"Device settings are available only on supported hardware.",Host(card));
                hardware[names[i]]=card;
            }
        }else if(view is SettingsView){
            var grid=Child<Grid>(body);var left=Child<StackPanel>(grid);var email=Child<Border>(grid);
            Wide(left);Wide(email);var list=Items<Border>(left);
            Add("General","\uE713","Control startup and application behavior.",grid,left,list[0]);
            Add("Skin","\uE790","Choose the layout and appearance of the app.",grid,left,list[1]);
            Add("Theme (Fluent skin)","\uE771","Choose colors and light or dark mode.",grid,left,list[2]);
            Add("Gadget","\uE8A9","Select readings and desktop gadget behavior.",grid,left,list[3]);
            var keys=Child<Expander>(left);keys.IsExpanded=true;
            Add("Hotkeys","\uE765","Review and customize keyboard shortcuts.",grid,left,keys);
            Add("Registered email (recovery)","\uE715","Review the email used for recovery.",grid,email);
            Add("App lock (optional)","\uE72E","Control access to FusionDeck.",cards[1]);
            Add("Component updates","\uE895","Check optional networking components.",cards[2]);
            Add("Reset everything","\uE777","Review the proposed changes before confirming a reset.",cards[3]);
            Add("About FusionDeck","\uE946","Check the installed version and executable location.",cards[0]);
        }else{
            var readings=Child<System.Windows.Controls.Primitives.UniformGrid>(body);
            var asus=Host(cards[0]);var dell=Host(cards[1]);var unsupported=Host(cards[2]);
            Add("Hardware overview","\uE9D9","View live readings and check available controls.",readings,Child<Expander>(body),unsupported);
            var fan=(StackPanel)cards[0].Child;
            var children=Items<FrameworkElement>(fan);
            int method=Array.FindIndex(children,c=>c is TextBlock{Text:"Fan control method"});
            int curve=Array.FindIndex(children,c=>c.Name=="CurvePanel");
            var note=new TextBlock{Text="Choose BIOS or direct control under Fan control method to edit a curve.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,12)};
            var noteStyle=new Style(typeof(TextBlock));var hide=new DataTrigger{Binding=new System.Windows.Data.Binding("Visibility"){Source=children[curve]},Value=Visibility.Visible};
            hide.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));noteStyle.Triggers.Add(hide);note.Style=noteStyle;fan.Children.Add(note);
            var pieces=children.Select(Host).ToArray();
            Add("Fan mode","\uE7F8","Select a supported cooling preset.",[asus,dell,unsupported,..pieces.Take(method)]);
            Add("Fan control method","\uE713","Choose a supported controller.",[asus,unsupported,..pieces.Skip(method).Take(curve-method)]);
            Add("Fan curve","\uE9D2","Review the fan response to temperature.",[asus,unsupported,note,..pieces.Skip(curve)]);
            Add("Temperature threshold","\uE7A3","Configure the temperature guard.",Host(cards[3]),unsupported);
            Add("CPU efficiency tuning","\uE945","Check hardware eligibility before a trial.",cards[4]);
            Add("CPU & GPU speed limits","\uE950","Review clock limits and boost behavior.",cards[5]);
            Add("CPU stress test","\uEC4A","Run a gradual load test and review throttling.",cards[6]);
        }
        if(view is PerformanceView v)v.JumpBar.Visibility=Visibility.Collapsed;
        if(view is AsusView)Child<Shortcuts>(body).Visibility=Visibility.Collapsed;
        if(view is NetworkView)Child<Shortcuts>(Child<StackPanel>((Panel)root)).Visibility=Visibility.Collapsed;
        var bar=new DockPanel{Margin=new Thickness(0,0,0,10)};
        DockPanel.SetDock(bar,Dock.Top);
        hint.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
        if(view is SettingsView){
            settingsHome=MainWindow.MakeLauncher("Settings",options.ToArray(),item=>Select(item.Option));
            var back=new Button{Content="Settings",Margin=new Thickness(0,0,12,0)};
            Icon.SetGlyph(back,"\uE72B");back.Click+=(_,_)=>ShowHome();bar.Children.Add(back);
        }
        bar.Children.Add(hint);detail.Children.Add(bar);
        view.Content=null;detail.Children.Add(root);
        if(settingsHome!=null){
            var layout=new Grid();layout.Children.Add(detail);layout.Children.Add(settingsHome);view.Content=layout;
            ShowHome();
        }else view.Content=detail;
    }
}
