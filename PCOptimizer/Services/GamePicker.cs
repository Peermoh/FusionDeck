using System.Diagnostics;
using System.IO;
namespace PCOptimizer.Services;
internal static class GamePicker
{
    static readonly HashSet<string> Titles=new(StringComparer.OrdinalIgnoreCase){
        "cs2","dota2","GTA5","GTA5_Enhanced","RDR2","eldenring","Cyberpunk2077","witcher3","r5apex","TslGame","Overwatch","RocketLeague","VALORANT-Win64-Shipping","FortniteClient-Win64-Shipping","League of Legends","ForzaHorizon5","RainbowSix","Minecraft.Windows","bf2042","Baldur's Gate 3","bg3","bg3_dx11","HogwartsLegacy","GenshinImpact","Starfield","Hades","Terraria","Stardew Valley","Warframe.x64","RobloxPlayerBeta"};
    internal static bool Match(string path,IEnumerable<string> added){
        var name=Path.GetFileNameWithoutExtension(path);
        if(added.Contains(path,StringComparer.OrdinalIgnoreCase))return true;
        if(Titles.Contains(name))return true;
        if(new[]{"launcher","helper","antiCheat","crash","redist","updater","uninstall","service","overlay","wallpaper","editor","benchmark","setup","steamweb","cefsubprocess"}.Any(x=>name.Contains(x,StringComparison.OrdinalIgnoreCase)))return false;
        return name.EndsWith("-Win64-Shipping",StringComparison.OrdinalIgnoreCase) ||
            (new[]{@"\steamapps\common\",@"\Epic Games\",@"\XboxGames\",@"\GOG Games\",@"\Riot Games\"}.Any(x=>path.Contains(x,StringComparison.OrdinalIgnoreCase)) &&
            (File.Exists(Path.Combine(Path.GetDirectoryName(path)!,"UnityPlayer.dll")) || File.Exists(Path.Combine(Path.GetDirectoryName(path)!,"steam_api64.dll"))));
    }
    internal static string[] Running(string[] added){
        var names=new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var p in Process.GetProcesses())using(p)try{
            if(p.MainWindowHandle==IntPtr.Zero || p.SessionId==0 || p.Id==Environment.ProcessId)continue;
            if(p.MainModule?.FileName is string path && Match(path,added))names.Add(p.ProcessName);
        }catch{}
        return names.ToArray();
    }
}
