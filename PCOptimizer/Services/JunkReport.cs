using PCOptimizer.Helpers;
namespace PCOptimizer.Services;

public record ScanEntry(string Path,long Bytes,DateTime Modified)
{
    public string Size => Format.Bytes(Bytes);
}

// UI-thread coordinator. Only the file walk runs on a worker. No paths are persisted.
public static class JunkReport
{
    public static List<JunkCategory>? Current {get; private set;}
    public static DateTime Completed {get; private set;}
    public static string Progress {get; private set;}="";
    public static string Error {get; private set;}="";
    public static event Action? Changed;
    private static void Notify()
    {
        var dispatcher=System.Windows.Application.Current?.Dispatcher;
        if (dispatcher==null || dispatcher.HasShutdownStarted)return;
        if (dispatcher.CheckAccess()) Changed?.Invoke();
        else dispatcher.InvokeAsync(()=>Changed?.Invoke());
    }
    private static Task<List<JunkCategory>>? pending;
    public static bool Busy => pending is {IsCompleted:false} || Cleaning;
    public static bool Cleaning {get; private set;}
    public static Task<List<JunkCategory>> Get(bool refresh=false)
    {
        if (pending is {IsCompleted:false}) return pending;
        if (Current!=null && (!refresh || Cleaning)) return Task.FromResult(Current);
        pending=Read();
        return pending;
    }
    private static async Task<List<JunkCategory>> Read()
    {
        await Task.Yield();
        Error="";
        try {
            var next=JunkCleaner.BuildCategories();
            var selected=Current?.Where(c=>c.IsSelected).Select(c=>c.Name).ToHashSet();
            int i=0;
            foreach(var c in next) {
                Progress=$"Scanning {++i} of {next.Count}  ·  {c.Name}";
                Notify();
                if(selected!=null)c.IsSelected=selected.Contains(c.Name);
                await Task.Run(()=>JunkCleaner.Scan(c,true));
            }
            Current=next; Completed=DateTime.Now;
        } catch(Exception ex){Error="Scan incomplete. "+ex.Message;}
        finally {Progress=""; pending=null; Notify();}
        return Current ?? new();
    }
    public static async Task<CleanResult?> Clean(List<JunkCategory> selected)
    {
        if(Busy || Current==null || selected.Any(c=>!Current.Contains(c)))return null;
        Cleaning=true; Error=""; long bytes=0; int removed=0,skipped=0;
        try {
            foreach(var c in selected) {
                Progress="Cleaning "+c.Name; Notify();
                var r=await Task.Run(()=>JunkCleaner.Clean(c));
                bytes+=r.BytesFreed;removed+=r.FilesDeleted;skipped+=r.FilesSkipped;
            }
            ActivityLog.Add("Cleaner",$"Freed {Format.Bytes(bytes)} · {removed} removed · {skipped} skipped");
            return new CleanResult(bytes,removed,skipped);
        } catch(Exception ex){Error="Cleanup incomplete. "+ex.Message;return null;}
        finally {Cleaning=false;Progress="";Notify();}
    }
}
