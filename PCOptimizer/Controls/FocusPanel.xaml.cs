using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Net.NetworkInformation;
using PCOptimizer.Services;

namespace PCOptimizer.Controls;
public partial class FocusPanel : UserControl
{
    private readonly DispatcherTimer timer = new() { Interval=TimeSpan.FromSeconds(1) };
    private readonly Queue<(double down,double up)> samples = new();
    private readonly Dictionary<string,(long rx,long tx)> last = new();
    private long stamp;
    public FocusPanel()
    {
        InitializeComponent();
        Loaded+=ListProfiles;
        DisplayTimer.Bind(this, timer);
        timer.Tick += (_,_) => Update();
        Loaded += (_,_) => { Refresh(this,null!); last.Clear(); samples.Clear(); Update();  };
        Unloaded += (_,_) => timer.Stop();
    }
    private void Refresh(object sender,RoutedEventArgs e)
    {
        var a=AppList.SelectedItem; var b=Other.SelectedItem;
        var names=FocusSession.Apps();
        AppList.ItemsSource=names; AppList.SelectedItem=a;
        Other.ItemsSource=new[]{"None"}.Concat(names).ToArray(); Other.SelectedItem=b;
        if (Other.SelectedIndex<0) Other.SelectedIndex=0;
        Power.IsEnabled=PerformanceService.GetPowerMode() is not (null or "Custom");
        if (!Power.IsEnabled) Power.SelectedIndex=0;
    }
    private void Sync()
    {
        Report.Text=FocusSession.Status;
        Fields.IsEnabled=Go.IsEnabled=!FocusSession.Running && !FocusSession.Busy;
        End.IsEnabled=FocusSession.Running && !FocusSession.Busy;
    }
    private void Update()
    {
        Sync();
        if (!IsVisible || Window.GetWindow(this)?.WindowState==WindowState.Minimized) return;
        var now=Environment.TickCount64;
        double scale=.008/Math.Max(1,now-stamp); stamp=now;
        double d=0,u=0;
        try {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if(n.OperationalStatus!=OperationalStatus.Up || n.NetworkInterfaceType==NetworkInterfaceType.Loopback) continue;
                var s=n.GetIPStatistics();
                if(last.TryGetValue(n.Id,out var p)) { d+=Math.Max(0,s.BytesReceived-p.rx)*scale; u+=Math.Max(0,s.BytesSent-p.tx)*scale; }
                last[n.Id]=(s.BytesReceived,s.BytesSent);
            }
        } catch(NetworkInformationException) { last.Clear(); Down.Text="Unavailable"; Up.Text=""; return; }
        samples.Enqueue((d,u)); if(samples.Count>45) samples.Dequeue();
        Down.Text=$"↓  {d:0.00}"; Up.Text=$"↑  {u:0.00}";
        var peak=Math.Max(.1,samples.Max(t=>Math.Max(t.down,t.up)));
        Download.Points.Clear(); Upload.Points.Clear();
        double x=45-samples.Count;
        foreach(var t in samples) {
            double pos=x++*Plot.ActualWidth/44;
            Download.Points.Add(new Point(pos,43-40*t.down/peak));
            Upload.Points.Add(new Point(pos,43-40*t.up/peak));
        }
    }
    private static readonly int[] Speeds={1,2,5,10,20};
    private LaunchProfile Choices()=>new(AppList.SelectedItem as string ?? "",
        Other.SelectedIndex>0 ? (string)Other.SelectedItem : "",Speeds[Math.Max(0,Speed.SelectedIndex)],
        Power.SelectedIndex>0 ? PerformanceService.PowerModes[Power.SelectedIndex-1].Name : "");
    private void ListProfiles(object? sender,EventArgs e)
    {
        if(!AppSettings.Current.LaunchProfilesEnabled)
            ProfileNote.Text="Automatic profiles are off. Saving a profile can turn them back on.";
        var current=Saved.SelectedItem;
        Saved.ItemsSource=LaunchProfiles.Rules.ToArray();
        Saved.SelectedItem=current;
        if(Saved.SelectedIndex<0 && Saved.Items.Count>0)Saved.SelectedIndex=0;
    }
    private void SaveProfile(object sender,RoutedEventArgs e)
    {
        var profile=Choices();
        if(profile.App=="" || (profile.Other=="" && profile.Mode=="") || profile.App==profile.Other)
        {
            ProfileNote.Text="Select a focus app and choose a power mode or a different app to limit.";
            return;
        }
        var prompt=AppSettings.Current.LaunchProfilesEnabled
            ? "Save and activate this automatic profile? This replaces any profile for the same app."
            : "Save this profile and enable all saved automatic profiles again?";
        if(SkinDialog.Show(Window.GetWindow(this),prompt+"\n"+profile.Label,"Automatic profiles",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        LaunchProfiles.Save(profile);
        ListProfiles(sender,e);
        Saved.SelectedItem=profile;
        ProfileNote.Text="Automatic profile saved. An active session keeps its settings until Stop.";
    }
    private void RemoveProfile(object sender,RoutedEventArgs e)
    {
        if(Saved.SelectedItem is not LaunchProfile rule)return;
        if(SkinDialog.Show(Window.GetWindow(this),"Remove this saved profile?\n"+rule.Label,"Automatic profiles",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        LaunchProfiles.Rules.Remove(rule);
        LaunchProfiles.Update();
        ListProfiles(sender,e);
        ProfileNote.Text="Removed. Use Stop to end an active session.";
    }
    private void LoadProfile(object sender,RoutedEventArgs e)
    {
        if(Saved.SelectedItem is not LaunchProfile rule || FocusSession.Running)return;
        Refresh(sender,e);
        if(!AppList.Items.Contains(rule.App))AppList.ItemsSource=AppList.Items.Cast<string>().Append(rule.App).ToArray();
        if(rule.Other!="" && !Other.Items.Contains(rule.Other))Other.ItemsSource=Other.Items.Cast<string>().Append(rule.Other).ToArray();
        AppList.SelectedItem=rule.App;
        Other.SelectedItem=rule.Other==""?"None":rule.Other;
        Speed.SelectedIndex=Array.IndexOf(Speeds,rule.Mbps);
        Power.SelectedIndex=Power.IsEnabled?Array.FindIndex(PerformanceService.PowerModes,m=>m.Name==rule.Mode)+1:0;
        ProfileNote.Text="Loaded. Save profile to update the rule.";
    }
    private async void Start(object sender,RoutedEventArgs e)
    {
        var rule=Choices();
        var task=FocusSession.Start(rule.App,rule.Other,rule.Mbps,rule.Mode);
        Sync(); await task; Sync();
    }
    private async void Stop(object sender,RoutedEventArgs e) { var t=FocusSession.Stop(); Sync(); await t; Sync(); }
    private async void Ping(object sender,RoutedEventArgs e)
    {
        Probe.IsEnabled=false; Quality.Text="Testing 1.1.1.1…";
        try {
            var p=await NetworkService.PingTestAsync("1.1.1.1",6);
            Quality.Text=p.LossPercent==100 ? "No replies. ICMP may be blocked." : $"{p.AvgMs:0} ms average · {p.JitterMs:0.#} ms jitter · {p.LossPercent:0}% loss";
        } finally { Probe.IsEnabled=true; }
    }
}
