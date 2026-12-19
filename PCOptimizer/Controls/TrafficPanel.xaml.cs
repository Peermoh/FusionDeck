using System.IO;
using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;
namespace PCOptimizer.Controls;
public partial class TrafficPanel:UserControl
{
    CancellationTokenSource? monitor,download;
    int limit=1024;
    public TrafficPanel(){
        InitializeComponent();
        Loaded+=(_,_)=>{_=ListUploads();RefreshLimits();RefreshRows();ticker.Start();};
        Unloaded+=(_,_)=>ticker.Stop();
        ticker.Tick+=(_,_)=>RefreshRows();
        try{history=System.Text.Json.JsonSerializer.Deserialize<List<Sample>>(File.ReadAllText(historyPath))??[];}catch{}
        UpdateChoices();
        Unloaded+=(_,_)=>{monitor?.Cancel();download?.Cancel();};
    }
    async void Monitor(object s,RoutedEventArgs e){
        if(monitor!=null){monitor.Cancel();return;}
        using var source=monitor=new CancellationTokenSource();
        Watch.Content="Stop monitor";
        Note.Text="Sampling connections...";
        using var traffic=new AppTraffic();
        try{
            while(true){
                var rows=await Task.Run(traffic.Sample,source.Token);
                source.Token.ThrowIfCancellationRequested();
                Bars.Children.Clear();
                history.Add(new(DateTime.Now,Snapshot(rows.OrderByDescending(x=>Compare.SelectedItems.Contains(x.Name)),HistoryApp.SelectedItem as string)));
                if(history.Count>1200)history.RemoveRange(0,history.Count-1200);
                liveRows=rows;
                UpdateChoices();
                ShowRates();
                await Task.Delay(1500,source.Token);
            }
        }catch(OperationCanceledException){Note.Text="Stopped";}catch(Exception ex){Note.Text=ex.Message;}
        finally{Save();liveRows=[];Bars.Children.Clear();monitor=null;Watch.Content="Start monitor";}
    }
    List<AppTraffic.Rate> liveRows=[];
    internal static AppTraffic.Rate[] Snapshot(IEnumerable<AppTraffic.Rate> rows,string? selected)=>
        rows.OrderByDescending(row=>row.Name==selected).Take(64).ToArray();
    internal static AppTraffic.Rate[] VisibleRates(IEnumerable<AppTraffic.Rate> rows,string? selected,bool top)=>
        top?rows.Where(r=>r.Down+r.Up>=0.05).OrderByDescending(r=>r.Down+r.Up).Take(8).ToArray():
        rows.Where(r=>r.Name==selected).ToArray();
    void ScopeChanged(object sender,SelectionChangedEventArgs e){
        if(Compare!=null)Compare.Visibility=Scope.SelectedIndex==2?Visibility.Visible:Visibility.Collapsed;
        ShowRates();
    }
    void ShowRates(){
        if(Bars==null||monitor==null)return;
        Bars.Children.Clear();
        bool top=Scope.SelectedIndex==1;
        bool multi=Scope.SelectedIndex==2;
        var rows=multi?liveRows.Where(x=>Compare.SelectedItems.Contains(x.Name)).OrderByDescending(x=>x.Down+x.Up).ToArray():VisibleRates(liveRows,HistoryApp.SelectedItem as string,top);
        Note.Text=multi?$"Select processes above. {rows.Length} of {Compare.SelectedItems.Count} selected IDs have live samples. Graph follows the single process above.":top?(rows.Length==0?"Waiting for active TCP traffic.":"All apps ranked by current transfer rate. The graph stays on the selected process."):
            rows.Length==0?"No current TCP sample for this process. Choose another process to view its live speed.":"The graph and live speed show the same process. Apps can use several process IDs.";
        var max=rows.Select(r=>r.Down+r.Up).Append(1).Max();
        foreach(var r in rows){
            Bars.Children.Add(new TextBlock{Style=(Style)FindResource("Sub"),Text=$"{r.Name}     Down {r.Down:N1}     Up {r.Up:N1} KiB/s"});
            Bars.Children.Add(new ProgressBar{Maximum=max,Value=r.Down+r.Up,Height=6,Margin=new Thickness(0,2,0,6)});
        }
    }
    internal record Sample(DateTime At,AppTraffic.Rate[] Rows){
        [System.Text.Json.Serialization.JsonIgnore] public string Stamp=>$"{At:yyyy-MM-dd HH:mm:ss}    ·    {Rows.Length} processes";
    }
    void Inspect(object sender,SelectionChangedEventArgs e){
        if(AtTime==null)return;
        AtTime.Text=Moment.SelectedItem is Sample m?string.Join("\n",m.Rows.OrderByDescending(x=>x.Down+x.Up).Select(x=>$"{x.Name}     ↓ {x.Down:N1}     ↑ {x.Up:N1} KiB/s").DefaultIfEmpty("No TCP activity recorded.")):"Select a recorded sample.";
    }
    void CompareChanged(object sender,SelectionChangedEventArgs e)=>ShowRates();
    List<Sample> history=[];
    readonly string historyPath=Path.Combine(AppSettings.Folder,"Traffic.json");
    void Save(){
        try{
            Directory.CreateDirectory(AppSettings.Folder);
            File.WriteAllText(historyPath+".tmp",System.Text.Json.JsonSerializer.Serialize(history));
            File.Move(historyPath+".tmp",historyPath,true);
        }catch(Exception ex){Note.Text=ex.Message;}
    }
    void ClearHistory(object s,RoutedEventArgs e){if(!Confirm("Clear saved traffic history for all processes?"))return;history.Clear();Save();UpdateChoices();ShowRates();}
    void UpdateChoices(){
        var choices=liveRows.Concat(history.AsEnumerable().Reverse().SelectMany(h=>h.Rows)).Select(r=>r.Name).Distinct().ToArray();
        if(history.Count==0){Moment.Items.Clear();AtTime.Text="No recorded samples.";}
        else if(Moment.Items.Count==0){foreach(var sample in history.AsEnumerable().Reverse())Moment.Items.Add(sample);Moment.SelectedIndex=0;}
        else if(!ReferenceEquals(Moment.Items[0],history[^1])){
            Moment.Items.Insert(0,history[^1]);
            while(Moment.Items.Count>history.Count)Moment.Items.RemoveAt(Moment.Items.Count-1);
        }
        var old=HistoryApp.SelectedItem as string;
        if(HistoryApp.ItemsSource is not string[] prev||!choices.Order().SequenceEqual(prev.Order())){
            var selected=Compare.SelectedItems.Cast<string>().ToArray();
            Compare.ItemsSource=choices.Order().ToArray();
            foreach(var id in selected.Intersect(choices))Compare.SelectedItems.Add(id);
            HistoryApp.ItemsSource=choices;
            HistoryApp.SelectedItem=choices.Contains(old)?old:choices.FirstOrDefault();
        }
        Draw();
    }
    void Graph(object s,SelectionChangedEventArgs e){Draw();ShowRates();}
    void Draw(){
        if(HistoryPlot==null)return;
        string? who=HistoryApp.SelectedItem as string;
        var values=history.Select(h=>h.Rows.FirstOrDefault(r=>r.Name==who)).ToArray();
        HistoryPlot.Update(values.Select(r=>r?.Down),values.Select(r=>r?.Up));
        HistoryStatus.Text=history.Count>0&&values.All(v=>v==null)?"No saved samples for this process yet.":history.Count==0?"Start monitoring to save up to 1,200 samples locally. Leaving Network stops monitoring.":
            $"{history[0].At:g} to {history[^1].At:T}   /   Peak down {values.Max(r=>r?.Down):N1}   Up {values.Max(r=>r?.Up):N1} KiB/s   /   Gaps indicate missing samples.";
    }
    static readonly SemaphoreSlim UploadGate=new(1,1);
    const string Policies="Get-NetQosPolicy -PolicyStore ActiveStore | Where-Object Name -like 'PCOptimizer-Upload-*'";
    static Task<Helpers.CommandResult> PowerShell(string script,int timeout){
        var encoded=Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(
            "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; "+script));
        return Task.Run(()=>Helpers.ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
            "-NoProfile -NonInteractive -EncodedCommand "+encoded,timeout));
    }
    static async Task<bool> CleanPolicies(){
        var watch=Stopwatch.StartNew();
        if(!await UploadGate.WaitAsync(4500).ConfigureAwait(false))return false;
        try{
            int remaining=4800-(int)watch.ElapsedMilliseconds;
            if(remaining<=0)return false;
            var result=await PowerShell(Policies+" | Remove-NetQosPolicy -PolicyStore ActiveStore -Confirm:$false; if("+Policies+"){throw 'Rules remain'}",remaining).ConfigureAwait(false);
            return result.ExitCode==0;
        }finally{UploadGate.Release();}
    }
    internal static async Task<bool> RemoveUploadCaps(){
        try{
            if(await CleanPolicies().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false))return true;
        }catch(Exception){ /* Report failure without blocking shutdown on the dispatcher. */ }
        _ = Application.Current?.Dispatcher.InvokeAsync(()=>ActivityLog.Add("App bandwidth","Could not verify removal of upload limits. Check App bandwidth or restart Windows."));
        return false;
    }
    sealed record UploadRow(string Name,string AppPathNameMatchCondition,long ThrottleRateAction);
    int refreshId;
    async Task ListUploads(){
        int id=++refreshId;
        ActiveUploads.Children.Clear();
        ActiveUploads.Children.Add(new TextBlock{Text="Checking Windows policies ..."});
        try{
            await UploadGate.WaitAsync();
            // Wait for primary startup cleanup, but a read must never delay exit cleanup.
            UploadGate.Release();
            var result=await PowerShell("$items=@("+Policies+" | Select-Object Name,AppPathNameMatchCondition,ThrottleRateAction); ConvertTo-Json -InputObject $items -Compress",5000);
            if(result.ExitCode!=0)throw new IOException();
            var rows=System.Text.Json.JsonSerializer.Deserialize<UploadRow[]>(result.Output.Trim().TrimStart('\uFEFF'))??[];
            if(id!=refreshId)return;
            ActiveUploads.Children.Clear();
            if(rows.Length==0)ActiveUploads.Children.Add(new TextBlock{Text="No active upload limits."});
            foreach(var row in rows){
                var panel=new DockPanel{Margin=new Thickness(0,3,0,3)};
                var remove=new Button{Content="Remove",Tag=row};
                remove.Click+=Upload;
                DockPanel.SetDock(remove,Dock.Right);
                panel.Children.Add(remove);
                panel.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,Text=$"{row.AppPathNameMatchCondition}   /   {row.ThrottleRateAction/1000000d:N2} Mbps"});
                ActiveUploads.Children.Add(panel);
            }
        }catch{
            if(id!=refreshId)return;
            ActiveUploads.Children.Clear();
            ActiveUploads.Children.Add(new TextBlock{Text="Could not read Windows upload limits."});
        }
    }
    string? uploadFile;
    void PickUpload(object sender,RoutedEventArgs e){
        var d=new Microsoft.Win32.OpenFileDialog{Filter="Applications|*.exe",CheckFileExists=true};
        if(d.ShowDialog()==true){uploadFile=d.FileName;UploadInfo.Text=uploadFile;Cap.IsEnabled=Uncap.IsEnabled=true;}
    }
    internal static string UploadScript(string path,int speed,bool remove){
        if(!Path.IsPathFullyQualified(path)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||speed is <1 or >10000)throw new ArgumentException("Invalid app or speed.");
        string key="PCOptimizer-Upload-"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..24];
        string script="$ErrorActionPreference='Stop'; $name='"+key+"'; $rule=Get-NetQosPolicy -PolicyStore ActiveStore | Where-Object Name -eq $name; ";
        if(remove)return script+"if($rule){Remove-NetQosPolicy -Name $name -PolicyStore ActiveStore -Confirm:$false; 'Limit removed.'}else{'No matching limit.'}";
        return script+"$rate="+(speed*1000000L)+"; if($rule){Set-NetQosPolicy -Name $name -PolicyStore ActiveStore -ThrottleRateActionBitsPerSecond $rate -Confirm:$false | Out-Null}else{New-NetQosPolicy -Name $name -PolicyStore ActiveStore -AppPathNameMatchCondition ([Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('"+Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(path))+"'))) -ThrottleRateActionBitsPerSecond $rate -NetworkProfile All -Confirm:$false | Out-Null}; if(!(Get-NetQosPolicy -Name $name -PolicyStore ActiveStore)){throw 'Policy unavailable'}; 'Windows accepted the upload limit of "+speed+" Mbps.'";
    }
    async void Upload(object sender,RoutedEventArgs e){
        var row=(sender as Button)?.Tag as UploadRow;
        if((row?.AppPathNameMatchCondition??uploadFile) is not {} file)return;
        bool remove=sender==Uncap||row!=null;
        int speed=1;
        if(!remove&&(!int.TryParse(UploadSpeed.Text,out speed)||speed is <1 or >10000)){UploadInfo.Text="Enter 1 to 10000 Mbps.";return;}
        var question=remove?$"Remove the upload limit for {file}?":$"Limit uploads for {file} to {speed} Mbps? FusionDeck removes this temporary policy on exit or at the next launch after a crash.";
        if(!Confirm(question))return;
        ActiveUploads.IsEnabled=Cap.IsEnabled=Uncap.IsEnabled=PickButton.IsEnabled=false;
        try{
            string script;
            if(row==null)script=UploadScript(file,speed,remove);
            else{
                if(!System.Text.RegularExpressions.Regex.IsMatch(row.Name,@"\APCOptimizer-Upload-[a-zA-Z0-9_-]+\z"))
                    throw new IOException("Unexpected upload policy name.");
                script="Remove-NetQosPolicy -PolicyStore ActiveStore -Name '"+row.Name+"' -Confirm:$false; 'Limit removed.'";
            }
            UploadInfo.Text="Checking Windows policy ...";
            await UploadGate.WaitAsync();
            try{
                var result=await PowerShell(script,4000);
                UploadInfo.Text=file+"   /   "+(result.ExitCode==0?result.Output.Trim():"Windows could not change this rule. Check administrator rights and NetQos support.");
            }finally{UploadGate.Release();}
        }catch(Exception ex){UploadInfo.Text=ex.Message;}
        finally{
            ActiveUploads.IsEnabled=PickButton.IsEnabled=true;
            Cap.IsEnabled=Uncap.IsEnabled=uploadFile!=null;
            await ListUploads();
        }
    }
    bool Confirm(string question)=>SkinDialog.Show(Window.GetWindow(this),question,"App bandwidth",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    static readonly List<Network.DownloadLimit> rules=[];
    static bool installing;
    readonly System.Windows.Threading.DispatcherTimer ticker=new(){Interval=TimeSpan.FromSeconds(1)};
    string? executable,focus;
    void RefreshLimits(){
        bool ready=Network.Driver.Ready;
        Limits.IsEnabled=ready;
        SetupDriver.Visibility=ready?Visibility.Collapsed:Visibility.Visible;
        SetupDriver.IsEnabled=!installing;
        DriverState.Text=ready?"Verified components ready. Driver starts with the first matched connection.":"Requires the free WinDivert driver.";
    }
    async void InstallDriver(object sender,RoutedEventArgs e){
        if(installing)return;
        if(SkinDialog.Show(Window.GetWindow(this),"Download WinDivert 2.2.2 from its official GitHub release and install the verified components in Program Files? The signed network driver loads on first use. Its companion DLL is unsigned. Both files are checked by SHA-256. Network filtering may conflict with VPNs or anti-cheat software. No Windows security settings will be changed.","Set up download control",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        installing=true;SetupDriver.IsEnabled=false;DriverState.Text="Downloading and verifying ...";
        try{await Network.Driver.Install(CancellationToken.None);}
        catch(Exception ex){Chosen.Text="Setup failed. "+ex.Message;}
        finally{installing=false;RefreshLimits();}
    }
    static string? Pick(){
        var d=new Microsoft.Win32.OpenFileDialog{Filter="Applications|*.exe",CheckFileExists=true};
        return d.ShowDialog()==true?d.FileName:null;
    }
    void Selection(){
        Chosen.Text=(executable??"Choose a background app")+"   /   "+(focus==null?"Always while enabled":"Only while running "+focus);
        Commit.IsEnabled=executable!=null;
    }
    void Choose(object sender,RoutedEventArgs e){executable=Pick()??executable;Selection();}
    void PickFocus(object sender,RoutedEventArgs e){focus=Pick()??focus;Selection();}
    void ClearFocus(object sender,RoutedEventArgs e){focus=null;Selection();}
    void ApplyRule(object sender,RoutedEventArgs e){
        if(executable==null)return;
        if(!int.TryParse(Mbps.Text,out var speed)||speed is <1 or >1000){Chosen.Text="Enter 1 to 1000 Mbps.";return;}
        if(string.Equals(executable,focus,StringComparison.OrdinalIgnoreCase)){Chosen.Text="Select two different apps.";return;}
        if(rules.Any(r=>string.Equals(executable,r.FileName,StringComparison.OrdinalIgnoreCase))){Chosen.Text="Stop the existing limit for this app first.";return;}
        bool udp=UseUdp.IsChecked==true;
        if(!Confirm($"Limit {(udp?"TCP and UDP including QUIC":"TCP")} downloads for {executable} to {speed} Mbps {(focus==null?"":"while "+focus+" runs ")}until stopped or FusionDeck exits?"))return;
        try{rules.Add(new(executable,speed,focus,udp));RefreshRows();Selection();}
        catch(Exception ex){Chosen.Text=ex.Message;}
    }
    void RefreshRows(){
        if(ActiveRules.Children.Count!=rules.Count||ActiveRules.Children.Cast<DockPanel>().Where((p,i)=>p.Tag!=rules[i]).Any()){
            ActiveRules.Children.Clear();
            foreach(var rule in rules){
                var row=new DockPanel{Tag=rule,Margin=new Thickness(0,3,0,3)};
                var stop=new Button{Content="Stop"};
                stop.Click+=async (_,_)=>{
                    if(!Confirm($"Stop the download limit for {rule.FileName}?"))return;
                    stop.IsEnabled=false;rule.Stop();
                    try{await rule.Completion;}catch(Exception ex){Chosen.Text=ex.Message;}
                    rules.Remove(rule);RefreshRows();
                };
                DockPanel.SetDock(stop,Dock.Right);row.Children.Add(stop);
                row.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,ToolTip=rule.FileName});
                ActiveRules.Children.Add(row);
            }
        }
        foreach(DockPanel row in ActiveRules.Children){
            var r=(Network.DownloadLimit)row.Tag;
            var status=r.Completion.Exception?.GetBaseException().Message;
            ((TextBlock)row.Children[1]).Text=Path.GetFileName(r.FileName)+"   /   "+r.Mbps+" Mbps"+(r.IncludeUdp?" TCP + UDP":" TCP")+(r.Focus==null?"":" while "+Path.GetFileName(r.Focus)+" runs")+"\n"+(status!=null?"Limit stopped. "+status:r.Status);
        }
    }
    internal static async Task<bool> StopLimits(){
        var stopping=rules.ToArray();
        foreach(var rule in stopping)rule.Stop();
        try{await Task.WhenAll(stopping.Select(r=>r.Completion)).WaitAsync(TimeSpan.FromSeconds(3));}
        catch(Exception ex){ActivityLog.Add("App bandwidth","Download shutdown: "+ex.Message);}
        foreach(var rule in stopping)if(rule.Completion.IsCompleted)rules.Remove(rule);
        return stopping.All(r=>r.Completion.IsCompleted);
    }
    void SetLimit(object s,TextChangedEventArgs e){
        if(int.TryParse(((TextBox)s).Text,out int n)&&n>=0)limit=n;
        else if(Progress!=null)Progress.Text="Enter a nonnegative whole number. Last valid limit remains active.";
    }
    void Abort(object s,RoutedEventArgs e)=>download?.Cancel();
    internal static async Task Copy(Stream input,Stream output,Func<int> speed,Action<long> report,CancellationToken token){
        byte[] buffer=new byte[65536];
        long total=0;
        while(true){
            int cap=speed();
            int chunk=cap==0?buffer.Length:(int)Math.Clamp(cap*1024L/5,1,buffer.Length);
            var start=Stopwatch.GetTimestamp();
            int n=await input.ReadAsync(buffer.AsMemory(0,chunk),token);
            if(n==0)break;
            await output.WriteAsync(buffer.AsMemory(0,n),token);
            total+=n;report(total);
            double wait=cap==0?0:n*1000.0/(cap*1024.0)-Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if(wait>=1)await Task.Delay((int)Math.Ceiling(wait),token);
        }
    }
    async void Download(object s,RoutedEventArgs e){
        if(!Uri.TryCreate(Link.Text,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.UserInfo.Length!=0){Progress.Text="Use a direct HTTPS URL without credentials.";return;}
        if(!int.TryParse(Speed.Text,out int n)||n<0){Progress.Text="Check speed.";return;}
        var d=new Microsoft.Win32.SaveFileDialog{FileName="download.bin"};
        if(d.ShowDialog()!=true)return;
        if(File.Exists(d.FileName)){Progress.Text="Choose a new filename.";return;}
        using var c=download=new CancellationTokenSource();
        Go.IsEnabled=false;Cancel.IsEnabled=true;Progress.Text="Connecting...";
        var part=d.FileName+"."+Guid.NewGuid()+".partial";
        bool created=false;
        try{
            using var http=new HttpClient();
            using var response=await http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,c.Token);
            response.EnsureSuccessStatusCode();
            await using var input=await response.Content.ReadAsStreamAsync(c.Token);
            await using(var file=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true)){
                created=true;
                var clock=Stopwatch.StartNew();
                await Copy(input,file,()=>limit,bytes=>{
                    if(clock.ElapsedMilliseconds>200){Progress.Text=$"{bytes/1048576.0:N2} MiB received";clock.Restart();}
                },c.Token);
            }
            c.Token.ThrowIfCancellationRequested();
            File.Move(part,d.FileName);created=false;
            Progress.Text="Saved "+d.FileName;
        }catch(OperationCanceledException){Progress.Text="Cancelled or timed out.";}catch(Exception ex){Progress.Text=ex.Message;}
        finally{
            if(created)try{File.Delete(part);}catch{Progress.Text+=" Partial file remains: "+part;}
            Go.IsEnabled=true;Cancel.IsEnabled=false;download=null;
        }
    }
}
