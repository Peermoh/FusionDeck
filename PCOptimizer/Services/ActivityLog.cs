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

    public static void Add(string category, string message)
    {
        var entry = new LogEntry(DateTime.Now, category, message);
        void AddToUi() => Entries.Insert(0, entry);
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
