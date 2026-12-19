using Frame=PCOptimizer.Services.Observations.Frame;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Controls;
using PCOptimizer.Services;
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
        41 or 6008=>(count>1?"High priority":"Review","Unexpected shutdown","Check the charger and temperatures. Compare nearby stop errors. This record alone cannot identify the cause. Back up important files if it repeats."),
        1001=>("High priority","Windows stop error","Save your work and check the stop code below. Review recent driver changes. Seek service if crashes continue."),
        1002=>(count>1?"Review":"Monitor","App stopped responding",count>1?"Repeated hang records. Restart and update the affected app. Check memory use if several apps froze together.":"Reopen the app. If it happens again, check for updates. One hang alone does not indicate a hardware fault."),
        _=>(count>1?"Review":"Monitor","App closed unexpectedly","Check the app version and failing module below. Update the app and record what you were doing if this recurs.")
    };
    static Expander Details(string title,string content)=>new(){Header=title,Content=Label(content),IsExpanded=S.AdvancedView};
    async Task AccessReport()
    {
        body.Children.Clear();
        var rows=await Task.Run(Access);
        status.Text="Last check   "+DateTime.Now.ToShortTimeString();
        var active=rows.Where(x=>x.Stop==null).ToList();
        Card("Possibly active now",control:ReportTable(["Application","Since"],[60,40],active.Select(x=>new[]{x.App,x.Start.ToString("g")}),"No active access reported."));
        Card("Latest recorded use per app",control:ReportTable(["Application","Start","End"],[42,29,29],rows.Where(x=>x.Stop!=null).Take(60).Select(x=>new[]{x.App,$"{x.Start:g}",$"{x.Stop:g}"})));
        Card("Local alert history",string.Join("\n",Reports.Read("AccessEvents").Take(60)));
    }
    async Task PingTest()
    {
        var gateway=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211&&n.OperationalStatus==OperationalStatus.Up)?
            .GetIPProperties().GatewayAddresses.FirstOrDefault(x=>x.Address.AddressFamily==AddressFamily.InterNetwork)?.Address;
        if(gateway==null){status.Text="No connected Wi-Fi IPv4 gateway.";return;}
        if(!Ask("Send ten diagnostic pings to your Wi-Fi gateway and Cloudflare DNS (1.1.1.1)? This sends no files or browsing history."))return;
        async Task<(string text,int replies)> Probe(string target)
        {
            using var ping=new Ping();
            var times=new List<long>();
            for(int i=0;i<10;i++)
            {
                try{var reply=await ping.SendPingAsync(target,950);if(reply.Status==IPStatus.Success)times.Add(reply.RoundtripTime);}catch{}
                await Task.Delay(220);
            }
            return (times.Count==0?"No replies. ICMP may be blocked.":$"{times.Average():0.#} ms average   /   {times.Max()} ms peak   /   {(10-times.Count)*10}% unanswered",times.Count);
        }
        var results=await Task.WhenAll(Probe(gateway.ToString()),Probe("1.1.1.1"));
        Card("Router   /   "+gateway,results[0].text);
        Card("Internet   /   1.1.1.1",results[1].text);
        Card("What to try",results[0].replies is >0 and <10?"Test nearer the router and compare with Ethernet.":results[0].replies==10&&results[1].replies is >0 and <10?"Router replies were consistent. Check the upstream connection or VPN.":"Some routers and services limit ping replies. Repeat during the slowdown.");
        scroll.ScrollToBottom();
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
                Card("Overnight battery change   /   22:00 to 08:00",Overnight(Load<Frame>("PcTimeline"),DateTime.Now));
                var wake=await Task.Run(Wake);
                var wakeEvents=wake.Split("\n\n").TakeWhile(x=>!x.StartsWith("Last wake")).Where(x=>x.Contains("   /   ")).ToArray();
                Card("Wake sources",wakeEvents.Length==0?"No recent wake source available.":wakeEvents.All(x=>x.Contains("Wake source unknown"))?$"Windows recorded {wakeEvents.Length} wake events without identifying a cause.":"Latest event    "+wakeEvents[0],Details("Wake history, sleep blockers and timers",wake));break;
            case "Charger detective":
                var b=await Task.Run(BatteryHealth.Read);
                Card(b.OnAc?"AC connected":"Battery power",!b.Present?"No battery detected.":
                    $"Charge {b.ChargeRateMW/1000d:0.0} W   /   discharge {b.DischargeRateMW/1000d:0.0} W"+
                    (b.OnAc&&b.DischargeRateMW>1000?"\nDischarging on AC. Check the adapter rating and connector. Some gaming laptops supplement adapter power from the battery.":""));
                var points=Load<Frame>("PcTimeline");
                var changes=points.Zip(points.Skip(1)).Where(x=>x.First.Ac!=x.Second.Ac||x.First.Ac&&x.Second.Ac&&x.First.Charge-x.Second.Charge>=1&&x.Second.At-x.First.At<TimeSpan.FromMinutes(3));
                Card("Observed changes",control:ReportTable(["Time","Event"],[34,66],changes.TakeLast(25).Reverse().Select(x=>new[]{$"{x.Second.At:g}",x.First.Ac==x.Second.Ac?"Charge fell while plugged in":x.Second.Ac?"AC connected":"AC disconnected"})));
                Card("Windows power events",string.Join("\n",Reports.Read("Supply").Take(30)));break;
            case "Battery wear":
                var battery=await Task.Run(BatteryHealth.Read);
                Card(battery.WearPercent is double wear?$"{wear:0.0}% wear":"Wear unavailable",
                    battery.Present?$"Design {battery.DesignMWh/1000d:0.0} Wh   /   full now {battery.FullMWh/1000d:0.0} Wh\n{battery.Summary}":battery.Summary);
                var months=Load<Reports.Point>("MonthlyCapacity").Concat(Reports.History()).Where(x=>x.Capacity>0)
                    .GroupBy(x=>x.At.ToString("yyyy-MM")).OrderBy(x=>x.Key).TakeLast(24).Select(x=>x.MaxBy(p=>p.At)!).ToArray();
                Chart("Monthly capacity",months.Select(x=>(x.At.ToString("MMM yyyy"),x.Capacity/1000d)),"Wh");
                Card("Monthly readings",control:ReportTable(["Month","Capacity","Design capacity %"],[34,33,33],months.Reverse().Select(x=>new[]{$"{x.At:MMM yyyy}",$"{x.Capacity/1000d:0.00} Wh",$"{x.Health:0.#}%"})));break;
            case "Cooling health":
                var read=await Task.Run(()=> (AsusAcpi.Instance?.CpuTempC(),AsusAcpi.Instance?.FanRpm(AsusAcpi.CpuFan)));
                Card("Current sensors",read.Item1==null||read.Item2==null?"Compatible CPU temperature and fan RPM unavailable.":$"{read.Item1} \u00b0C    /    {read.Item2} RPM");
                Card("Matched weekly readings",Cooling(Load<Week>("CoolingWeeks")));break;
            case "SSD health":
                var storage=await Maintenance.Storage();
                StorageCards(storage);break;
            case "USB monitor":
                var devices=await Task.Run(Usb);
                var groups=devices.GroupBy(x=>(x.Name,x.Status)).OrderBy(x=>x.Key.Name);
                var list=Devices(groups.Select(g=>(g.Key.Name,g.Count(),g.Key.Status)));
                Card($"{devices.Count} connected devices","Grouped by name and status",list);
                var history=Reports.Read("UsbEvents").Take(40).ToArray();
                if(history.Length>0)Card("Connection history",control:Details("Show recent changes",string.Join("\n",history)));
                else Card("Connection history","No changes recorded yet.");break;
            case "Performance timeline":
                var data=Load<Frame>("PcTimeline");
                body.Children.Add(liveCharts);DrawTimeline();
                Card("Saved history","One-minute samples · stored locally when device history is enabled.");
                string Stamp(Frame f)=>f.At.ToString("MMM d HH:mm");
                Chart("CPU",data.Select(x=>(Stamp(x),x.Cpu)),"%");
                Chart("Memory",data.Select(x=>(Stamp(x),(double)x.Ram)),"%");
                Chart("Temperature",data.Where(x=>x.Temp!=null).Select(x=>(Stamp(x),x.Temp!.Value)),"\u00b0C");
                Chart("Network traffic",data.Where(x=>x.Mbps!=null).Select(x=>(Stamp(x),x.Mbps!.Value)),"Mbps");
                Card("Recent samples",control:ReportTable(["Time","CPU","RAM","Temp","Network"],[26,15,15,19,25],data.TakeLast(30).Reverse().Select(x=>new[]{Stamp(x),$"{x.Cpu:0}%",$"{x.Ram}%",x.Temp.HasValue?$"{x.Temp:0.#} °C":"—",x.Mbps.HasValue?$"{x.Mbps:0.##} Mbps":"—"})));break;
            case "Boot tracker":
                var events=await Task.Run(Boots);
                var boots=events.Where(x=>x.Id==100&&x.Ms("BootTime")>0).Take(30).Reverse().ToArray();
                Chart("Startup duration",boots.Select(x=>(x.At.ToString("g"),x.Ms("BootTime"))),"s");
                Card("Recent startups",control:ReportTable(["Time","Duration"],[60,40],boots.Reverse().Select(x=>new[]{$"{x.At:g}",$"{x.Ms("BootTime"):0.0} s"})));
                var delays=events.Where(x=>x.Id==101).Take(35).Select(x=>new[]{$"{x.At:g}",x.Get("Name"),$"{x.Ms("DegradationTime"):0.0} s"});
                Card("Windows startup warnings",control:ReportTable(["Time","Application","Added delay"],[32,46,22],delays,"No per-app delays reported."));break;
            case "Crash detective":
                var eventsFound=await Task.Run(Incidents);
                if(eventsFound.Length==0)Card("No recent incidents","No matching events in the Windows logs checked.");
                foreach(var group in eventsFound.GroupBy(x=>(x.Id,x.Source,App:IncidentName(x)))){
                    var latest=group.First();
                    var (level,headline,action)=Advice(latest.Id,group.Count());
                    var badge=Label(level,level=="High priority"?"BadBrush":level=="Review"?"WarnBrush":"AccentLightBrush");
                    badge.FontWeight=System.Windows.FontWeights.Bold;
                    var panel=new StackPanel();
                    panel.Children.Add(badge);
                    panel.Children.Add(Label(action));
                    panel.Children.Add(Details($"Windows records  ·  {latest.Source}  ·  Event {latest.Id}",string.Join("\n\n",group.Select(x=>$"{x.At:g}\n{x.Message[..Math.Min(900,x.Message.Length)]}"))));
                    Card($"{headline}  ·  {group.Key.App}",$"{latest.At:g}    ·    {group.Count()} recent records",panel);
                }
                break;
        }
        if(Observations.Error.Length>0)status.Text=Observations.Error;
    }
}

