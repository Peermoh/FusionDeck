using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;
namespace PCOptimizer.Controls;
public partial class ReportsPanel:UserControl
{
    public ReportsPanel(){
        InitializeComponent();
        Loaded+=(_,_)=>{Reports.Changed+=Refresh;Refresh();};
        Unloaded+=(_,_)=>Reports.Changed-=Refresh;
    }
    void Refresh(){
        Toggle.Content=Reports.Recording?"Stop and save":"Record gameplay";
        State.Text=(Reports.Recording?"Recording · "+(Reports.Live.Length>0?Reports.Live:"waiting for game frames")+"\n":"")+Reports.Status+" "+Reports.Error;
        if(Reports.Recording && Sessions.ItemsSource!=null)return;
        var list=Reports.Read("Games");
        if(Sessions.ItemsSource is not string[] old || !old.SequenceEqual(list)){
            Sessions.ItemsSource=list;Sessions.SelectedIndex=list.Length==0?-1:0;
            if(list.Length==0)Games.Text="Record a game to start a chart.";
        }
        PlotBattery();
        Battery.Text=string.Join("\n",Reports.Read("Battery").Take(16).DefaultIfEmpty("No samples saved."));
    }
    void PickSession(object sender,SelectionChangedEventArgs e){
        if(Frames==null)return;
        double[] samples=[];
        int i=Sessions.SelectedIndex;
        try{if(i>=0)samples=System.Text.Json.JsonSerializer.Deserialize<double[]>(Reports.Read("FrameTrend")[i])??[];}catch{}
        Frames.Update(samples.Select(v=>(double?)v),[]);
        Games.Text=Sessions.SelectedItem as string??"";
        if(samples.Length>0)Games.Text+=$"\nChart peak {samples.Max():0.0} FPS";
    }
    void PickRange(object sender,SelectionChangedEventArgs e){if(Chart!=null)PlotBattery();}
    void PlotBattery(){
        var rows=Reports.History().Where(p=>p.At>=DateTime.Now.AddDays(Range.SelectedIndex switch{0=>-1,1=>-7,_=>-30})).ToArray();
        Chart.Update(rows.Select(r=>r.Charge),rows.Select(r=>r.Health),100);
        var valid=rows.Where(x=>x.Health.HasValue).ToArray();
        Summary.Text=rows.Length==0?"Waiting for battery telemetry. Samples are taken every 15 minutes while running.":
            $"{rows[0].At:g} to {rows[^1].At:g}   /   {rows.Length} samples   /   "+
            (valid.Length>1?$"Health {valid[^1].Health:0.00}%   Change {valid[^1].Health-valid[0].Health:+0.00;-0.00;0.00} percentage points":"More capacity readings needed for a trend.");
    }
    void Csv(object sender,RoutedEventArgs e){
        var d=new Microsoft.Win32.SaveFileDialog{FileName="Battery.csv",Filter="CSV|*.csv"};
        if(d.ShowDialog()!=true)return;
        try{System.IO.File.WriteAllLines(d.FileName,Reports.History().Select(x=>FormattableString.Invariant($"{x.At:O},{x.Charge},{x.Health},{x.Capacity},{x.Cycles}")).Prepend("Time,ChargePercent,HealthPercent,FullCapacityMWh,Cycles"));}
        catch(Exception ex){State.Text=ex.Message;}
    }
    void Change(object s,RoutedEventArgs e){if(Reports.Recording)Reports.Stop();else Reports.Record();}
    void Export(object s,RoutedEventArgs e){
        var d=new Microsoft.Win32.SaveFileDialog{FileName="Performance.txt",Filter="Text|*.txt"};
        if(d.ShowDialog()==true)try{System.IO.File.WriteAllLines(d.FileName,new[]{"Game sessions"}.Concat(Reports.Read("Games")).Append("Battery history").Concat(Reports.Read("Battery")));}catch(Exception ex){State.Text=ex.Message;}
    }
}
