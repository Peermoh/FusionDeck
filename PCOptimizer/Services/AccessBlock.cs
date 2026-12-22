using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace PCOptimizer.Services;

/// <summary>
/// Blocks the camera or microphone through the Windows privacy setting for this user
/// (HKCU\...\CapabilityAccessManager\ConsentStore\webcam|microphone, value "Value" = "Deny"/"Allow"),
/// for all apps or for one desktop app that already has its own entry. The previous value is saved and put back
/// exactly (including "no value"). Timed blocks are persisted so they are lifted even if FusionDeck was closed.
/// </summary>
internal static class AccessBlock
{
    const string Root=@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
    internal static readonly string[] Caps=["webcam","microphone"];
    internal static string CapName(string cap)=>cap=="webcam"?"Camera":"Microphone";

    internal sealed class Entry
    {
        public string Key {get;set;}="";            // path under HKCU
        public string Cap {get;set;}="";
        public string Label {get;set;}="";
        public string? Previous {get;set;}           // null = value was absent
        public DateTime? UntilUtc {get;set;}
        public DateTime SetUtc {get;set;}
    }
    internal record AppEntry(string Cap,string Key,string Name,bool Desktop,string? Value,DateTime? LastStart,DateTime? LastStop);

    static readonly object Gate=new();
    static string FilePath=>Path.Combine(AppSettings.Folder,"privacy-blocks.json");
    internal static event Action? Changed;

    static List<Entry> Load()
    {
        try{return File.Exists(FilePath)?JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(FilePath))??[]:[];}catch{return [];}
    }
    static void Save(List<Entry> list)
    {
        Directory.CreateDirectory(AppSettings.Folder);
        var tmp=FilePath+".tmp";
        File.WriteAllText(tmp,JsonSerializer.Serialize(list,new JsonSerializerOptions{WriteIndented=true}));
        File.Move(tmp,FilePath,true);
    }
    internal static List<Entry> Blocks(){lock(Gate)return Load();}

    internal static string CapKey(string cap)=>Root+cap;
    internal static string? ReadValue(string key)
    {
        try{using var k=Registry.CurrentUser.OpenSubKey(key);return k?.GetValue("Value") as string;}catch{return null;}
    }
    /// <summary>"Allowed" / "Blocked" for the whole capability, plus anything above the user setting that overrides it.</summary>
    internal static (bool Blocked,string Value,List<string> Overrides) State(string cap)
    {
        var value=ReadValue(CapKey(cap));
        var notes=new List<string>();
        try{
            using var machine=Registry.LocalMachine.OpenSubKey(CapKey(cap));
            if(machine?.GetValue("Value") is string m&&m.Equals("Deny",StringComparison.OrdinalIgnoreCase))
                notes.Add($"{CapName(cap)} access is turned off for the whole device in Windows Settings, so no app can use it.");
        }catch{}
        try{
            using var policy=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy");
            var name=cap=="webcam"?"LetAppsAccessCamera":"LetAppsAccessMicrophone";
            if(policy?.GetValue(name) is int p&&p is 1 or 2)
                notes.Add($"A group policy {(p==2?"forces this off":"forces this on")} for apps. Changes here may have no effect.");
        }catch{}
        return (string.Equals(value,"Deny",StringComparison.OrdinalIgnoreCase),value??"Not set (Windows default: allowed)",notes);
    }

    /// <summary>Apps with their own entry under the capability; desktop apps are under NonPackaged.</summary>
    internal static List<AppEntry> Apps()
    {
        var list=new List<AppEntry>();
        foreach(var cap in Caps)
        {
            void Walk(string path,bool desktop)
            {
                try{
                    using var parent=Registry.CurrentUser.OpenSubKey(path);
                    if(parent==null)return;
                    foreach(var name in parent.GetSubKeyNames())
                    {
                        if(name=="NonPackaged"){Walk(path+@"\NonPackaged",true);continue;}
                        try{
                            using var k=parent.OpenSubKey(name);
                            if(k==null)continue;
                            DateTime? start=k.GetValue("LastUsedTimeStart") is long s&&s>0?DateTime.FromFileTime(s):null;
                            DateTime? stop=k.GetValue("LastUsedTimeStop") is long t&&t>0?DateTime.FromFileTime(t):null;
                            list.Add(new(cap,path+@"\"+name,WindowsReadings.AppName(name.Split('#').Last()),desktop,k.GetValue("Value") as string,start,stop));
                        }catch{}
                    }
                }catch{}
            }
            Walk(CapKey(cap),false);
        }
        return list;
    }

    static bool Allowed(string key)=>key.StartsWith(Root,StringComparison.Ordinal)&&!key.Contains("..")&&Caps.Any(c=>key==Root+c||key.StartsWith(Root+c+@"\NonPackaged\",StringComparison.Ordinal));

    /// <summary>Sets Value=Deny on the key and remembers what was there. until=null means until turned back on.</summary>
    internal static void Block(string key,string cap,string label,TimeSpan? duration)
    {
        if(!Allowed(key))throw new InvalidOperationException("Unsupported privacy setting.");
        lock(Gate)
        {
            var list=Load();
            var existing=list.FirstOrDefault(x=>x.Key==key);
            bool added=false;
            using var k=key==CapKey(cap)?Registry.CurrentUser.CreateSubKey(key):Registry.CurrentUser.OpenSubKey(key,true);
            if(k==null)throw new IOException("Windows has no privacy entry for this app, so it cannot be blocked here.");
            if(existing==null){list.Add(existing=new Entry{Key=key,Cap=cap,Label=label,Previous=k.GetValue("Value") as string});added=true;}
            existing.UntilUtc=duration is {} d?DateTime.UtcNow+d:null;
            existing.SetUtc=DateTime.UtcNow;
            // Save the record of the previous value first: without it the block could not be undone exactly, so nothing is written if saving fails.
            try{Save(list);}catch(Exception ex){throw new IOException("FusionDeck couldn't save the undo record, so nothing was changed. "+ex.Message,ex);}
            try{k.SetValue("Value","Deny",RegistryValueKind.String);}
            catch{
                if(added){try{list.Remove(existing);Save(list);}catch{}}
                throw;
            }
        }
        if(ReadValue(key)!="Deny")throw new IOException("Windows did not confirm the change.");
        ActivityLog.Add("Privacy",$"Blocked {label}"+(duration is {} t?$" for {t.TotalMinutes:0} minutes":" until turned back on"));
        Changed?.Invoke();
    }
    /// <summary>Puts the saved previous value back exactly. If FusionDeck has no record, sets Allow.</summary>
    internal static void Unblock(string key,string label)
    {
        if(!Allowed(key))throw new InvalidOperationException("Unsupported privacy setting.");
        lock(Gate)
        {
            var list=Load();
            var entry=list.FirstOrDefault(x=>x.Key==key);
            using var k=Registry.CurrentUser.OpenSubKey(key,true);
            if(k!=null)
            {
                if(entry==null)k.SetValue("Value","Allow",RegistryValueKind.String);
                else if(entry.Previous==null)k.DeleteValue("Value",false);
                else k.SetValue("Value",entry.Previous,RegistryValueKind.String);
            }
            list.RemoveAll(x=>x.Key==key);
            Save(list);
        }
        ActivityLog.Add("Privacy","Allowed "+label+" again");
        Changed?.Invoke();
    }
    /// <summary>Lifts timed blocks whose time is up. Safe to call at any time; returns how many were lifted.</summary>
    internal static int RestoreExpired()
    {
        int lifted=0;
        List<Entry> due;
        lock(Gate)due=Load().Where(x=>x.UntilUtc is {} u&&u<=DateTime.UtcNow).ToList();
        foreach(var e in due)
        {
            try{
                // If someone changed the setting since (e.g. in Windows Settings), leave their choice alone.
                if(!string.Equals(ReadValue(e.Key),"Deny",StringComparison.OrdinalIgnoreCase))
                {
                    lock(Gate){var list=Load();list.RemoveAll(x=>x.Key==e.Key);Save(list);}
                    continue;
                }
                Unblock(e.Key,e.Label);lifted++;
            }catch{}
        }
        return lifted;
    }
    internal static DateTime? NextExpiry(){lock(Gate)return Load().Where(x=>x.UntilUtc!=null).Select(x=>x.UntilUtc).Min();}

    static System.Windows.Threading.DispatcherTimer? timer;
    /// <summary>Starts a 30-second check on the UI thread that lifts timed blocks on time.</summary>
    internal static void StartTimer()
    {
        if(timer!=null)return;
        timer=new(){Interval=TimeSpan.FromSeconds(30)};
        timer.Tick+=(_,_)=>{try{RestoreExpired();}catch{}};
        timer.Start();
    }
}
