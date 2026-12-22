using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;
namespace PCOptimizer.Controls;
public partial class ReportsPanel:UserControl
{
    public ReportsPanel(){
        InitializeComponent();
        SessionGlass.Source=Helpers.ListUi.Glass("chart",30).Source;
        GameGlass.Source=Helpers.ListUi.Glass("game",30).Source;
        BatteryGlass.Source=Helpers.ListUi.Glass("battery",30).Source;
        Loaded+=(_,_)=>{Reports.Changed+=Refresh;Refresh();};
        Unloaded+=(_,_)=>Reports.Changed-=Refresh;
    }
    void Refresh(){
        Toggle.Content=Reports.Recording?"Stop and save":"Record gameplay";
        ShowRecording();
        State.Text=(Reports.Recording?"Recording · "+(Reports.Live.Length>0?Reports.Live:"waiting for game frames")+"\n":"")+Reports.Status+" "+Reports.Error;
        if(Reports.Recording && Sessions.ItemsSource!=null)return;
        var list=Reports.Read("Games");
        if(!Reports.Recording&&string.IsNullOrWhiteSpace(State.Text))
            State.Text=list.Length==0?"No sessions saved yet. Press \"Record gameplay\", play for a while, then \"Stop and save\".":$"{list.Length} saved session(s). Pick one to see its chart.";
        if(Sessions.ItemsSource is not string[] old || !old.SequenceEqual(list)){
            Sessions.ItemsSource=list;Sessions.SelectedIndex=list.Length==0?-1:0;
            if(list.Length==0)Games.Content="Record a game to start a chart.";
        }
        PlotBattery();
        Battery.Content=Views.ToolkitView.HistoryTable(["Time","Power","Charge","Activity"],Reports.Read("Battery").Take(16));
    }
    /// <summary>Recording state as a coloured card: red dot while recording, amber on a problem, grey when idle.</summary>
    void ShowRecording(){
        bool problem=!string.IsNullOrWhiteSpace(Reports.Error);
        var tone=Reports.Recording?Helpers.ListUi.Tone.Bad:problem?Helpers.ListUi.Tone.Warn:Helpers.ListUi.Tone.Neutral;
        var c=RowParts.ToneColor(tone);
        RecordCard.Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb((byte)(tone==Helpers.ListUi.Tone.Neutral?0x0C:0x1C),c.R,c.G,c.B));
        RecordCard.BorderBrush=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x50,c.R,c.G,c.B));
        RecordDot.Background=new System.Windows.Media.SolidColorBrush(c);
        RecordTitle.Text=Reports.Recording?"● Recording now":problem?"Recording could not start":"Not recording";
        RecordTitle.Foreground=tone==Helpers.ListUi.Tone.Neutral?(System.Windows.Media.Brush)FindResource("TextBrush"):new System.Windows.Media.SolidColorBrush(c);
    }
    /// <summary>A small reading tile: label (12.5 grey) over a bold value; tinted when the value is worth a look.</summary>
    internal static Border Tile(string label,string value,Helpers.ListUi.Tone tone=Helpers.ListUi.Tone.Neutral){
        var c=RowParts.ToneColor(tone);
        var p=new StackPanel();
        var l=new TextBlock{Text=label.ToUpperInvariant(),FontSize=11.5,FontWeight=FontWeights.SemiBold};
        l.SetResourceReference(TextBlock.ForegroundProperty,"SubTextBrush");
        var v=new TextBlock{Text=value,FontSize=15,FontWeight=FontWeights.Bold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0)};
        if(tone==Helpers.ListUi.Tone.Neutral)v.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");else v.Foreground=new System.Windows.Media.SolidColorBrush(c);
        p.Children.Add(l);p.Children.Add(v);
        var b=new Border{Child=p,Padding=new Thickness(12,8,12,9),Margin=new Thickness(0,0,8,8),CornerRadius=new CornerRadius(8),BorderThickness=new Thickness(1)};
        if(tone==Helpers.ListUi.Tone.Neutral){b.SetResourceReference(Border.BackgroundProperty,"InputBrush");b.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");}
        else{b.Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x1C,c.R,c.G,c.B));b.BorderBrush=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x50,c.R,c.G,c.B));}
        return b;
    }
    static double? Lead(string text){
        var m=System.Text.RegularExpressions.Regex.Match(text,@"-?\d+([.,]\d+)?");
        return m.Success&&double.TryParse(m.Value.Replace(',','.'),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var d)?d:null;
    }
    void PickSession(object sender,SelectionChangedEventArgs e){
        if(Frames==null)return;
        double[] samples=[];
        int i=Sessions.SelectedIndex;
        try{if(i>=0)samples=System.Text.Json.JsonSerializer.Deserialize<double[]>(Reports.Read("FrameTrend")[i])??[];}catch{}
        Frames.Update(samples.Select(v=>(double?)v),[]);
        var fields=(Sessions.SelectedItem as string??"").Split("   ",5,StringSplitOptions.TrimEntries);
        string[] names=["Recorded","Game","Duration","Frame rate","Temperature"];
        var rows=fields.Select((x,n)=>new[]{names[n],x}).ToList();
        if(samples.Length>0)rows.Add(["Chart peak",$"{samples.Max():0.0} FPS"]);
        if(rows.Count==0){Games.Content=Views.ToolkitView.ReportTable(["Session","Reading"],[30,70],rows);return;}
        // Session readings as tiles; a low frame rate or a hot CPU is tinted so it stands out.
        var tiles=new WrapPanel();
        foreach(var r in rows){
            var tone=Helpers.ListUi.Tone.Neutral;
            if(r[0]=="Frame rate"&&Lead(r[1]) is double fps&&fps>0&&fps<30)tone=Helpers.ListUi.Tone.Warn;
            if(r[0]=="Temperature"&&Lead(r[1]) is double t&&t>=90)tone=Helpers.ListUi.Tone.Warn;
            tiles.Children.Add(Tile(r[0],r[1],tone));
        }
        Games.Content=tiles;
    }
    void PickRange(object sender,SelectionChangedEventArgs e){if(Chart!=null)PlotBattery();}
    void PlotBattery(){
        var rows=Reports.History().Where(p=>p.At>=DateTime.Now.AddDays(Range.SelectedIndex switch{0=>-1,1=>-7,_=>-30})).ToArray();
        Chart.Update(rows.Select(r=>r.Charge),rows.Select(r=>r.Health),100);
        var valid=rows.Where(x=>x.Health.HasValue).ToArray();
        var tiles=new WrapPanel();
        if(rows.Length>0){
            var last=rows[^1];
            if(last.Charge is double ch)tiles.Children.Add(Tile("Charge now",$"{ch:0} %",ch<20?Helpers.ListUi.Tone.Warn:Helpers.ListUi.Tone.Neutral));
            if(valid.Length>0){
                double h=valid[^1].Health!.Value;
                tiles.Children.Add(Tile(h<80?"Health · worth a look":"Health",$"{h:0.0} %",h<80?Helpers.ListUi.Tone.Warn:Helpers.ListUi.Tone.Good));
            }
            if(last.Capacity>0)tiles.Children.Add(Tile("Full capacity",$"{last.Capacity:N0} mWh"));
            if(last.Cycles is int cy)tiles.Children.Add(Tile("Charge cycles",cy.ToString("N0")));
            if(valid.Length>1){
                double change=valid[^1].Health!.Value-valid[0].Health!.Value;
                tiles.Children.Add(Tile("Health change",$"{change:+0.00;-0.00;0.00} pts",change<=-2?Helpers.ListUi.Tone.Warn:Helpers.ListUi.Tone.Neutral));
            }
        }
        BatteryTiles.Content=tiles.Children.Count>0?tiles:null;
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
