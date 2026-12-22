using System.Windows.Threading;

namespace PCOptimizer.Services;

/// <summary>
/// Notices when a program adds itself to "start with Windows" and tells you (it doesn't block or change anything –
/// you decide in Startup Apps). Checks once a minute while FusionDeck runs; the first check just learns what's there.
/// </summary>
public static class StartupWatch
{
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromSeconds(60) };
    private static AppSettings S => AppSettings.Current;

    /// <summary>Raised on the UI thread with the names of new startup entries.</summary>
    public static event Action<List<string>>? NewEntries;

    public static void Start()
    {
        Timer.Tick += async (_, _) => await PCOptimizer.Helpers.SafeTick.Run("Startup watch", CheckAsync);
        Timer.Start();
        _ = CheckAsync();
    }

    public static async Task CheckAsync()
    {
        if (!S.WatchStartup) return;
        List<StartupItem> items;
        try { items = await Task.Run(StartupManager.GetItems); } catch { return; }
        var ids = items.ToDictionary(StartupManager.Id, i => i);
        if (S.KnownStartup.Count == 0) { S.KnownStartup = ids.Keys.ToList(); S.Save(); return; } // first run: learn
        var known = new HashSet<string>(S.KnownStartup);
        if (!S.StartupTasksLearned)
        {
            // scheduled tasks are newly listed in this version: learn the ones already there instead of announcing them
            foreach (var k in ids.Keys.Where(k => k.StartsWith("task|"))) known.Add(k);
            S.StartupTasksLearned = true;
            S.KnownStartup = known.ToList(); S.Save();
        }
        var added = ids.Where(kv => !known.Contains(kv.Key)).Select(kv => kv.Value).ToList();
        if (added.Count == 0 && known.SetEquals(ids.Keys)) return;
        S.KnownStartup = ids.Keys.ToList(); // also forgets removed ones
        S.Save();
        var enabled = added.Where(i => i.IsEnabled).Select(i => i.Name).ToList();
        if (enabled.Count == 0) return;
        ActivityLog.Add("Startup watch", "New at startup: " + string.Join(", ", enabled));
        NewEntries?.Invoke(enabled);
    }

    /// <summary>After you change startup in FusionDeck itself: accept the current list without a warning.</summary>
    public static void Relearn()
    {
        try { S.KnownStartup = StartupManager.GetItems().Select(StartupManager.Id).ToList(); S.Save(); } catch { }
    }
}
