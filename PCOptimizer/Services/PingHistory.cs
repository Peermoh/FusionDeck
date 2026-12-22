using System.IO;
using System.Text.Json;

namespace PCOptimizer.Services;

/// <summary>The last 20 Wi-Fi doctor connection tests, kept in %LocalAppData%\PCOptimizer\connection-tests.json.</summary>
internal static class PingHistory
{
    internal sealed record Run(DateTime At,string Gateway,int RouterReplies,double? RouterAvg,long? RouterPeak,double? RouterJitter,int NetReplies,double? NetAvg,long? NetPeak,double? NetJitter);
    internal const int Sent=10;
    static string FilePath=>Path.Combine(AppSettings.Folder,"connection-tests.json");
    internal static List<Run> Load()
    {
        try{return File.Exists(FilePath)?(JsonSerializer.Deserialize<List<Run>>(File.ReadAllText(FilePath))??[]).Where(r=>r!=null).ToList():[];}catch{return [];}
    }
    internal static void Add(Run run)
    {
        try{
            var list=Load();list.Insert(0,run);
            Directory.CreateDirectory(AppSettings.Folder);
            File.WriteAllText(FilePath,JsonSerializer.Serialize(list.Take(20).ToList()));
        }catch{}
    }
    /// <summary>Good: no loss, internet average under 60 ms and variation under 20 ms. Poor: 20% or more loss on
    /// either target, no internet replies, or internet average 150 ms or more. Fair: anything in between.</summary>
    internal static string Rate(Run r)
    {
        int lossRouter=(Sent-r.RouterReplies)*10,lossNet=(Sent-r.NetReplies)*10;
        if(r.NetReplies==0||lossRouter>=20||lossNet>=20||r.NetAvg>=150)return "Poor";
        if(lossRouter==0&&lossNet==0&&r.NetAvg<60&&(r.NetJitter??0)<20)return "Good";
        return "Fair";
    }
    internal const string RatingRule="Good: no missed replies, internet average under 60 ms and variation under 20 ms. Poor: 20% or more missed on either target, no internet replies, or internet average 150 ms or more. Fair: in between.";
}
