using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;
namespace PCOptimizer.Controls;

public partial class LoadSample : UserControl
{
    private (double cpu,double ram)? baseline;
    private readonly System.Windows.Threading.DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    private readonly SystemMonitor sensor=new();
    private int seconds;
    private double cpu,ram;
    public LoadSample()
    {
        InitializeComponent();
        timer.Tick+=Tick;
    }
    private void Reset(object sender,RoutedEventArgs e)
    {
        timer.Stop(); baseline=null; Run.IsEnabled=true; Run.Content="Measure before"; Guide.Text="1   Take a 10-second reading before changing anything.";
        Meter.Value=0; Readings.Text=Advice.Text="";
    }
    private void Sample(object sender,RoutedEventArgs e)
    {
        timer.Stop();
        Run.IsEnabled=false; Meter.Value=0; Guide.Text="Measuring for 10 seconds…";
        cpu=ram=seconds=0;
        sensor.GetCpuUsage();
        timer.Start();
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
        Readings.Text=$"Before    CPU {first.cpu:0.#}%    RAM {first.ram:0.#}%";
        if(baseline.HasValue)
            Readings.Text+=$"\nAfter       CPU {cpu:0.#}%    RAM {ram:0.#}%";
        baseline=first;
        Advice.Text=ram>=90 ? "High memory use. Review the largest apps before starting another task." :
            cpu>=90 ? "High CPU load. Check busy apps and temperatures if you notice stuttering." :
            "No sustained high CPU or memory use in this sample. Compare FPS or task time to assess speed.";
        static string Change(double d)=>Math.Abs(d)<0.5?"about the same":$"{Math.Abs(d):0.#} percentage points {(d<0?"lower":"higher")}";
        Guide.Text=comparing ? $"CPU use is {Change(cpu-first.cpu)}. RAM use is {Change(ram-first.ram)}." :
            "2   Make one change, such as closing unused tabs. Repeat the same task and choose Measure after.";
        Run.IsEnabled=true; Run.Content=comparing?"Repeat after":"Measure after";
    }
}
