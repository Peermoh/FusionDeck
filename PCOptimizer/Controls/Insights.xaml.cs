using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PCOptimizer.Services;
using PCOptimizer.Windows;

namespace PCOptimizer.Controls;

public partial class Insights:UserControl
{
    static AppSettings S=>AppSettings.Current;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(3)};
    CancellationTokenSource? scan;
    public Insights()
    {
        InitializeComponent();
        FromTime.Text=TimeSpan.FromMinutes(S.QuietFrom).ToString(@"hh\:mm");
        ToTime.Text=TimeSpan.FromMinutes(S.QuietTo).ToString(@"hh\:mm");
        DisplayTimer.Bind(this, timer);
        timer.Tick+=(_,_)=>Update();
        Loaded+=(_,_)=>{Update();};
        Unloaded+=(_,_)=>{timer.Stop();scan?.Cancel();};
    }
    bool Ask(string message)=>SkinDialog.Show(Window.GetWindow(this),message,"FusionDeck",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    void Update()
    {
        BagButton.Content=S.BagEnabled?"Disable bag mode":"Enable bag mode";
        BagButton.IsEnabled=S.BagEnabled||Comfort.HasLid;
        BagInfo.Text=Comfort.BagStatus;
        QuietInfo.Text=(S.QuietEnabled?"Enabled   /   ":"Off   /   ")+Comfort.QuietStatus;
        Schedule.Content=S.QuietEnabled?"Update schedule":"Enable schedule";
        Off.IsEnabled=S.QuietEnabled||S.QuietRestoreFan>=0||S.QuietRestoreHz>0||S.QuietRestoreGpu;
        Track.Content=S.TrackImpact?"Pause comparisons":"Start comparisons";
        if(History.IsVisible)
        {
            Info.Text=Impact.Status;
            HistoryText.Text=Impact.Report();
        }
    }
    void Refresh(object sender,RoutedEventArgs e)=>Update();
    void ShowOptions(object sender,RoutedEventArgs e)
    {
        History.Visibility=Visibility.Collapsed;
        Options.Visibility=Options.IsVisible?Visibility.Collapsed:Visibility.Visible;Update();
    }
    void ShowHistory(object sender,RoutedEventArgs e)
    {
        Options.Visibility=Visibility.Collapsed;
        History.Visibility=History.IsVisible?Visibility.Collapsed:Visibility.Visible;Update();
    }
    void ToggleTracking(object sender,RoutedEventArgs e)
    {
        if(!Ask(S.TrackImpact?"Pause sampling and keep saved history?":"Sample CPU, available RAM and temperature every 3 seconds while FusionDeck runs and save the most recent 40 comparisons locally?"))return;
        S.TrackImpact=!S.TrackImpact;S.Save();
        if(S.TrackImpact)Impact.Enable();else Impact.Disable();
        Update();
    }
    void Mood(object sender,RoutedEventArgs e)
    {
        if(!Ask(S.MoodRing?"Turn off the gadget mood ring?":"Color the gadget border by CPU load, memory pressure and temperature? Blue means low, green means moderate and red means high."))return;
        S.MoodRing=!S.MoodRing;S.Save();
        Feedback.Text=S.MoodRing?"Mood ring on. Open the desktop gadget to see its edge change color.":"Mood ring off.";
    }
    void Bag(object sender,RoutedEventArgs e)
    {
        if(!Ask(S.BagEnabled?"Disable automatic sleep for a hot laptop with a closed lid?":"Allow automatic sleep when the lid is closed and three consecutive temperature readings reach 85 \u00b0C? This may interrupt work even on an external display. Sleep is never guaranteed."))return;
        Comfort.ResetReadings();S.BagEnabled=!S.BagEnabled;S.Save();Update();
    }
    async void SetSchedule(object sender,RoutedEventArgs e)
    {
        bool on=sender==Schedule;
        int from=S.QuietFrom,to=S.QuietTo;
        if(on)
        {
            if(!TimeOnly.TryParseExact(FromTime.Text,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var f)||
               !TimeOnly.TryParseExact(ToTime.Text,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var t)||f==t)
            {Feedback.Text="Enter two different times, for example 22:00 and 07:00.";return;}
            from=f.Hour*60+f.Minute;to=t.Hour*60+t.Minute;
        }
        if(!Ask(on?$"Every day from {FromTime.Text} until {ToTime.Text}, allow Silent fan mode, 60 Hz and Eco GPU on supported hardware? The display may blink and GPU apps may be interrupted. Restore scheduled changes at the end or on exit.":"Disable quiet hours and restore settings still controlled by the schedule?"))return;
        S.QuietEnabled=on;S.QuietFrom=from;S.QuietTo=to;S.Save();Feedback.Text="";
        await Comfort.Sync();Update();
    }
    void CloseResult(object sender,RoutedEventArgs e){if(scan==null&&MainActions.Visibility==Visibility.Collapsed){Snapshot(sender,e);return;}scan?.Cancel();Output.Visibility=Visibility.Collapsed;}
    internal void BeginInvokeAction(int kind)
    {
        MainActions.Visibility=Visibility.Collapsed;
        if(kind==0)Snapshot(this,new());
        if(kind==1)Options.Visibility=Visibility.Visible;
        if(kind==2)History.Visibility=Visibility.Visible;
        if(kind==3){MainActions.Visibility=Visibility.Visible;foreach(UIElement x in MainActions.Children)x.Visibility=Visibility.Collapsed;MainActions.Children[3].Visibility=Visibility.Visible;}
        Update();
    }
    internal void ShowResult(SlowSnapshot.Result report)
    {
        SnapshotCards.Children.Clear();
        TextBlock Line(string value,int size=13,string brush="TextBrush",bool bold=false){
            var line=new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Margin=new Thickness(0,2,0,3)};
            line.SetResourceReference(ForegroundProperty,brush);return line;
        }
        var attention=report.Hot||report.Metrics.Any(x=>x.Review);
        SnapshotCards.Children.Add(Line(attention?"Worth reviewing":"10-second check complete",19,attention?"WarnBrush":"AccentLightBrush",true));
        SnapshotCards.Children.Add(Line(report.Summary,14));
        SnapshotCards.Children.Add(Line(report.Power,12,"SubTextBrush"));
        SnapshotCards.Children.Add(Line(report.Heat,13,report.Hot?"WarnBrush":"TextBrush",true));
        foreach(var item in report.Metrics.OrderByDescending(x=>x.Review)){
            var panel=new StackPanel();
            string ink=item.Review?"WarnBrush":"AccentLightBrush";
            var row=new DockPanel();
            var metric=Line(item.Value,15,ink,true);DockPanel.SetDock(metric,Dock.Right);row.Children.Add(metric);
            row.Children.Add(Line(item.Name,15,"TextBrush",true));panel.Children.Add(row);
            if(item.Percent is double used){
                var bar=new ProgressBar{Value=Math.Clamp(used,0,100),Maximum=100,Height=5,Margin=new Thickness(0,4,0,6)};
                bar.SetResourceReference(ForegroundProperty,ink);panel.Children.Add(bar);
            }
            panel.Children.Add(Line(item.Hint,12,item.Review?"WarnBrush":"SubTextBrush"));
            if(item.Rows.Length>0){
                var table=Views.ToolkitView.ReportTable(["Process","Reading"],[58,42],item.Rows);
                if(item.Review)panel.Children.Add(table);
                else panel.Children.Add(new Expander{Header=$"Process details ({item.Rows.Length})",Content=table,Margin=new Thickness(0,5,0,0)});
            }
            if(item.Rows.Length==0)panel.Children.Add(Line("No process readings in this sample.",12,"SubTextBrush"));
            var box=new Border{Child=panel,Padding=new Thickness(13,9,13,9),CornerRadius=new CornerRadius(12),Margin=new Thickness(0,9,0,0)};
            box.SetResourceReference(Border.BackgroundProperty,"CardBrush");SnapshotCards.Children.Add(box);
        }
        SnapshotCards.Children.Add(new Expander{Header="Technical details",IsExpanded=S.AdvancedView,Content=Line(report.Details,12),Margin=new Thickness(0,12,0,0)});
    }
    async void Snapshot(object sender,RoutedEventArgs e)
    {
        if(scan!=null)return;
        using var source=new CancellationTokenSource();
        scan=source;Slow.IsEnabled=false;Output.Visibility=Visibility.Visible;
        Progress.Value=0;Progress.Visibility=Visibility.Visible;Dismiss.Content="Cancel";
        Answer.Text="Sampling apps and hardware for 10 seconds...";
        var progress=new Progress<int>(i=>{if(source==scan)Progress.Value=i;});
        try{
            SnapshotCards.Children.Clear();
            var report=await Task.Run(()=>SlowSnapshot.Measure(progress,source.Token));
            source.Token.ThrowIfCancellationRequested();
            Answer.Text="";
            ShowResult(report);
        }
        catch(OperationCanceledException){Output.Visibility=Visibility.Collapsed;}
        catch(Exception ex){Answer.Text="Could not complete snapshot. "+ex.Message;}
        finally{scan=null;Slow.IsEnabled=true;Progress.Visibility=Visibility.Collapsed;Dismiss.Content=MainActions.Visibility==Visibility.Collapsed?"Run again":"Close";}
    }
}
