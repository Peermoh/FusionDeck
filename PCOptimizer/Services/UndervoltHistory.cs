using System.IO;
using System.Text.Json;

namespace PCOptimizer.Services;

/// <summary>Every finished undervolt trial or automatic run, kept locally (newest first, last 50).</summary>
internal static class UndervoltHistory
{
    internal record Entry(DateTime At,string Kind,string Title,string Report);
    static string FilePath=>Path.Combine(AppSettings.Folder,"undervolt-history.json");
    static readonly object gate=new();

    internal static List<Entry> Load()
    {
        lock(gate)
        {
            try{return JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(FilePath))??[];}
            catch{return [];}
        }
    }

    internal static void Add(string kind,string title,string report)
    {
        lock(gate)
        {
            var list=Load();
            list.Insert(0,new(DateTime.Now,kind,title,report));
            if(list.Count>50)list.RemoveRange(50,list.Count-50);
            try{Directory.CreateDirectory(AppSettings.Folder);File.WriteAllText(FilePath,JsonSerializer.Serialize(list));}
            catch(Exception ex){ActivityLog.Add("Undervolt history",ex.Message);}
        }
    }

    internal static void Clear(){lock(gate){try{File.Delete(FilePath);}catch{}}}
}
