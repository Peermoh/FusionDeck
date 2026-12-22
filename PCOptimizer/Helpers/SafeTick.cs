using PCOptimizer.Services;

namespace PCOptimizer.Helpers;

/// <summary>
/// Runs a repeating timer's work so one failure (a stopped Windows service, a sensor that went away)
/// is written to the activity log once and the next tick simply tries again – instead of an error
/// pop-up every few seconds.
/// </summary>
public static class SafeTick
{
    static readonly Dictionary<string, string> Last = new();

    public static async Task Run(string area, Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) { Log(area, ex); }
    }

    public static void Run(string area, Action work)
    {
        try { work(); }
        catch (Exception ex) { Log(area, ex); }
    }

    static void Log(string area, Exception ex)
    {
        lock (Last)
        {
            if (Last.TryGetValue(area, out var m) && m == ex.Message) return;
            Last[area] = ex.Message;
        }
        try { ActivityLog.Add(area, "Live reading failed (will keep trying): " + ex.Message); } catch { }
    }
}
