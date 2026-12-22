using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Management;
using System.Windows.Controls;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>"Compatibility": what works on this PC, what is missing and why. Read-only.</summary>
internal sealed partial class ToolkitView
{
    internal const string PawnIoSite="https://pawnio.eu/";

    internal readonly record struct Support(string Feature,bool Works,string Detail,bool Optional=false)
    {
        internal string State=>Works?"Works":Optional?"Not set up":"Unavailable";
    }

    /// <summary>Windows Dynamic Lighting devices: HID LampArray collections (usage page 0x59).</summary>
    internal static List<string> LampArrays()
    {
        var found=new List<string>();
        try
        {
            using var query=new ManagementObjectSearcher(@"root\CIMV2","SELECT Name, CompatibleID, Status FROM Win32_PnPEntity WHERE PNPClass='HIDClass'");
            query.Options.Timeout=TimeSpan.FromSeconds(5);
            foreach(ManagementObject row in query.Get())
            using(row)
            {
                if(row["CompatibleID"] is not string[] ids||!ids.Any(id=>id.Contains("HID_DEVICE_UP:0059",StringComparison.OrdinalIgnoreCase)))continue;
                found.Add((row["Name"] as string??"Lighting device")+(row["Status"] is string s&&s!="OK"?" ("+s+")":""));
            }
        }
        catch{}
        return found;
    }

    static async Task<(List<Support> Rows,IReadOnlyList<HardwareSensors.Reading> Readings,List<string> Lamps)> Survey()
    {
        var readings=await HardwareSensors.WaitAsync(TimeSpan.FromSeconds(8));
        return await Task.Run(()=>{
            bool pawn=HardwareSensors.PawnIoInstalled;
            var rows=new List<Support>();
            int temps=readings.Count(r=>r.Type=="Temperature"),fans=readings.Count(r=>r.Type=="Fan"),gpu=readings.Count(r=>r.HardwareType.StartsWith("Gpu"));
            rows.Add(new("Built-in sensors",readings.Count>0,readings.Count>0?$"{readings.Count} readings · {temps} temperatures · {fans} fans · {gpu} GPU values":HardwareSensors.Status));
            rows.Add(new("PawnIO driver (optional)",pawn,pawn?"Installed. Unlocks CPU and board sensors.":"Not installed. Signed open-source driver; without it CPU temperature, voltage, power and most fan speeds stay unavailable.",true));
            var cpuTemp=HardwareSensors.CpuTemperature();
            int? asusTemp=null;try{asusTemp=AsusAcpi.Instance?.CpuTempC();}catch{}
            rows.Add(new("CPU temperature",cpuTemp!=null||asusTemp!=null,cpuTemp is double c?$"{c:0} °C from built-in sensors":asusTemp is int a?$"{a} °C from ASUS firmware":HardwareSensors.MissingCpuReason()));
            var e=HardwareSensors.Electrical();
            rows.Add(new("CPU voltage and package power",e.Volts!=null&&e.Watts!=null,
                (e.Volts is double v?$"{v:0.000} V ({HardwareSensors.VoltageKind})":"Voltage unavailable")+" · "+(e.Watts is double w?$"{w:0.0} W":"power unavailable")+(e.Volts==null||e.Watts==null?". "+HardwareSensors.MissingCpuReason():"")));
            int? asusFan=null;try{asusFan=AsusAcpi.Instance?.FanRpm(AsusAcpi.CpuFan);}catch{}
            rows.Add(new("Fan speeds",fans>0||asusFan!=null,fans>0?$"{fans} fan sensors":asusFan!=null?"Read through ASUS firmware":pawn?"This board does not expose fan speeds to the sensor library.":"Install PawnIO to read board fan chips. Many laptops hide fans in the embedded controller."));
            rows.Add(new("GPU sensors",gpu>0,gpu>0?string.Join(", ",readings.Where(r=>r.HardwareType.StartsWith("Gpu")).Select(r=>r.Hardware).Distinct()):"No supported NVIDIA, AMD or Intel GPU sensors. Update the graphics driver."));
            bool asus=AsusAcpi.Instance!=null;
            rows.Add(new("ASUS firmware controls",asus,asus?"Fan modes, charge limit and lighting through the ASUS System Control Interface.":DeviceInfo.IsAsus?"ASUS PC, but the ASUS System Control Interface driver is missing.":"Not an ASUS PC. Manufacturer controls are on Hardware › Firmware where supported."));
            string? block=CurveTrial.BlockReason();
            rows.Add(new("CPU curve trials",block==null,block??"Supported on this model."));
            if(block!=null)rows[^1]=rows[^1] with {Detail=block+" Each CPU family uses different firmware commands; sending the wrong one can crash or damage settings, so trials stay hidden elsewhere."};
            bool divert=PCOptimizer.Network.Driver.Ready;
            rows.Add(new("Download limits (WinDivert, optional)",divert,divert?"Driver files ready.":"Downloaded and verified the first time you set a download limit.",true));
            var lamps=LampArrays();
            rows.Add(new("Windows Dynamic Lighting",lamps.Count>0,lamps.Count>0?$"{lamps.Count} compatible device(s). Colours are set in Windows Settings.":"No Dynamic Lighting device found. Windows 11 lists supported keyboards, mice and strips automatically.",true));
            bool tuf=AsusAcpi.SupportsRgb,orgb=PCOptimizer.Controls.OptionalSetup.Lighting.Installed!=null;
            rows.Add(new("Other RGB",tuf||orgb,(tuf?"ASUS TUF keyboard lighting built in. ":"")+(orgb?"OpenRGB installed for other devices.":"OpenRGB (optional) can drive many devices Dynamic Lighting does not support."),true));
            return (rows,readings,lamps);
        });
    }

    async Task Compatibility()
    {
        var (rows,readings,lamps)=await Survey();
        int works=rows.Count(r=>r.Works);int needed=rows.Count(r=>!r.Optional||r.Works);
        Card($"What works on this PC   ·   {works} of {needed}"+(rows.Count>needed?$"   ·   {rows.Count-needed} optional not set up":""),
            "Nothing is installed or changed by this check.",
            ReportTable(["Feature","Status","Why / what to do"],[26,12,62],rows.Select(r=>new[]{r.Feature,r.State,r.Detail})));

        var get=new WrapPanel();
        if(!HardwareSensors.PawnIoInstalled)
            ButtonFor(get,"PawnIO website",()=>{OpenLink(PawnIoSite,"Open the PawnIO website in your browser? Download the installer there, run it, then restart FusionDeck.");return Task.CompletedTask;},"\uE774");
        ButtonFor(get,"Dynamic Lighting settings",()=>{OpenLink("ms-settings:personalization-lighting",null);return Task.CompletedTask;},"\uE781");
        var parts=Lines("PawnIO — a signed, open-source driver used by the built-in sensor library. FusionDeck never installs it silently.\n"+
            "Dynamic Lighting — Windows controls compatible RGB devices. Apps change colours only while in front unless chosen as the background controller, so persistent colours are set in Windows Settings.\n"+
            "OpenRGB — optional, for devices without Dynamic Lighting. Install it from Hardware › RGB.","");
        var partsBox=new StackPanel();partsBox.Children.Add(parts);partsBox.Children.Add(get);
        Card("Optional parts",control:partsBox);
        if(lamps.Count>0)Card("Dynamic Lighting devices",control:ReportTable(["Device"],[100],lamps.Select(x=>new[]{x})));

        string Unit(string type)=>type switch{"Temperature"=>" °C","Fan"=>" RPM","Voltage"=>" V","Power"=>" W","Clock"=>" MHz","Load"=>" %",_=>""};
        var shown=readings.Where(r=>r.Type is "Temperature" or "Fan" or "Voltage" or "Power")
            .OrderBy(r=>r.HardwareType).ThenBy(r=>r.Type).ThenBy(r=>r.Name).Take(120)
            .Select(r=>new[]{r.Hardware,r.Type,r.Name,(r.Type=="Voltage"?r.Value.ToString("0.000"):r.Value.ToString("0.#"))+Unit(r.Type)});
        // The full list is long (dozens of rows); keep it folded so the page stays readable.
        var all=shown.ToList();
        Card("Sensor readings",readings.Count==0?"No readings yet. "+HardwareSensors.MissingCpuReason():$"{all.Count} readings   ·   updated {HardwareSensors.UpdatedUtc.ToLocalTime():T}",
            new Expander{Header=$"Show all {all.Count} readings",IsExpanded=S.AdvancedView,
                Content=ReportTable(["Hardware","Type","Sensor","Value"],[32,16,32,20],all,"No temperature, fan, voltage or power readings.")});
    }

    /// <summary>Saves the compatibility table and every sensor reading to a text file the user chooses.</summary>
    async Task ExportReport()
    {
        status.Text="Collecting readings...";
        var (rows,readings,lamps)=await Survey();
        var (maker,model)=DeviceInfo.Current.Value;
        string cpu="";try{cpu=SystemMonitor.CpuName();}catch{}
        var text=new System.Text.StringBuilder();
        text.AppendLine("FusionDeck compatibility report");
        text.AppendLine($"Created      {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        text.AppendLine($"App          {BuildInfo.Label}");
        text.AppendLine($"Windows      {Environment.OSVersion.VersionString}");
        text.AppendLine($"PC           {maker} {model}");
        text.AppendLine($"CPU          {cpu}");
        text.AppendLine($"Sensors      {HardwareSensors.Status} · PawnIO {(HardwareSensors.PawnIoInstalled?"installed":"not installed")}");
        text.AppendLine();
        text.AppendLine("== What works on this PC ==");
        foreach(var r in rows)text.AppendLine($"[{(r.Works?"OK":r.Optional?"..":"--")}] {r.Feature}: {r.Detail}");
        text.AppendLine();
        text.AppendLine("== Dynamic Lighting devices ==");
        text.AppendLine(lamps.Count==0?"(none)":string.Join(Environment.NewLine,lamps));
        text.AppendLine();
        text.AppendLine($"== All sensor readings ({readings.Count}) ==");
        text.AppendLine("Hardware\tHardware type\tIdentifier\tSensor type\tSensor name\tValue");
        foreach(var r in readings.OrderBy(r=>r.HardwareType).ThenBy(r=>r.Parent).ThenBy(r=>r.Type).ThenBy(r=>r.Name))
            text.AppendLine($"{r.Hardware}\t{r.HardwareType}\t{r.Parent}\t{r.Type}\t{r.Name}\t{r.Value.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture)}");
        text.AppendLine();
        text.AppendLine("No user names, files or network details are included. Review the file before sharing.");
        var dialog=new Microsoft.Win32.SaveFileDialog{FileName=$"FusionDeck-report-{DateTime.Now:yyyyMMdd-HHmm}.txt",Filter="Text report|*.txt",Title="Export compatibility report"};
        if(dialog.ShowDialog(Window.GetWindow(this))!=true){status.Text="Export cancelled.";return;}
        await File.WriteAllTextAsync(dialog.FileName,text.ToString());
        status.Text="Saved "+dialog.FileName;
        ActivityLog.Add("Compatibility","Report exported");
    }

    void OpenLink(string target,string? question)
    {
        if(question!=null&&!Ask(question))return;
        try{Process.Start(new ProcessStartInfo(target){UseShellExecute=true});}
        catch(Exception ex){status.Text=ex.Message;}
    }
}
