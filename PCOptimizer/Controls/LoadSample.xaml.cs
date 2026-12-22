using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCOptimizer.Helpers;
using PCOptimizer.Services;
namespace PCOptimizer.Controls;

public partial class LoadSample : UserControl
{
    private (double cpu,double ram)? baseline;
    private readonly System.Windows.Threading.DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    private readonly SystemMonitor sensor=new();
    private int seconds;
    private double cpu,ram;
    static readonly (string Glyph,string Text,string Help)[] StepList=[
        ("\uE768","Measure before","Take a 10-second reading while your usual task runs."),
        ("\uE70F","Make one change","For example turn off a startup app, change a Windows tweak or switch power plan."),
        ("\uE7FC","Same task running","Keep the same video, game scene or tabs open as in the first reading."),
        ("\uE9D2","Measure after","Take the second reading and compare the two cards."),
    ];
    static readonly (string Glyph,string Text)[] UseList=[
        ("\uE7E8","After turning off startup apps"),("\uE713","After a Windows tweak"),
        ("\uE774","Before / after closing a browser with many tabs"),("\uE945","Comparing power plans"),
    ];
    public LoadSample()
    {
        InitializeComponent();
        Glass.Source=ListUi.Glass("gauge",30).Source;
        timer.Tick+=Tick;
        foreach(var (glyph,text) in UseList){
            var p=new StackPanel{Orientation=Orientation.Horizontal};
            var g=new TextBlock{Text=glyph,FontSize=12,Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center};
            g.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont");g.SetResourceReference(TextBlock.ForegroundProperty,"AccentLightBrush");
            var t=new TextBlock{Text=text,FontSize=12.5,VerticalAlignment=VerticalAlignment.Center};
            t.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
            p.Children.Add(g);p.Children.Add(t);
            var b=new Border{Child=p,CornerRadius=new CornerRadius(10),Padding=new Thickness(9,3,10,4),Margin=new Thickness(0,0,6,4),BorderThickness=new Thickness(1)};
            b.SetResourceReference(Border.BackgroundProperty,"InputBrush");b.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
            Uses.Children.Add(b);
        }
        DrawSteps(0);
    }

    /// <summary>The numbered strip; done steps get a green tick, the next step is lit in the accent colour.</summary>
    void DrawSteps(int next)
    {
        Steps.Children.Clear();
        for(int i=0;i<StepList.Length;i++){
            var (glyph,text,help)=StepList[i];
            bool done=i<next,now=i==next||(next==1&&i is 2 or 3);
            var tone=done?ListUi.Tone.Good:now?ListUi.Tone.Accent:ListUi.Tone.Neutral;
            var c=RowParts.ToneColor(tone);
            var num=new Border{Width=22,Height=22,CornerRadius=new CornerRadius(11),Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center,
                Background=new SolidColorBrush(Color.FromArgb(0x30,c.R,c.G,c.B)),
                Child=new TextBlock{Text=done?"✓":(i+1).ToString(),FontSize=12,FontWeight=FontWeights.Bold,Foreground=new SolidColorBrush(c),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
            var g=new TextBlock{Text=glyph,FontSize=14,Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center,Foreground=new SolidColorBrush(c)};
            g.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont");
            var t=new TextBlock{Text=text,FontSize=12.5,FontWeight=now?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
            t.SetResourceReference(TextBlock.ForegroundProperty,tone==ListUi.Tone.Neutral?"SubTextBrush":"TextBrush");
            var d=new DockPanel();DockPanel.SetDock(num,Dock.Left);DockPanel.SetDock(g,Dock.Left);
            d.Children.Add(num);d.Children.Add(g);d.Children.Add(t);
            var b=new Border{Child=d,Padding=new Thickness(8,6,8,6),Margin=new Thickness(0,0,6,0),CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(1),ToolTip=help,
                Background=new SolidColorBrush(Color.FromArgb((byte)(tone==ListUi.Tone.Neutral?0x00:0x16),c.R,c.G,c.B)),
                BorderBrush=new SolidColorBrush(Color.FromArgb((byte)(tone==ListUi.Tone.Neutral?0x30:0x55),c.R,c.G,c.B))};
            System.Windows.Automation.AutomationProperties.SetHelpText(b,help);
            Steps.Children.Add(b);
        }
    }

    private void Export(object sender,RoutedEventArgs e)=>ReportExport.Export(Window.GetWindow(this),"CPU and RAM before and after",Readings);
    private void Reset(object sender,RoutedEventArgs e)
    {
        timer.Stop(); baseline=null; Run.IsEnabled=true; Run.Content="Measure before"; Guide.Text="Step 1 – take a 10-second reading before changing anything.";
        Meter.Value=0; Readings.Content=null; Tiles.Content=null; Advice.Text=""; DrawSteps(0);
    }
    private void Sample(object sender,RoutedEventArgs e)
    {
        timer.Stop();
        Run.IsEnabled=false; Meter.Value=0; Guide.Text="Measuring for 10 seconds…";
        cpu=ram=seconds=0;
        sensor.GetCpuUsage();
        timer.Start();
    }

    static TextBlock Small(string text,string brush="SubTextBrush"){
        var t=new TextBlock{Text=text,FontSize=12,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,8,0,0)};
        t.SetResourceReference(TextBlock.ForegroundProperty,brush);return t;
    }
    /// <summary>"▼ 3.2 pts lower" (green), "▲ … higher" (amber) or "= same" (grey) for a change in percentage points.</summary>
    static Border Diff(double d)
    {
        var (text,tone)=Math.Abs(d)<0.5?("=  same",ListUi.Tone.Neutral):d<0?($"▼  {-d:0.#} pts lower",ListUi.Tone.Good):($"▲  {d:0.#} pts higher",ListUi.Tone.Warn);
        return ListUi.Pill(text,tone,12);
    }
    /// <summary>One reading card: a title, then CPU and RAM as big bold values with an optional change badge.</summary>
    static Border Card(string title,double c,double r,(double cpu,double ram)? before,ListUi.Tone tone)
    {
        var p=new StackPanel();
        var head=new TextBlock{Text=title.ToUpperInvariant(),FontSize=11.5,FontWeight=FontWeights.SemiBold,Foreground=new SolidColorBrush(RowParts.ToneColor(tone))};
        p.Children.Add(head);
        foreach(var (label,value,old) in new[]{("CPU",c,before?.cpu),("RAM",r,before?.ram)}){
            p.Children.Add(Small(label+" use"));
            var line=new DockPanel();
            var v=new TextBlock{Text=$"{value:0.#} %",FontSize=24,FontWeight=FontWeights.Bold,VerticalAlignment=VerticalAlignment.Center};
            if(value>=90)v.Foreground=new SolidColorBrush(RowParts.ToneColor(ListUi.Tone.Warn));else v.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
            line.Children.Add(v);
            if(old is double o){var badge=Diff(value-o);badge.Margin=new Thickness(12,0,0,0);line.Children.Add(badge);}
            p.Children.Add(line);
        }
        var col=RowParts.ToneColor(tone);
        var b=new Border{Child=p,Padding=new Thickness(14,10,14,12),Margin=new Thickness(0,0,8,0),CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(1),
            Background=new SolidColorBrush(Color.FromArgb(0x12,col.R,col.G,col.B)),BorderBrush=new SolidColorBrush(Color.FromArgb(0x50,col.R,col.G,col.B))};
        return b;
    }
    static Border Placeholder()
    {
        var t=new TextBlock{Text="AFTER\n\nNot measured yet – make your change, keep the same task running, then press Measure after.",FontSize=12.5,TextWrapping=TextWrapping.Wrap};
        t.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
        var b=new Border{Child=t,Padding=new Thickness(14,10,14,12),CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(1)};
        b.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
        return b;
    }

    private void Tick(object? sender,EventArgs e)
    {
        cpu+=sensor.GetCpuUsage()/10;
        ram+=sensor.GetMemory().loadPercent/10.0;
        Meter.Value=++seconds;
        Guide.Text=$"Measuring  ·  {seconds} of 10 seconds";
        if(seconds<10)return;
        timer.Stop();
        bool comparing=baseline.HasValue;
        var first=baseline ?? (cpu,ram);
        var rows=new List<string[]>{new[]{"Before",$"{first.cpu:0.#}%",$"{first.ram:0.#}%"}};
        if(comparing)rows.Add(["After",$"{cpu:0.#}%",$"{ram:0.#}%"]);
        if(comparing)rows.Add(["Change",$"{cpu-first.cpu:+0.#;-0.#;0} pts",$"{ram-first.ram:+0.#;-0.#;0} pts"]);
        Readings.Content=Views.ToolkitView.ReportTable(["Sample","CPU","Memory"],[34,33,33],rows);
        baseline=first;
        // Before and After side by side; the After card carries coloured change badges.
        var cards=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};
        cards.Children.Add(Card("Before",first.cpu,first.ram,null,ListUi.Tone.Neutral));
        if(comparing){
            double total=(cpu-first.cpu)+(ram-first.ram);
            cards.Children.Add(Card("After",cpu,ram,first,total<=-1?ListUi.Tone.Good:total>=5?ListUi.Tone.Warn:ListUi.Tone.Accent));
        }else cards.Children.Add(Placeholder());
        Tiles.Content=cards;
        Advice.Text=ram>=90 ? "High memory use. Review the largest apps before starting another task." :
            cpu>=90 ? "High CPU load. Check busy apps and temperatures if you notice stuttering." :
            "No sustained high CPU or memory use in this sample. Compare FPS or task time to assess speed.";
        static string Change(double d)=>Math.Abs(d)<0.5?"about the same":$"{Math.Abs(d):0.#} percentage points {(d<0?"lower":"higher")}";
        Guide.Text=comparing ? $"Done – CPU use is {Change(cpu-first.cpu)}, RAM use is {Change(ram-first.ram)}." :
            "Step 2 – make one change, keep the same task running, then choose Measure after.";
        DrawSteps(comparing?4:1);
        Run.IsEnabled=true; Run.Content=comparing?"Repeat after":"Measure after";
    }
}
