using System.Windows.Threading;
using PCOptimizer.Helpers;
using System.Windows;
using System.Windows.Controls;
using System.Text.RegularExpressions;
using PCOptimizer.Services;
using static PCOptimizer.Services.WindowsReadings;
namespace PCOptimizer.Views;
internal sealed partial class ToolkitView
{
    internal static string SignalGrade(int n)=>n switch{<0 or >100=>"Unavailable",<60=>"Weak",<75=>"Fair",_=>"Strong"};
    void WirelessReport(string report){
        var fields=new List<string[]>();var channels=new List<string[]>();var notes=new List<string>();
        foreach(var line in report.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)){
            if(line.StartsWith("Nearby access points"))continue;
            var ap=Regex.Match(line,@"^(.*?)\s*Channel (\d+)\s+(\d+) access point\(s\)$");
            if(ap.Success){channels.Add([ap.Groups[1].Value.Trim(),ap.Groups[2].Value,ap.Groups[3].Value]);continue;}
            var pair=line.Split(':',2,StringSplitOptions.TrimEntries);
            if(pair.Length==2)fields.Add(pair);else notes.Add(line);
        }
        string Field(string name)=>fields.FirstOrDefault(x=>x[0].Equals(name,StringComparison.OrdinalIgnoreCase))?[1]??"";
        var stack=new StackPanel();
        int signal=int.TryParse(Field("Signal").TrimEnd('%'),out int n)?n:-1;
        string grade=SignalGrade(signal);
        if(grade!="Unavailable")stack.Children.Add(new ProgressBar{Height=9,Value=signal,Maximum=100,Margin=new Thickness(0,8,0,12)});
        stack.Children.Add(ReportTable(["Wireless link","Current reading"],[42,58],fields,"Check the adapter and Wi-Fi connection."));
        string advice=grade switch{
            "Strong"=>"Good signal here. Run Test connection during a slowdown.",
            "Fair"=>"Test near the router to check the effect of distance and walls.",
            "Weak"=>"Move closer or try 2.4 GHz for range.",
            _=>"Check the connection and location access."};
        Card(grade=="Unavailable"?"Signal unavailable":$"{grade} signal   /   {signal}%   /   {Field("Band")}",advice+" Link rates describe the adapter connection, not internet speed.",stack);
        if(channels.Count>0){
            var same=channels.FirstOrDefault(x=>x[0]==Field("Band")&&x[1]==Field("Channel")&&x[0]!="");
            Card("Nearby access points",(same==null?"":$"{same[2]} on your channel including yours. ")+"Counts do not measure congestion.",
                new Expander{Header="Compare channels",HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Content=ReportTable(["Band","Channel","Access points"],[36,32,32],channels)});
        }
        if(notes.Count>0)Card("Scan notes",string.Join("\n",notes.Distinct()));
    }
    async Task WirelessPower(){
        var plan=(await PerformanceService.GetPowerPlansAsync()).FirstOrDefault(x=>x.IsActive);
        if(plan==null){Card("Wi-Fi power","Active plan unavailable.");return;}
        string[] modes=["Maximum performance","Low power saving","Medium power saving","Maximum power saving"];
        var panel=new StackPanel();
        foreach(bool ac in new[]{true,false}){
            string source=ac?"Plugged in":"On battery";
            var line=new WrapPanel{Margin=new Thickness(0,6,0,6)};
            panel.Children.Add(line);
            line.Children.Add(new TextBlock{Text=source,Width=136,VerticalAlignment=VerticalAlignment.Center});
            if(WifiMode(plan.Id,ac) is not uint prior||prior>3){line.Children.Add(Label("Setting unavailable on this plan."));continue;}
            var mode=new ComboBox{ItemsSource=modes,SelectedIndex=(int)prior,MinWidth=218,Margin=new Thickness(0,0,8,0)};
            line.Children.Add(mode);
            var apply=ButtonFor(line,"Apply",async ()=>{
                if(mode.SelectedIndex<0||mode.SelectedIndex==prior)return;
                var next=(uint)mode.SelectedIndex;
                if(!Ask($"Change Wi-Fi power for {plan.Name} ({source}) from {modes[prior]} to {modes[next]}? Performance settings may increase battery use. This persists until changed."))return;
                await SetWifiMode(plan.Id,ac,prior,next);
                ActivityLog.Add("Wi-Fi power",$"{source}   {modes[prior]} to {modes[next]}");
                await Refresh();
                status.Text="Plan setting verified. Run Test connection again to compare.";
            });
            apply.IsEnabled=false;
            mode.SelectionChanged+=(_,_)=>apply.IsEnabled=mode.SelectedIndex>=0&&mode.SelectedIndex!=prior;
        }
        Card("Wi-Fi power   /   "+plan.Name,"Try maximum performance while plugged in if delays coincide with power saving. Drivers may ignore this preference. It cannot increase router range.",panel);
    }
    async Task BluetoothReport(){
        var controls=new WrapPanel();
        void Link(string name,string uri)=>ButtonFor(controls,name,()=>{
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri){UseShellExecute=true});
            return Task.CompletedTask;
        });
        Link("Bluetooth settings","ms-settings:bluetooth");
        Link("Sound output","ms-settings:sound");
        Card("Bluetooth audio","For intermittent sound, compare another output at the same distance. Check the selected output and disconnect other sources paired to the speaker.",controls);
        await SoundbarCheck();
        try{
            var report=await Maintenance.PS("""
                Get-CimInstance Win32_PnPEntity -Filter "PNPClass='Bluetooth' OR PNPClass='MEDIA'" |
                  Where-Object { $_.Present -and ($_.PNPClass -eq 'Bluetooth' -or $_.PNPDeviceID -like 'BTH*') } |
                  ForEach-Object { @($_.Name,$_.Service,$_.ConfigManagerErrorCode,$_.Status) -join [char]9 }
                """,14000);
            var devices=report.Split('\n').Select(x=>x.TrimEnd('\r').Split('\t')).Where(x=>x.Length==4).ToArray();
            var problems=devices.Any(x=>int.TryParse(x[2],out var code)&&code!=0);
            Card("Devices reported by Windows",problems?"Check flagged devices in Device Manager. Code 22 means disabled. For driver errors, check the laptop manufacturer's Bluetooth driver.":"Present devices can include paired accessories that are currently disconnected.",
                ReportTable(["Device","Driver service","Status"],[51,24,25],devices.Select(x=>new[]{x[0],x[1],x[2] is "0" or ""?x[3]:"Check code "+x[2]}),"No Bluetooth entries returned. Check the radio and airplane mode."));
        }catch{Card("Device list unavailable","Check Bluetooth in Device Manager. Windows could not read device status.");}
        await BluetoothAdapter();
        await BluetoothBatteries();
        await BluetoothHandsFree();
        await BluetoothLog();
        Card("About “more Bluetooth power”","Windows has no setting that raises the Bluetooth radio's transmit power – the driver and firmware fix it. What does help: keep the adapter from being switched off to save power (above), stay within about 10 m with no body or metal in between, use 5 GHz Wi-Fi (2.4 GHz shares the same airwaves), and move USB 3 hubs and drives away from the laptop's left side.");
    }

    // ---------- Bluetooth: adapter, power, batteries, headset mode, log ----------
    static bool SafeInstance(string id)=>Regex.IsMatch(id,@"\A[A-Za-z0-9\\&_#{}.\-]{3,260}\z");
    static string Quote(string id)=>"'"+id.Replace("'","''")+"'";

    /// <summary>The radio itself: driver, service, and the "allow Windows to turn it off" power switch with Undo.</summary>
    async Task BluetoothAdapter()
    {
        string[] info;
        try{
            info=(await Maintenance.PS("""
                $r=Get-PnpDevice -Class Bluetooth -PresentOnly | Where-Object { $_.InstanceId -match '^(USB|PCI|ACPI)\\' } | Select-Object -First 1
                if(-not $r){ return }
                $p=@{}; foreach($k in 'DEVPKEY_Device_DriverVersion','DEVPKEY_Device_DriverDate','DEVPKEY_Device_Manufacturer'){ $p[$k]=(Get-PnpDeviceProperty -InstanceId $r.InstanceId -KeyName $k -ErrorAction SilentlyContinue).Data }
                $w=Get-CimInstance -Namespace root\wmi -ClassName MSPower_DeviceEnable -ErrorAction SilentlyContinue | Where-Object { $_.InstanceName -like ($r.InstanceId+'*') } | Select-Object -First 1
                $s=Get-Service bthserv -ErrorAction SilentlyContinue
                @($r.FriendlyName,$r.InstanceId,$r.Status,$p['DEVPKEY_Device_Manufacturer'],$p['DEVPKEY_Device_DriverVersion'],$(if($p['DEVPKEY_Device_DriverDate']){([datetime]$p['DEVPKEY_Device_DriverDate']).ToString('yyyy-MM-dd')}),$(if($w){[string]$w.Enable}else{''}),$(if($s){''+$s.Status+'/'+$s.StartType}else{'none'})) -join [char]9
                """,20000)).Split('\t');
        }catch(Exception ex){Card("Bluetooth adapter unavailable",ex.Message);return;}
        if(info.Length<8){Card("No Bluetooth adapter found","Check that Bluetooth is on in Settings and that airplane mode is off. If the adapter vanished after sleep, shut down fully and start again.");return;}
        string id=info[1];bool? allowOff=info[6] switch{"True"=>true,"False"=>false,_=>null};
        var rows=new List<string[]>{
            new[]{"Adapter",info[0]},new[]{"Maker",info[3].Length>0?info[3]:"—"},
            new[]{"Driver",(info[4].Length>0?info[4]:"—")+(info[5].Length>0?"   ("+info[5]+")":"")},
            new[]{"Device status",info[2]},
            new[]{"Bluetooth service",info[7]!="none"?info[7].Replace("/","  /  start: "):"not found"},
            new[]{"Windows may switch it off to save power",allowOff switch{true=>"Yes (default)",false=>"No – kept on",_=>"Not offered by this driver"}}};
        var box=new StackPanel();box.Children.Add(ReportTable(["Item","Reading"],[38,62],rows));
        var actions=new WrapPanel{Margin=new Thickness(0,8,0,0)};box.Children.Add(actions);
        if(allowOff!=null&&SafeInstance(id))
            ButtonFor(actions,allowOff==true?"Keep Bluetooth always powered":"Let Windows save power again",async ()=>{
                bool next=allowOff!=true;
                if(!Ask(next?"Let Windows switch the Bluetooth adapter off to save power again (the Windows default)?"
                    :"Stop Windows from switching the Bluetooth adapter off to save power? This often fixes dropouts after idle or sleep, and uses a little more battery. You can undo it here."))return;
                await Maintenance.PS($"$w=Get-CimInstance -Namespace root\\wmi -ClassName MSPower_DeviceEnable | Where-Object {{ $_.InstanceName -like ({Quote(id)}+'*') }} | Select-Object -First 1; if(-not $w){{throw 'Setting not found'}}; Set-CimInstance -InputObject $w -Property @{{Enable=${(next?"true":"false")}}}",20000);
                ActivityLog.Add("Bluetooth",next?"Adapter power saving allowed again":"Adapter kept always powered");
                await Refresh();status.Text="Saved. Reconnect your Bluetooth device and compare.";
            },"\uE945");
        ButtonFor(actions,"Restart Bluetooth service",async ()=>{
            if(!Ask("Restart the Bluetooth Support Service? Connected Bluetooth devices disconnect for a few seconds and then reconnect."))return;
            await Maintenance.PS("Restart-Service bthserv -Force",30000);
            ActivityLog.Add("Bluetooth","Bluetooth service restarted");await Refresh();
        },"\uE72C");
        if(SafeInstance(id))
            ButtonFor(actions,"Reset adapter",async ()=>{
                if(!Ask("Turn the Bluetooth adapter off and on again? All Bluetooth devices disconnect. Use this when Bluetooth is stuck or missing after sleep."))return;
                await Maintenance.PS($"Disable-PnpDevice -InstanceId {Quote(id)} -Confirm:$false; Start-Sleep -Seconds 3; Enable-PnpDevice -InstanceId {Quote(id)} -Confirm:$false",45000);
                ActivityLog.Add("Bluetooth","Adapter reset");await Refresh();
            },"\uE777");
        Card("Bluetooth adapter",allowOff==true?"Windows may switch the adapter off when idle – a common cause of dropouts after a pause. Try “Keep Bluetooth always powered”.":"Driver, service and power state of the radio inside this PC.",box);
    }

    /// <summary>Battery level that paired headphones, mice and controllers report to Windows.</summary>
    async Task BluetoothBatteries()
    {
        try{
            var raw=await Maintenance.PS("""
                Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -match '^(BTHENUM|BTHLE|BTHLEDEVICE|BTHHFENUM)\\' } | ForEach-Object {
                  $b=(Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName '{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2' -ErrorAction SilentlyContinue).Data
                  if($b -ne $null){ $_.FriendlyName+[char]9+$b } }
                """,25000);
            var rows=raw.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Split('\t')).Where(x=>x.Length==2)
                .GroupBy(x=>x[0]).Select(g=>g.First()).Select(x=>new[]{x[0],x[1]+" %"}).ToList();
            Card("Device batteries",rows.Count>0?"As reported to Windows. Some headphones only report while connected.":"",
                ReportTable(["Device","Battery"],[75,25],rows,"No paired device reports its battery to Windows."));
        }catch{}
    }

    /// <summary>Headset ("Hands-Free") mode: turning it off keeps stereo sound but disables the headset's microphone.</summary>
    async Task BluetoothHandsFree()
    {
        string raw;
        try{raw=await Maintenance.PS("Get-PnpDevice | Where-Object { $_.InstanceId -like 'BTHENUM*' -and $_.FriendlyName -match 'Hands-?Free' } | ForEach-Object { $_.FriendlyName+[char]9+$_.InstanceId+[char]9+$(if(''+$_.Problem -match 'DISABLED'){'off'}else{'on'}) }",20000);}
        catch{return;}
        var devices=raw.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Split('\t')).Where(x=>x.Length==3&&SafeInstance(x[1])).ToList();
        if(devices.Count==0)return;
        var list=new StackPanel();
        foreach(var d in devices)
        {
            bool off=d[2]=="off";
            var row=new WrapPanel{Margin=new Thickness(0,2,0,2)};
            row.Children.Add(new TextBlock{Text=d[0]+(off?"   ·   off":"   ·   on"),Width=340,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis});
            string id=d[1],name=d[0];
            ButtonFor(row,off?"Turn headset mode back on":"Turn off headset mode",async ()=>{
                if(!Ask(off?$"Turn headset mode back on for {name}? Its microphone works again in calls; sound drops to call quality while the mic is in use."
                    :$"Turn off headset mode for {name}? Music stays in full stereo quality, but this device's microphone stops working in calls (the laptop's own mic still works). You can turn it back on here."))return;
                await Maintenance.PS((off?"Enable":"Disable")+$"-PnpDevice -InstanceId {Quote(id)} -Confirm:$false",30000);
                ActivityLog.Add("Bluetooth",(off?"Headset mode on   ":"Headset mode off   ")+name);await Refresh();
            },"\uE7F6");
            list.Children.Add(row);
        }
        Card("Headset mode (Hands-Free)","When an app opens the microphone, Windows switches Bluetooth headphones to “Hands-Free”, and sound turns flat and mono. Turning it off keeps stereo quality.",list);
    }

    int bluetoothDays=7;bool bluetoothInfo;
    /// <summary>Bluetooth driver and service events, with a time range, an "include information" switch and CSV export.</summary>
    async Task BluetoothLog()
    {
        var host=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch};
        var range=new ComboBox{ItemsSource=new[]{"Last 24 hours","Last 7 days","Last 30 days"},SelectedIndex=bluetoothDays switch{1=>0,30=>2,_=>1},Width=160,Margin=new Thickness(0,2,8,2)};
        var info=new CheckBox{Content="Include information events (connect, disconnect, pairing)",IsChecked=bluetoothInfo,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,2,8,2)};
        var bar=new WrapPanel();bar.Children.Add(range);bar.Children.Add(info);
        List<string[]> rows=new();
        async Task Load(){
            bluetoothDays=range.SelectedIndex switch{0=>1,2=>30,_=>7};bluetoothInfo=info.IsChecked==true;
            rows=await Task.Run(()=>BluetoothEvents(bluetoothDays,bluetoothInfo));
            host.Content=ReportTable(["Local time","Level","Source and ID","Windows details"],[16,10,20,54],rows,"No Bluetooth events in this period.");
        }
        range.SelectionChanged+=async (_,_)=>await Run(Load);
        info.Click+=async (_,_)=>await Run(Load);
        ButtonFor(bar,"Export CSV",()=>{
            var dialog=new Microsoft.Win32.SaveFileDialog{FileName=$"FusionDeck-bluetooth-{DateTime.Now:yyyyMMdd-HHmm}.csv",Filter="CSV|*.csv",Title="Export Bluetooth log"};
            if(dialog.ShowDialog(Window.GetWindow(this))!=true)return Task.CompletedTask;
            static string C(string v)=>"\""+v.Replace("\"","\"\"").Replace("\r"," ").Replace("\n"," ")+"\"";
            System.IO.File.WriteAllLines(dialog.FileName,new[]{"Time,Level,Source,Details"}.Concat(rows.Select(r=>string.Join(",",r.Select(C)))));
            status.Text="Saved "+dialog.FileName;return Task.CompletedTask;
        },"\uE74E");
        var box=new StackPanel();box.Children.Add(bar);box.Children.Add(host);
        Card("Bluetooth log","Match times to a dropout. Brief audio gaps are often not logged; a matching time alone cannot prove the cause.",box);
        await Load(); // already inside the page's Run, so load directly
    }
    static List<string[]> BluetoothEvents(int days,bool information)
    {
        const string providers="Provider[@Name='BTHUSB' or @Name='BTHMINI' or @Name='BTHPORT' or @Name='BthEnum' or @Name='BthLEEnum' or @Name='Microsoft-Windows-Bluetooth-BthLEEnum' or @Name='Microsoft-Windows-Bluetooth-MTPEnum' or @Name='Microsoft-Windows-BTH-BTHPORT' or @Name='Microsoft-Windows-BTH-BTHUSB']";
        string levels=information?"(Level=1 or Level=2 or Level=3 or Level=4 or Level=0)":"(Level=1 or Level=2 or Level=3)";
        long ms=days*86400000L;
        var result=new List<(DateTime At,string[] Row)>();
        foreach(var log in new[]{"System","Microsoft-Windows-Bluetooth-BthLEPrepairing/Operational","Microsoft-Windows-Bluetooth-MTPEnum/Operational","Microsoft-Windows-Bluetooth-Policy/Operational"})
            try{
                string query=log=="System"?$"*[System[{providers} and {levels} and TimeCreated[timediff(@SystemTime) <= {ms}]]]":$"*[System[{levels} and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
                using var reader=new System.Diagnostics.Eventing.Reader.EventLogReader(new System.Diagnostics.Eventing.Reader.EventLogQuery(log,System.Diagnostics.Eventing.Reader.PathType.LogName,query){ReverseDirection=true});
                for(int i=0;i<300;i++){
                    using var e=reader.ReadEvent();if(e==null)break;
                    string msg="";try{msg=e.FormatDescription()??"";}catch{}
                    string level=e.Level switch{1=>"Critical",2=>"Error",3=>"Warning",_=>"Info"};
                    var at=e.TimeCreated??DateTime.MinValue;
                    result.Add((at,new[]{at.ToString("dd MMM HH:mm:ss"),level,(e.ProviderName??"").Replace("Microsoft-Windows-","")+" "+e.Id,
                        string.IsNullOrWhiteSpace(msg)?"See Event Viewer > "+log:msg.Trim()}));
                }
            }catch{} // a channel missing on this edition of Windows is skipped
        return result.OrderByDescending(x=>x.At).Take(400).Select(x=>x.Row).ToList();
    }

    // ---------- Soundbar / speaker dropout check ----------
    DispatcherTimer? soundbarTimer;
    /// <summary>Quick checklist plus a live test: play music, press "I heard a glitch" when it crackles, and see what lined up.</summary>
    async Task SoundbarCheck()
    {
        var (speakers,band,channel,signal)=await Task.Run(async ()=>{
            var list=await BluetoothAudioCheck.Speakers();
            var w=await BluetoothAudioCheck.Wifi();return (list,w.Band,w.Channel,w.Signal);});
        var bt=speakers.Where(x=>x.Bluetooth&&x.Connected).ToList();
        var checks=new List<string[]>();
        checks.Add(new[]{"Wi-Fi band",band.Length==0?"Not on Wi-Fi":band+(channel is int c?$"  ·  channel {c}":"")+(signal is int sg?$"  ·  {sg}%":""),
            band.StartsWith("2.4")?"⚠ Shares airwaves with Bluetooth – use the router's 5 GHz network if it has one.":"OK"});
        checks.Add(new[]{"Bluetooth speakers connected",bt.Count==0?"None found":string.Join(", ",bt.Select(x=>x.Name)),
            bt.Count==0?(speakers.Any(x=>x.Connected)?"Windows doesn't link any playing device to Bluetooth – pick your soundbar in the list below anyway.":"Connect the soundbar, start the music, then Refresh."):
            bt.Count>1?"⚠ More than one Bluetooth audio device on the radio – disconnect the ones you're not using.":"OK"});
        int errors=0;try{errors=(await Task.Run(()=>BluetoothEvents(1,false))).Count;}catch{}
        checks.Add(new[]{"Bluetooth warnings, last 24 h",errors.ToString(),errors>0?"⚠ See Bluetooth log below for the times.":"OK"});
        checks.Add(new[]{"Power",System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus==System.Windows.Forms.PowerLineStatus.Online?"Plugged in":"On battery",
            System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus==System.Windows.Forms.PowerLineStatus.Online?"OK":"Battery saving can make Bluetooth sleep sooner – compare while plugged in."});
        var box=new StackPanel();
        box.Children.Add(ReportTable(["Check","Now","What it means"],[24,30,46],checks));

        var setup=new WrapPanel{Margin=new Thickness(0,10,0,0)};
        var device=new ComboBox{ItemsSource=speakers,SelectedIndex=speakers.Count>0?0:-1,MinWidth=260,Margin=new Thickness(0,2,8,2),ToolTip="The speaker to watch for disconnects"};
        var length=new ComboBox{ItemsSource=new[]{"2 minutes","5 minutes","10 minutes"},SelectedIndex=1,Width=120,Margin=new Thickness(0,2,8,2)};
        setup.Children.Add(device);setup.Children.Add(length);
        var start=new Button{Content="Start check",Margin=new Thickness(0,3,6,3)};Icon.SetGlyph(start,"\uE768");start.SetResourceReference(StyleProperty,"Primary");
        var glitch=new Button{Content="I heard a glitch",Margin=new Thickness(0,3,6,3),FontWeight=FontWeights.SemiBold};Icon.SetGlyph(glitch,"\uE7BA");
        var export=new Button{Content="Export CSV",Margin=new Thickness(0,3,6,3)};Icon.SetGlyph(export,"\uE74E");
        setup.Children.Add(start);setup.Children.Add(glitch);setup.Children.Add(export);
        box.Children.Add(setup);
        var live=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0),FontSize=13};
        var results=new StackPanel{Margin=new Thickness(0,8,0,0)};
        box.Children.Add(live);box.Children.Add(results);

        void ShowResults()
        {
            results.Children.Clear();
            if(BluetoothAudioCheck.Samples().Length==0)return;
            results.Children.Add(new TextBlock{Text="What lined up",FontWeight=FontWeights.SemiBold,FontSize=15,Margin=new Thickness(0,6,0,4)});
            var verdict=BluetoothAudioCheck.Verdict();
            for(int i=0;i<verdict.Count;i++){var (warn,text)=verdict[i];
                var line=Label((warn?"⚠  ":"•  ")+text,warn?"WarnBrush":"TextBrush");if(i==0)line.FontWeight=FontWeights.SemiBold;results.Children.Add(line);}
            var marks=BluetoothAudioCheck.Marks();
            if(marks.Length>0)
                results.Children.Add(ReportTable(["Glitch at","CPU","Driver load","Network","Speaker","What was going on"],[13,9,11,12,14,41],
                    marks.Select(m=>m.Window.Length==0?new[]{m.At.ToString("T"),"—","—","—","—","—"}:new[]{m.At.ToString("T"),$"{m.Window.Max(x=>x.Cpu):0} %",$"{m.Window.Max(x=>x.Dpc+x.Irq):0.#} %",
                        $"{m.Window.Max(x=>x.NetMBps):0.0} MB/s",m.Window.Any(x=>x.Connected==false)?"disconnected":m.Window.Any(x=>x.Connected==true)?"connected":"not watched",
                        BluetoothAudioCheck.Describe(BluetoothAudioCheck.CauseAt(m))})));
        }
        void Update()
        {
            bool running=BluetoothAudioCheck.Running;
            start.Content=running?"Stop":"Start check";glitch.IsEnabled=running;
            export.IsEnabled=!running&&BluetoothAudioCheck.Samples().Length>0;
            device.IsEnabled=length.IsEnabled=!running;
            var last=BluetoothAudioCheck.Samples().LastOrDefault();
            if(running&&last!=null)
            {
                var left=BluetoothAudioCheck.Ends-DateTime.Now;
                live.Text=$"Listening…  {Math.Max(0,(int)left.TotalMinutes)}:{Math.Max(0,left.Seconds):00} left   ·   CPU {last.Cpu:0}%   ·   driver load {last.Dpc+last.Irq:0.#}%   ·   network {last.NetMBps:0.0} MB/s"+
                    (last.Connected switch{true=>"   ·   speaker connected",false=>"   ·   ⚠ speaker disconnected",_=>""})+$"   ·   {BluetoothAudioCheck.Marks().Length} glitch(es) marked";
            }
            else live.Text=BluetoothAudioCheck.Samples().Length>0?$"Last check: {BluetoothAudioCheck.Started:T}, {BluetoothAudioCheck.Samples().Length} seconds recorded.":
                "Play music on the soundbar, press Start check, then press “I heard a glitch” every time it crackles or cuts out. Nothing is changed – it only watches.";
        }
        start.Click+=(_,_)=>{
            if(BluetoothAudioCheck.Running){BluetoothAudioCheck.Stop();}
            else BluetoothAudioCheck.Start((device.SelectedItem as BluetoothAudioCheck.Speaker)?.Id??"",TimeSpan.FromMinutes(length.SelectedIndex switch{0=>2,2=>10,_=>5}));
            results.Children.Clear();Update();
        };
        glitch.Click+=(_,_)=>{BluetoothAudioCheck.MarkGlitch();Update();};
        export.Click+=(_,_)=>{
            var dialog=new Microsoft.Win32.SaveFileDialog{FileName=$"FusionDeck-soundbar-{DateTime.Now:yyyyMMdd-HHmm}.csv",Filter="CSV|*.csv",Title="Export soundbar check"};
            if(dialog.ShowDialog(Window.GetWindow(this))==true){System.IO.File.WriteAllLines(dialog.FileName,BluetoothAudioCheck.Csv());status.Text="Saved "+dialog.FileName;}
        };
        soundbarTimer?.Stop();
        bool wasRunning=BluetoothAudioCheck.Running;
        soundbarTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        soundbarTimer.Tick+=(_,_)=>{
            bool now=BluetoothAudioCheck.Running;
            Update();
            if(wasRunning&&!now){_=Task.Run(BluetoothAudioCheck.LoadEvents).ContinueWith(_=>Dispatcher.Invoke(ShowResults));}   // finished on its own or stopped
            wasRunning=now;
        };
        box.Unloaded+=(_,_)=>soundbarTimer?.Stop();
        box.Loaded+=(_,_)=>soundbarTimer?.Start();
        soundbarTimer.Start();
        Update();if(!BluetoothAudioCheck.Running)ShowResults();
        Card("Soundbar & speaker dropout check","Windows can't hear crackles itself, so you mark them – FusionDeck records Wi-Fi traffic, CPU, driver load and the speaker's connection every second and shows which one lines up.",box);
    }
}
