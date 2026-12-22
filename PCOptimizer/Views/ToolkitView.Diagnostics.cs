using Frame=PCOptimizer.Services.Observations.Frame;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Controls;
using PCOptimizer.Services;
using PCOptimizer.Helpers;
using static PCOptimizer.Services.WindowsReadings;
using static PCOptimizer.Services.Observations;

namespace PCOptimizer.Views;

internal sealed partial class ToolkitView
{
    static string IncidentName(WindowsReadings.Event e){
        if(e.Get("AppName").Trim() is {Length:>0} name)return name;
        var exe=System.Text.RegularExpressions.Regex.Match(e.Message,@"[\w.-]+\.exe\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return exe.Success?exe.Value:e.Source;
    }
    internal static (string level,string title,string action) Advice(int id,int count)=>id switch{
        41 or 6008=>(count>1?"High priority":"Review","Unexpected shutdown","Check the charger and temperatures. Back up important files if it repeats."),
        1001=>("High priority","Windows stop error","Save your work and check the stop code below. Review recent driver changes. Seek service if crashes continue."),
        1002=>(count>1?"Review":"Monitor","App stopped responding",count>1?"Repeated hang records. Restart and update the affected app. Check memory use if several apps froze together.":"Reopen the app. If it happens again, check for updates. One hang alone does not indicate a hardware fault."),
        _=>(count>1?"Review":"Monitor","App closed unexpectedly","Check the app version and failing module below. Update the app and record what you were doing if this recurs.")
    };
    static Expander Details(string title,string content)=>new(){Header=title,Content=Lines(content,"Details"),IsExpanded=S.AdvancedView};
    async Task PingTest()
    {
        var gateway=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211&&n.OperationalStatus==OperationalStatus.Up)?
            .GetIPProperties().GatewayAddresses.FirstOrDefault(x=>x.Address.AddressFamily==AddressFamily.InterNetwork)?.Address;
        if(gateway==null){status.Text="No connected Wi-Fi IPv4 gateway.";return;}
        if(!Ask("Send ten diagnostic pings to your Wi-Fi gateway and Cloudflare DNS (1.1.1.1)? This sends no files or browsing history."))return;
        async Task<long[]> Probe(string target)
        {
            using var ping=new Ping();
            var times=new List<long>();
            for(int i=0;i<10;i++)
            {
                try{var reply=await ping.SendPingAsync(target,950);if(reply.Status==IPStatus.Success)times.Add(reply.RoundtripTime);}catch{}
                await Task.Delay(220);
            }
            return times.ToArray();
        }
        var results=await Task.WhenAll(Probe(gateway.ToString()),Probe("1.1.1.1"));
        static double? Jitter(long[] t)=>t.Length>1?t.Zip(t.Skip(1),(a,b)=>Math.Abs(b-a)).Average():null;
        var run=new PingHistory.Run(DateTime.Now,gateway.ToString(),
            results[0].Length,results[0].Length>0?results[0].Average():null,results[0].Length>0?results[0].Max():null,Jitter(results[0]),
            results[1].Length,results[1].Length>0?results[1].Average():null,results[1].Length>0?results[1].Max():null,Jitter(results[1]));
        PingHistory.Add(run);
        string advice=results.Any(t=>t.Length==0)?"One or both targets did not reply. Check browsing before diagnosing a fault. Some devices ignore pings.":
            results[0].Length<10||results[0].Max()>50?"Local delays or missed replies. Test beside the router and compare with Ethernet.":
            results[1].Length<10?"Router replied consistently. Check your internet connection and VPN, then retest.":
            results[1].Max()-results[1].Min()>50?"Internet latency varied. Pause large transfers and retest.":"Both targets replied to every ping. Repeat during a slowdown to catch intermittent problems.";
        // Values are coloured: green when fine, amber when worth a look, red when poor.
        TextBlock Coloured(string text,ListUi.Tone tone){var t=Value(text);if(tone!=ListUi.Tone.Neutral)t.Foreground=new System.Windows.Media.SolidColorBrush(ToneColour(tone));return t;}
        ListUi.Tone LossTone(int replies)=>replies==10?ListUi.Tone.Good:replies>=8?ListUi.Tone.Warn:ListUi.Tone.Bad;
        ListUi.Tone MsTone(double? ms,bool router)=>ms is not {} v?ListUi.Tone.Bad:v<(router?10:60)?ListUi.Tone.Good:v<(router?50:150)?ListUi.Tone.Warn:ListUi.Tone.Bad;
        var rows=new[]{(Name:"Router "+gateway,Times:results[0],Router:true),(Name:"Internet 1.1.1.1",Times:results[1],Router:false)}.Select(x=>{
            int n=x.Times.Length;double? avg=n>0?x.Times.Average():null;double? jit=Jitter(x.Times);
            return (new object[]{x.Name,Coloured($"{n}/10",LossTone(n)),Coloured($"{(10-n)*10}%",LossTone(n)),Coloured(avg is {} a?$"{a:0.#} ms":"—",MsTone(avg,x.Router)),
                Coloured(n>0?x.Times.Max()+" ms":"—",ListUi.Tone.Neutral),Coloured(jit is {} j?$"{j:0.#} ms":"—",jit is {} jj&&jj>=20?ListUi.Tone.Warn:ListUi.Tone.Neutral)},
                n<10?(ListUi.Tone?)LossTone(n):null,"");
        });
        string rating=PingHistory.Rate(run);
        var result=new StackPanel();
        var head=new WrapPanel{Margin=new System.Windows.Thickness(0,4,0,0)};
        head.Children.Add(RatingPill(rating));
        head.Children.Add(Secondary(advice));
        result.Children.Add(head);
        result.Children.Add(FlagTable(["Destination","Replies","Missed","Average","Peak","Variation"],[28,14,14,15,13,16],rows));
        Card("Connection test   /   "+DateTime.Now.ToShortTimeString(),"",result,help:"Ten pings to your router and to 1.1.1.1. Variation is the average change between consecutive replies. VPNs and ICMP filtering can affect results. "+PingHistory.RatingRule);
        ConnectionHistoryCard();
        scroll.ScrollToBottom();
    }
    static System.Windows.Controls.Border RatingPill(string rating)=>rating switch{
        "Good"=>StatePill(GlyphCheck,"Good",ListUi.Tone.Good,12),
        "Fair"=>StatePill(GlyphWarn,"Fair",ListUi.Tone.Warn,12),
        _=>StatePill(GlyphWarn,"Poor",ListUi.Tone.Bad,12)};
    System.Windows.UIElement? historyCard;
    /// <summary>The saved connection tests (newest first), one compact row per run.</summary>
    void ConnectionHistoryCard()
    {
        if(historyCard!=null)body.Children.Remove(historyCard);
        historyCard=null;
        var runs=PingHistory.Load();
        if(runs.Count==0)return;
        string Ms(double? v)=>v is {} x?$"{x:0} ms":"—";
        var rows=runs.Select(r=>{
            string rating=PingHistory.Rate(r);
            return (new object[]{Stacked(r.At.ToString("ddd d MMM  HH:mm"),"Router "+r.Gateway),
                Stacked(Ms(r.RouterAvg),$"{(PingHistory.Sent-r.RouterReplies)*10}% missed"),
                Stacked(Ms(r.NetAvg),$"{(PingHistory.Sent-r.NetReplies)*10}% missed"),RatingPill(rating)},
                rating=="Poor"?(ListUi.Tone?)ListUi.Tone.Bad:rating=="Fair"?ListUi.Tone.Warn:null,"");
        });
        Card("Test history",$"Last {runs.Count} test{(runs.Count==1?"":"s")} on this PC.",FlagTable(["When","Router average","Internet average","Result"],[30,22,22,26],rows),help:PingHistory.RatingRule);
        historyCard=body.Children[^1];
    }
    readonly StackPanel liveCharts=new();
    void DrawTimeline(){
        liveCharts.Children.Clear();
        var recent=timeline.ToArray();
        if(recent.Length>0){
            Chart("Live CPU",recent.Select(x=>(x.At.ToString("T"),x.Cpu)),"%",liveCharts);
            Chart("Live memory",recent.Select(x=>(x.At.ToString("T"),(double)x.Ram)),"%",liveCharts);
            Chart("Live temperature",recent.Where(x=>x.Temp.HasValue).Select(x=>(x.At.ToString("T"),x.Temp!.Value)),"°C",liveCharts);
            Chart("Live network",recent.Where(x=>x.Mbps.HasValue).Select(x=>(x.At.ToString("T"),x.Mbps!.Value)),"Mbps",liveCharts);
        }
    }
    async Task Diagnostics()
    {
        switch(current)
        {
            case "What woke my PC?":
                await WakeReportPage();break;
            case "Charger detective":
                var b=await Task.Run(BatteryHealth.Read);
                var ps=System.Windows.Forms.SystemInformation.PowerStatus;
                var percent=ps.BatteryLifePercent is >=0 and <=1?100d*ps.BatteryLifePercent:b.ChargePercent;
                bool incoming=b.ChargeRateMW is >0 and <1000000;
                bool outgoing=b.DischargeRateMW is >0 and <1000000;
                string flow=!b.Present?"No battery":outgoing?"Discharging":incoming?"Charging":"No measurable flow";
                string watts=!b.Present?"Unavailable":outgoing?$"-{b.DischargeRateMW/1000d:0.0} W":incoming?$"+{b.ChargeRateMW/1000d:0.0} W":"Zero or unavailable";
                string guide=!b.Present?"Battery telemetry is unavailable.":!b.OnAc?"Windows is not reporting AC. If plugged in, check the outlet and connector.":outgoing?"Battery drain on AC can occur under load. Check again at idle and verify the adapter rating if it continues.":incoming?"The battery is accepting charge.":percent>=95?"Near full charge. Charging may pause while the adapter powers the laptop.":"Charging may be paused. Check Battery Controls for a charge limit, then reconnect and refresh.";
                Card(b.OnAc?"Plugged in":"AC not detected",guide,ReportTable(["Battery","Activity","Battery power","Voltage"],[1,1.5,1.5,1],new[]{new[]{b.Present&&percent.HasValue?$"{percent:0}%":"Unavailable",flow,watts,b.VoltageV is >0 and <100?$"{b.VoltageV:0.00} V":"Unavailable"}}));
                Card("Power source history","Battery power measures flow into or out of the battery. Adapter wattage is unavailable here.");
                var points=Load<Frame>("PcTimeline");
                var changes=points.Zip(points.Skip(1)).Where(x=>x.First.Ac!=x.Second.Ac||x.First.Ac&&x.Second.Ac&&x.First.Charge-x.Second.Charge>=1&&x.Second.At-x.First.At<TimeSpan.FromMinutes(3));
                if(changes.Any())Card("Observed changes",control:ReportTable(["Time","Event"],[34,66],changes.TakeLast(25).Reverse().Select(x=>new[]{$"{x.Second.At:g}",x.First.Ac==x.Second.Ac?"Charge fell while plugged in":x.Second.Ac?"AC connected":"AC disconnected"})));
                var supply=Reports.Read("Supply").Take(30).ToArray();
                if(supply.Length>0)Card("Windows power events",control:HistoryTable(["Time","Power event","Charge"],supply));
                if(!changes.Any()&&supply.Length==0)Card("No recorded power changes",S.HistoryEnabled?$"{points.Count()} saved samples. Refresh after a power source change to check for interruptions.":"Enable device history to record future power changes.");break;
            case "Cooling health":
                var read=await Task.Run(()=> (AsusAcpi.Instance?.CpuTempC(),AsusAcpi.Instance?.FanRpm(AsusAcpi.CpuFan)));
                Card("Current sensors",read.Item1==null||read.Item2==null?"Compatible CPU temperature and fan RPM unavailable.":$"{read.Item1} \u00b0C    /    {read.Item2} RPM");
                Card("Matched weekly readings",Cooling(Load<Week>("CoolingWeeks")));break;
            case "SSD health":
                var storage=await Maintenance.Storage();
                StorageCards(storage);break;
            case "USB monitor":
                await UsbDrivesCard();
                var devices=await Task.Run(Usb);
                var groups=devices.GroupBy(x=>(x.Name,x.Status)).OrderBy(x=>x.Key.Name);
                var list=Devices(groups.Select(g=>(g.Key.Name,g.Count(),g.Key.Status)));
                Card($"{devices.Count} connected devices","Grouped by name and status",list);
                var history=Reports.Read("UsbEvents").Take(40).ToArray();
                if(history.Length>0)Card("Connection history",control:HistoryTable(["Time","Event","Device"],history));
                else Card("Connection history","No changes recorded yet.");break;
            case "Performance timeline":
                var data=Load<Frame>("PcTimeline");
                body.Children.Add(liveCharts);DrawTimeline();
                var ranges=new ComboBox{ItemsSource=new[]{"Last hour","Last 6 hours","Last 24 hours","All saved history"},SelectedIndex=3,Width=190,HorizontalAlignment=System.Windows.HorizontalAlignment.Left};
                var savedCharts=new StackPanel();
                Card("Saved history","One-minute samples recorded on this PC",ranges);
                body.Children.Add(savedCharts);
                void PlotRange(){
                    savedCharts.Children.Clear();
                    int hours=ranges.SelectedIndex switch{0=>1,1=>6,2=>24,_=>0};
                    var cutoff=hours==0?DateTime.MinValue:DateTime.Now.AddHours(-hours);
                    var window=data.Where(x=>x.At>=cutoff).OrderBy(x=>x.At).ToArray();
                    if(window.Length==0){Card("No saved samples","Select a wider range or enable device history.",target:savedCharts);return;}
                    string Stamp(Frame f)=>f.At.ToString("MMM d HH:mm");
                Chart("CPU",window.Select(x=>(Stamp(x),x.Cpu)),"%",savedCharts);
                Chart("Memory",window.Select(x=>(Stamp(x),(double)x.Ram)),"%",savedCharts);
                Chart("Temperature",window.Where(x=>x.Temp!=null).Select(x=>(Stamp(x),x.Temp!.Value)),"\u00b0C",savedCharts);
                Chart("Network traffic",window.Where(x=>x.Mbps!=null).Select(x=>(Stamp(x),x.Mbps!.Value)),"Mbps",savedCharts);
                Card("Recent samples",target:savedCharts,control:ReportTable(["Time","CPU","RAM","Temp","Network"],[26,15,15,19,25],window.TakeLast(30).Reverse().Select(x=>new[]{Stamp(x),$"{x.Cpu:0}%",$"{x.Ram}%",x.Temp.HasValue?$"{x.Temp:0.#} °C":"—",x.Mbps.HasValue?$"{x.Mbps:0.##} Mbps":"—"})));
                }
                ranges.SelectionChanged+=(_,_)=>PlotRange();
                PlotRange();break;
            case "Boot tracker":
                var events=await Task.Run(Boots);
                var boots=events.Where(x=>x.Id==100&&x.Ms("BootTime")>0).Take(30).Reverse().ToArray();
                Chart("Startup duration",boots.Select(x=>(x.At.ToString("g"),x.Ms("BootTime"))),"s");
                Card("Recent startups",control:ReportTable(["Time","Duration"],[60,40],boots.Reverse().Select(x=>new[]{$"{x.At:g}",$"{x.Ms("BootTime"):0.0} s"})));
                var delays=events.Where(x=>x.Id==101).Take(35).Select(x=>new[]{$"{x.At:g}",x.Get("Name"),$"{x.Ms("DegradationTime"):0.0} s"});
                Card("Windows startup warnings",control:ReportTable(["Time","Application","Added delay"],[32,46,22],delays,"No per-app delays reported."));break;
            case "Crash detective":
                await CrashPage();
                break;
        }
        if(Observations.Error.Length>0)status.Text=Observations.Error;
    }
}

