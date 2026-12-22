using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

internal static class Maintenance
{
    internal record Package(string Id,string Installed,string Available,string Name=""){internal string Label=>Name.Length>0?Name:Id;}
    internal static readonly Dictionary<string,(string Name,string Product,string Warning)> Optional=new()
    {
        ["Microsoft.MicrosoftSolitaireCollection"]=("Solitaire","9WZDNCRFHWD2","Local game progress may be lost."),
        ["Microsoft.BingWeather"]=("Weather","9WZDNCRFJ3Q2","Saved locations and forecasts may be lost."),
        ["Microsoft.WindowsSoundRecorder"]=("Sound Recorder","9WZDNCRFHWKN","Back up recordings first."),
        ["Microsoft.MicrosoftStickyNotes"]=("Sticky Notes","9NBLGGH4QGHW","Export or sync your notes before removal."),
        ["Microsoft.WindowsAlarms"]=("Clock","9WZDNCRFJ3PR","Alarms, timers and reminders may stop."),
        ["Microsoft.WindowsMaps"]=("Maps","9WZDNCRDTBVB","Offline maps and saved places may be lost. Store availability varies.")
    };
    internal static async Task<string> PS(string command,int timeout=30000)
    {
        var code="$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);"+command;
        var result=await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
            "-NoLogo -NoProfile -NonInteractive -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(code)),timeout);
        if(result.ExitCode!=0)throw new IOException("Windows could not complete this request. "+result.Output[..Math.Min(360,result.Output.Length)]);
        return result.Output.Trim();
    }
    static async Task<string> Winget()
    {
        string location=await PS("(Get-AppxPackage -Name Microsoft.DesktopAppInstaller | Where-Object { $_.PublisherId -eq '8wekyb3d8bbwe' } | Select-Object -First 1).InstallLocation");
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps");
        if(!Path.IsPathFullyQualified(location)||!string.Equals(Path.GetDirectoryName(location),root,StringComparison.OrdinalIgnoreCase)
           ||!Path.GetFileName(location).StartsWith("Microsoft.DesktopAppInstaller_",StringComparison.OrdinalIgnoreCase)
           ||!File.Exists(Path.Combine(location,"winget.exe")))throw new IOException("WinGet unavailable. Install or update Microsoft App Installer in the Store.");
        return Path.Combine(location,"winget.exe");
    }
    internal static bool SafeId(string id)=>Regex.IsMatch(id,@"\A[A-Za-z0-9][A-Za-z0-9._+-]{0,159}\z");
    internal static List<Package> Parse(string output)
    {
        var found=new List<Package>();bool rows=false;
        foreach(var line in output.Split('\n').Select(x=>x.Trim()))
        {
            if(Regex.IsMatch(line,"^-{5,}$")){rows=true;continue;}
            if(!rows||line.Length==0)continue;
            var parts=Regex.Split(line,@"\s+").ToList();
            if(parts[^1].Equals("winget",StringComparison.OrdinalIgnoreCase))parts.RemoveAt(parts.Count-1);
            if(parts.Count<4)continue;
            var id=parts[^3];
            if(!SafeId(id)||!id.Contains('.')||!parts[^1].Any(char.IsDigit)||!parts[^2].Any(char.IsDigit)||parts[^1].Contains('\u2026')||parts[^2].Contains('\u2026'))continue;
            found.Add(new(id,parts[^2],parts[^1],string.Join(' ',parts.Take(parts.Count-3)).TrimEnd('\u2026').Trim()));
        }
        return found.DistinctBy(p=>p.Id).ToList();
    }
    internal static async Task<List<Package>> Updates()
    {
        var result=await ProcessRunner.RunAsync(await Winget(),"upgrade --source winget --disable-interactivity",90000);
        if(result.ExitCode==unchecked((int)0x8A15002B))return [];
        if(result.ExitCode!=0)throw new IOException("WinGet check failed. "+result.Output[^Math.Min(result.Output.Length,350)..]);
        var list=Parse(result.Output);
        if(list.Count==0&&result.Output.Contains("-----"))throw new IOException("WinGet returned rows that could not be identified safely. No packages selected.");
        return list;
    }
    internal static async Task<string> Upgrade(Package p,bool silent)
    {
        if(!SafeId(p.Id)||!Regex.IsMatch(p.Available,@"\A[A-Za-z0-9][A-Za-z0-9._+-]*\z"))throw new IOException("Unsupported package identifier or version.");
        var result=await ProcessRunner.RunAsync(await Winget(),$"upgrade --source winget --id {p.Id} --exact --version {p.Available} --disable-interactivity "+(silent?"--silent":"--interactive"),Timeout.Infinite);
        return result.ExitCode==0?"Updated":$"WinGet returned 0x{result.ExitCode:X8}. "+result.Output[^Math.Min(result.Output.Length,220)..];
    }
    internal static async Task<HashSet<string>> Installed()
    {
        var list=await PS("Get-AppxPackage -PackageTypeFilter Main | Where-Object { !$_.NonRemovable -and !$_.IsFramework -and $_.PublisherId -eq '8wekyb3d8bbwe' } | ForEach-Object {$_.Name}");
        return list.Split('\n',StringSplitOptions.TrimEntries).Where(Optional.ContainsKey).ToHashSet();
    }
    internal static Task<string> Remove(string id)
    {
        if(!Optional.ContainsKey(id))throw new InvalidOperationException("Protected package.");
        return PS($"$p=@(Get-AppxPackage -Name '{id}' -PackageTypeFilter Main | Where-Object {{ $_.Name -eq '{id}' -and !$_.NonRemovable -and !$_.IsFramework -and $_.PublisherId -eq '8wekyb3d8bbwe' }});if($p.Count -ne 1){{throw 'Package unavailable or protected'}};Remove-AppxPackage -Package $p[0].PackageFullName;'Removed for this user'",120000);
    }
    internal static async Task<string> Storage(){
    var report=await PS("""
    Get-PhysicalDisk | ForEach-Object {
      $d=$_; $c=Get-StorageReliabilityCounter -PhysicalDisk $d -ErrorAction SilentlyContinue
      "$($d.FriendlyName)   /   $($d.MediaType)   /   $($d.HealthStatus)   /   $($d.OperationalStatus)"
      if($d.Size){"  Capacity   $([math]::Round($d.Size/1GB,1)) GiB"}
      if($d.BusType){"  Interface   $($d.BusType)"}
      if($d.FirmwareVersion){"  Firmware   $($d.FirmwareVersion)"}
      if($d.DeviceId -match '^[0-9]+$'){
        try {
          $disk=Get-Disk -Number ([int]$d.DeviceId) -ErrorAction Stop
          if($disk.BusType -eq $d.BusType -and $disk.Size -eq $d.Size -and
            (($d.UniqueId -and $disk.UniqueId -eq $d.UniqueId) -or ($d.SerialNumber -and $disk.SerialNumber -eq $d.SerialNumber))){
             if($disk.BusType -eq 'NVMe'){"  @NVME   $($disk.Number)"}
    $letters=@(Get-Partition -DiskNumber $disk.Number -ErrorAction SilentlyContinue | Where-Object {$_.DriveLetter -match '^[A-Za-z]$'} | ForEach-Object {"$($_.DriveLetter):"})
    $identity="Disk $($disk.Number)"
    if($letters.Count){$identity+=" / "+($letters -join ', ')}
    if($letters -contains $env:SystemDrive){$identity+=" (Windows)"}
    "  Volumes   $identity"
          }
        } catch {}
      }
      foreach($n in 'Temperature','Wear','PowerOnHours','ReadErrorsUncorrected','WriteErrorsUncorrected'){
        if($null -ne $c.$n){"  $n   $($c.$n)"}
      }
      if($d.HealthStatus -ne 'Healthy' -or $c.Wear -ge 90 -or $c.ReadErrorsUncorrected -gt 0 -or $c.WriteErrorsUncorrected -gt 0){'Back up important files and check this drive with its manufacturer.'}
      ''
    }
    """).ConfigureAwait(false);
    return Regex.Replace(report,@"(?m)^  @NVME   (\d+)\r?$",m=>
        int.TryParse(m.Groups[1].Value,out int number)?string.Join("\n",DriveCounters.Read(number).DefaultIfEmpty("Power cycles   —")):"Power cycles   —");
    }
}
