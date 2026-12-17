using System.Windows.Threading;

namespace PCOptimizer.Services;

public record LaunchProfile(string App,string Other,int Mbps,string Mode)
{
    public string Label => App + (Mode.Length>0 ? " · "+Mode : "") + (Other.Length>0 ? $" · {Other} {Mbps} Mbps" : "");
}

public static class LaunchProfiles
{
    private static readonly DispatcherTimer Timer=new(){Interval=TimeSpan.FromSeconds(4)};
    private static readonly HashSet<string> Seen=new(StringComparer.OrdinalIgnoreCase);
    private static bool checking;
    public static List<LaunchProfile> Rules=>AppSettings.Current.LaunchProfiles;
    public static void Start()
    {
        Timer.Tick+=Check;
        Timer.IsEnabled=AppSettings.Current.LaunchProfilesEnabled && Rules.Count>0;
    }
    public static void Update()
    {
        AppSettings.Current.Save();
        Timer.IsEnabled=AppSettings.Current.LaunchProfilesEnabled && Rules.Count>0;
    }
    public static void Disable()
    {
        AppSettings.Current.LaunchProfilesEnabled=false;
        Seen.Clear();
        Update();
    }
    public static void Stop()=>Timer.Stop();
    public static void Save(LaunchProfile profile)
    {
        Rules.RemoveAll(r=>r.App.Equals(profile.App,StringComparison.OrdinalIgnoreCase));
        Rules.Add(profile);
        AppSettings.Current.LaunchProfilesEnabled=true;
        Seen.Remove(profile.App);
        Update();
    }
    private static async void Check(object? sender,EventArgs e)
    {
        if(checking || FocusSession.Busy)return;
        checking=true;
        try
        {
            var apps=await Task.Run(()=>FocusSession.Apps().ToHashSet(StringComparer.OrdinalIgnoreCase));
            if(!Timer.IsEnabled)return;
            Seen.RemoveWhere(app=>!apps.Contains(app));
            if(FocusSession.Running || FocusSession.Busy)return;
            var rule=Rules.FirstOrDefault(r=>apps.Contains(r.App) && !Seen.Contains(r.App));
            if(rule==null)return;
            Seen.Add(rule.App);
            await FocusSession.Start(rule.App,rule.Other,rule.Mbps,rule.Mode);
            ActivityLog.Add("App profile",FocusSession.Status);
        }
        catch(Exception ex){ActivityLog.Add("App profile",ex.Message);}
        finally{checking=false;}
    }
}