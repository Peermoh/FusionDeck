using System.IO;
namespace PCOptimizer.Services;

// UI thread owns scan state. A single low-priority worker reads disk at a time.
internal static class DiskScans
{
    internal const string All="All fixed drives";
    internal static readonly string Home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    internal static IEnumerable<string> Drives(bool fixedOnly=false){
        foreach(var d in DriveInfo.GetDrives()){
            bool ready;
            try{ready=(d.DriveType==DriveType.Fixed || (!fixedOnly && d.DriveType==DriveType.Removable)) && d.IsReady;}
            catch{continue;}
            if(ready)yield return d.Name;
        }
    }
    internal class Job(bool duplicates){
        public string Root=Home,Status="Choose a drive or folder to scan.";
        public int Index=duplicates?0:1;
        public List<FoundFile>? Files;
        public List<FoundFile>? AutomaticResult;
        public CancellationTokenSource? Token;
        public bool Running=>Token!=null;
        public bool Paused=>Token!=null && Automatic.Contains(Token) && !Ready.IsSet;
    }
    static readonly Job[] Jobs=[new(false),new(true)];
    internal static Job For(bool dup)=>Jobs[dup?1:0];
    static readonly SemaphoreSlim Gate=new(1);
    internal static event Action<bool>? Changed;
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct LastInput { public uint Size, Time; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetLastInputInfo(ref LastInput info);
    static readonly System.Windows.Threading.DispatcherTimer Schedule=new();
    static readonly List<CancellationTokenSource> Automatic=[];
    static readonly ManualResetEventSlim Ready=new(true);
    static readonly SemaphoreSlim Disk=new(1,1);
    static readonly DateTime LaunchUtc=LaunchTime();
    static DateTime LaunchTime(){
        using var process=System.Diagnostics.Process.GetCurrentProcess();
        return process.StartTime.ToUniversalTime();
    }
    static DiskScans()=>Schedule.Tick+=(_,_)=>CheckSchedule();
    internal static bool Due(DateTime now,DateTime launch,DateTime last)=>
        now-launch>=TimeSpan.FromMinutes(10) && now-last>=TimeSpan.FromDays(7);
    static bool IdleOnAC(){
        var input=new LastInput{Size=8};
        return System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus==System.Windows.Forms.PowerLineStatus.Online
            && (AppSettings.Current.FileReviewOnAC || (GetLastInputInfo(ref input) && unchecked((uint)Environment.TickCount-input.Time)>=120000));
    }
    internal static void Startup(){
        if(Schedule.IsEnabled)return;
        Schedule.Interval=TimeSpan.FromSeconds(15);
        Schedule.Start();
    }
    static void CheckSchedule(){
        var settings=AppSettings.Current;
        if(!settings.AutoFileReview&&!settings.FileReviewOnAC){StopAutomatic();return;}
        if(Automatic.Count>0){
            SetReady(IdleOnAC());
            return;
        }
        var now=DateTime.UtcNow;
        if((!settings.FileReviewOnAC&&!Due(now,LaunchUtc,settings.LastFileReviewUtc))||Jobs.Any(j=>j.Running)||!IdleOnAC())return;
        // Never overwrite a manual review.
        if(Jobs.Any(j=>j.Files!=null && j.Files!=j.AutomaticResult)){Schedule.Stop();return;}
        Ready.Set();
        foreach(var job in Jobs)job.AutomaticResult=null;
        Schedule.Interval=TimeSpan.FromSeconds(1);
        Start(false,Home,1,100L<<20,true);
        Start(true,Home,0,1L<<20,true);
    }
    static void SetReady(bool ready){
        if(Ready.IsSet==ready)return;
        if(ready)Ready.Set();else Ready.Reset();
        Schedule.Interval=TimeSpan.FromSeconds(ready?1:15);
        for(int i=0;i<Jobs.Length;i++)
            if(Jobs[i].Token is {} token && Automatic.Contains(token))Changed?.Invoke(i==1);
    }
    internal static void StartWhenConnected(){
        if(!AppSettings.Current.FileReviewOnAC||Jobs.Any(j=>j.Running||j.Files!=null))return;
        Startup();CheckSchedule();
    }
    internal static void StopAutomatic(){
        Schedule.Stop();
        foreach(var token in Automatic.ToArray())token.Cancel();
    }
    internal static void StopAll(){StopAutomatic();foreach(var job in Jobs)job.Token?.Cancel();}
    internal static void Start(bool dup,string root,int index,long min,bool automatic=false){
        var j=For(dup);j.Token?.Cancel();
        j.AutomaticResult=null;
        j.Root=root;j.Index=index;j.Files=null;
        var source=j.Token=new CancellationTokenSource();
        if(automatic)Automatic.Add(source);
        j.Status="Queued for background scan";Changed?.Invoke(dup);
        _=Run(dup,j,source,root,min,automatic);
    }
    static async Task Run(bool dup,Job j,CancellationTokenSource source,string root,long min,bool automatic){
        var ct=source.Token;
        try{
            // Register both jobs on the UI thread before either can finish or cancel.
            if(automatic)await Task.Yield();
            if(automatic)await Gate.WaitAsync(ct);
            try{
                if(automatic&&!ct.IsCancellationRequested)SetReady(IdleOnAC());
                ct.ThrowIfCancellationRequested();
                j.Status="Scanning in the background...";Changed?.Invoke(dup);
                long last=0;
                var progress=new Progress<string>(s=>{
                    if(j.Token!=source||ct.IsCancellationRequested||Environment.TickCount64-last<350)return;
                    last=Environment.TickCount64;j.Status=s;Changed?.Invoke(dup);
                });
                var found=await Task.Factory.StartNew(()=>{
                    Thread.CurrentThread.Priority=ThreadPriority.BelowNormal;
                    // Keep the scanner stack alive, but let manual scans use the disk while paused.
                    bool ownsDisk=false;
                    void Checkpoint(){
                        ct.ThrowIfCancellationRequested();
                        if(ownsDisk&&(!automatic||Ready.IsSet))return;
                        if(ownsDisk){Disk.Release();ownsDisk=false;}
                        while(true){
                            if(automatic)Ready.Wait(ct);
                            Disk.Wait(ct);
                            if(!automatic||Ready.IsSet){ownsDisk=true;return;}
                            Disk.Release();
                        }
                    }
                    try{
                        Checkpoint();
                        if(root!=All&&!Directory.Exists(root))throw new IOException("Drive or folder unavailable.");
                        Action? pause=automatic?Checkpoint:null;
                        var list=dup?ToolsService.FindDuplicates(root,min,progress,ct,pause):ToolsService.FindLargeFiles(root,min,200,progress,ct,pause);
                        foreach(var f in list){Checkpoint();_=f.IsComponent;}
                        return list;
                    }finally{if(ownsDisk)Disk.Release();}
                },ct,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                ct.ThrowIfCancellationRequested();
                if(j.Token==source){
                    j.Files=found;
                    if(automatic)j.AutomaticResult=found;
                    j.Status=found.Count==0?"No matching files in accessible folders.":$"{found.Count:N0} files found at {DateTime.Now:t}";
                }
            }finally{if(automatic)Gate.Release();}
        }catch(OperationCanceledException){if(j.Token==source)j.Status="Stopped.";}
        catch(Exception ex){if(j.Token==source)j.Status="Scan failed: "+ex.Message;}
        finally{
            if(Automatic.Remove(source)&&Automatic.Count==0){
                Schedule.Stop();
                if(Jobs.All(job=>job.AutomaticResult!=null)){
                    AppSettings.Current.LastFileReviewUtc=DateTime.UtcNow;
                    AppSettings.Current.Save();
                }
            }
            if(j.Token==source){j.Token=null;Changed?.Invoke(dup);}
            source.Dispose();
        }
    }
}
