using System.Collections.ObjectModel;
using System.IO;
using System.Windows;

namespace PCOptimizer.Services;

public record LogEntry(DateTime Time, string Category, string Message)
{
    public string TimeText => Time.ToString("yyyy-MM-dd HH:mm:ss");
}

/// <summary>In-app activity log, mirrored to %LocalAppData%\PCOptimizer\activity.log.</summary>
public static class ActivityLog
{
    public static ObservableCollection<LogEntry> Entries { get; } = new();

    private static readonly string LogFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCOptimizer", "activity.log");

    internal static string RecentChanges()
    {
        var allowed=new HashSet<string>{"Windows tweaks","Changes","Performance","Power settings","App updates","Store apps","Cleaner","Startup","Fans","ASUS","Quiet hours","Thermals"};
        if(!File.Exists(LogFile))return "No saved change history yet.";
        using var file=new FileStream(LogFile,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        file.Seek(Math.Max(0,file.Length-262144),SeekOrigin.Begin);
        using var reader=new StreamReader(file);
        var lines=reader.ReadToEnd().Split('\n').Select(l=>l.TrimEnd().Split('\t',3)).Where(x=>x.Length==3&&allowed.Contains(x[1]))
            .TakeLast(60).Reverse().Select(x=>string.Join("\t",x));
        return string.Join("\n",lines.DefaultIfEmpty("No recent changes."));
    }

    public static void Add(string category, string message)
    {
        var entry = new LogEntry(DateTime.Now, category, message);
        void AddToUi() { Entries.Insert(0, entry); try { Impact.Record(category,message); } catch { } }
        var d = Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) AddToUi(); else d.Invoke(AddToUi);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
            File.AppendAllText(LogFile, $"{entry.TimeText}\t{category}\t{message}{Environment.NewLine}");
        }
        catch { /* logging must never crash the app */ }
    }
}
