using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace PCOptimizer.Services;

public record ConnectionEvent(DateTime Time, string App, string Path, string Event, string Source = "", string Destination = "", string Country = "")
{
    public string TimeText => Time.ToString("yyyy-MM-dd HH:mm:ss");
    public bool HasRoute => Destination.Length > 0;
    public string Route => Destination.Length == 0 ? "" : $"{Source} → {Destination}" + (Country.Length > 0 ? $"  ·  {Country}" : "");
}

/// <summary>Log of apps that went online and what was decided, kept in %LocalAppData%\PCOptimizer\connections.json (last 1000).</summary>
public static class ConnectionLog
{
    private const int Max = 3000;
    private static System.Windows.Threading.DispatcherTimer? _saveTimer;
    private static readonly string FilePath = System.IO.Path.Combine(AppSettings.Folder, "connections.json");
    public static ObservableCollection<ConnectionEvent> Entries { get; } = Load();

    public static void Add(NetApp app, string evt) => Insert(new ConnectionEvent(DateTime.Now, app.Name, app.Path, evt));

    public static void AddConnection(string app, string path, string source, string destination, string country, string evt) =>
        Insert(new ConnectionEvent(DateTime.Now, app, path, evt, source, destination, country));

    private static void Insert(ConnectionEvent e)
    {
        void Do()
        {
            Entries.Insert(0, e);
            while (Entries.Count > Max) Entries.RemoveAt(Entries.Count - 1);
            SaveSoon();
        }
        var d = Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) Do(); else d.BeginInvoke(Do);
    }

    /// <summary>Writes the file at most every few seconds (connections can come in quickly).</summary>
    private static void SaveSoon()
    {
        if (Application.Current == null) { Save(); return; }
        _saveTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _saveTimer.Tick -= OnSaveTick; _saveTimer.Tick += OnSaveTick;
        if (!_saveTimer.IsEnabled) _saveTimer.Start();
    }

    private static void OnSaveTick(object? s, EventArgs e) { _saveTimer?.Stop(); Save(); }

    /// <summary>Saves the log as CSV (for Excel etc.).</summary>
    public static void ExportCsv(string file)
    {
        static string Q(string v) => "\"" + v.Replace("\"", "\"\"") + "\"";
        var lines = new List<string> { "Time,App,Path,Event,Source,Destination,Country" };
        lines.AddRange(Entries.Select(e => string.Join(",", Q(e.TimeText), Q(e.App), Q(e.Path), Q(e.Event), Q(e.Source), Q(e.Destination), Q(e.Country))));
        File.WriteAllLines(file, lines);
    }

    public static void Clear() { Entries.Clear(); Save(); }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Entries.ToList()));
        }
        catch { }
    }

    private static ObservableCollection<ConnectionEvent> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return new(JsonSerializer.Deserialize<List<ConnectionEvent>>(File.ReadAllText(FilePath)) ?? new());
        }
        catch { }
        return new();
    }
}
