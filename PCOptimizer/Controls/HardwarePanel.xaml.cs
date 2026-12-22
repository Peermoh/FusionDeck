using System.IO;
using System.Diagnostics;
using System.Management;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;
namespace PCOptimizer.Controls;
public partial class HardwarePanel:UserControl
{
    static string exe=>OptionalSetup.Lighting.Installed??throw new IOException("Install OpenRGB first.");
    public HardwarePanel(){
        InitializeComponent();
        foreach(string code in new[]{"24DCD1","39A4FF","A888FF","FF529B","FF663E","FFD44D","7EEC76","FFFFFF"}){
            var swatch=new Button{Width=36,MinWidth=0,Height=36,Padding=new Thickness(3),Margin=new Thickness(0,0,5,0),ToolTip="#"+code,
                Content=new Border{Width=23,Height=23,CornerRadius=new CornerRadius(7),Background=Colour(code)}};
            System.Windows.Automation.AutomationProperties.SetName(swatch,"Colour "+code);
            swatch.Click+=(_,_)=>{Hex.Text=code;ColorCode.Text=code;};
            Palette.Children.Add(swatch);
        }
        Hex.TextChanged+=(_,_)=>PreviewKeys();TufMode.SelectionChanged+=(_,_)=>PreviewKeys();Tempo.SelectionChanged+=(_,_)=>PreviewKeys();
        PreviewKeys();
        // ASUS laptops use Performance mode and fan curves; the Lenovo/HP/Dell probe would only show an empty list.
        if(PCOptimizer.Services.DeviceInfo.IsAsus)OemSection.Visibility=System.Windows.Visibility.Collapsed;
        Native.IsEnabled=AsusAcpi.SupportsRgb;
        NativeInfo.Text=Native.IsEnabled?"Use one lighting controller at a time. Color cycle ignores the RGB value.":"TUF RGB unavailable. Requires a supported ASUS firmware interface and System Control Interface driver.";
        RefreshSetup(this,EventArgs.Empty);
        CheckLamps(this,new RoutedEventArgs());
    }
    static System.Windows.Media.Brush Colour(string hex)=>new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#"+hex));
    void PreviewKeys(){
        KeysPreview.Children.Clear();
        bool cycle=TufMode.SelectedIndex==2;
        if(cycle && !Regex.IsMatch(Hex.Text,@"\A[0-9a-fA-F]{6}\z")){Hex.Text="24DCD1";return;} Hex.IsEnabled=!cycle;
        if(!cycle&&!Regex.IsMatch(Hex.Text,@"\A[0-9a-fA-F]{6}\z")){PreviewLabel.Text="Enter six hex characters, for example 24DCD1.";return;}
        string[] spectrum=["FF529B","FF663E","FFD44D","7EEC76","24DCD1","39A4FF","A888FF"];
        for(int i=0;i<56;i++)KeysPreview.Children.Add(new Border{
            Margin=new Thickness(2),CornerRadius=new CornerRadius(4),Opacity=0.68+0.1*(i/14),
            Background=Colour(cycle?spectrum[(i%14)/2]:Hex.Text)});
        PreviewLabel.Text=$"Preview    /    {(TufMode.SelectedItem as ComboBoxItem)?.Content}    /    "+(cycle?"Automatic colours":"#"+Hex.Text.ToUpperInvariant());
    }
    async void CheckLamps(object? s,RoutedEventArgs e){
        LampInfo.Text="Checking for Dynamic Lighting devices...";
        var lamps=await Task.Run(Views.ToolkitView.LampArrays);
        LampInfo.Text=lamps.Count>0
            ?$"Found {lamps.Count}: {string.Join(", ",lamps.Take(4))}{(lamps.Count>4?" ...":"")}. Set colours and effects in Windows Settings; they stay on without FusionDeck running. Turn off other lighting apps if colours fight."
            :"No Dynamic Lighting device found. Windows 11 controls supported keyboards, mice and light strips here. For other devices use the built-in ASUS controls or OpenRGB below.";
    }
    void OpenLighting(object s,RoutedEventArgs e){
        try{Process.Start(new ProcessStartInfo("ms-settings:personalization-lighting"){UseShellExecute=true});}
        catch(Exception ex){LampInfo.Text="Dynamic Lighting needs Windows 11 23H2 or later. "+ex.Message;}
    }
    void RefreshSetup(object? sender,EventArgs e){
        Detect.IsEnabled=OptionalSetup.Lighting.Installed!=null;
        if(!Detect.IsEnabled){Devices.ItemsSource=null;Apply.IsEnabled=false;}
        Info.Text=Detect.IsEnabled?"Close competing lighting controllers before detection.":"Built-in TUF lighting works independently on supported models.";
    }
    async void SetNative(object s,RoutedEventArgs e){
        if(!Regex.IsMatch(Hex.Text,@"\A[0-9a-fA-F]{6}\z")){NativeInfo.Text="Enter six hexadecimal digits.";return;}
        int mode=TufMode.SelectedIndex,speed=Tempo.SelectedIndex;
        var rgb=Convert.FromHexString(Hex.Text);
        Native.IsEnabled=false;
        try{NativeInfo.Text=await Task.Run(()=>AsusAcpi.Instance?.SetLighting(mode,rgb,speed)==true)?"Firmware accepted the lighting command.":"Firmware did not confirm the effect. Check competing lighting apps.";}
        catch(Exception ex){NativeInfo.Text=ex.Message;}finally{Native.IsEnabled=AsusAcpi.SupportsRgb;}
    }
    internal record Keyboard(string Id,string Name,string[] Effects){public override string ToString()=>Name;}
    internal static List<Keyboard> Parse(string output){
        List<Keyboard> found=[];
        foreach(string block in Regex.Split(output,@"(?m)(?=^\d+:\s+)")){
            var header=Regex.Match(block,@"^(\d+):[ \t]+([^\r\n]+)");
            if(!header.Success||!Regex.IsMatch(block,@"(?im)^\s*Type:\s*Keyboard\s*$"))continue;
            var line=Regex.Match(block,@"(?im)^\s*Modes:[ \t]*([^\r\n]+)").Groups[1].Value;
            var modes=Regex.Matches(line,@"\[[^\]]+\]|""[^""]+""|'[^']+'|\S+").Select(m=>m.Value.Trim('[',']','"','\'')).Where(v=>Regex.IsMatch(v,@"(?i)^(static|breathing|rainbow|cycle|wave|spectrum cycle|color cycle|off|solid|strobe|pulse|flash|reactive)$")).Distinct().ToArray();
            if(modes.Length>0)found.Add(new(header.Groups[1].Value,header.Groups[2].Value.Trim(),modes));
        }
        return found;
    }
    static async Task<string> Run(params string[] args){
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,WorkingDirectory=Path.GetDirectoryName(exe)!};
        foreach(var a in args)start.ArgumentList.Add(a);
        using var p=Process.Start(start)??throw new IOException("Could not start OpenRGB.");
        var output=p.StandardOutput.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(30000);
        try{await p.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){p.Kill();throw new IOException("OpenRGB timed out.");}
        if(p.ExitCode!=0)throw new IOException("OpenRGB returned "+p.ExitCode);
        return await output;
    }
    async void Scan(object s,RoutedEventArgs e){
        Detect.IsEnabled=false;Devices.ItemsSource=null;Info.Text="Detecting keyboards...";
        try{
            var devices=Parse(await Run("--list-devices"));
            Devices.ItemsSource=devices;Devices.IsEnabled=devices.Count>0;
            Devices.SelectedIndex=devices.Count>0?0:-1;
            Info.Text=devices.Count==0?"No compatible keyboard effects reported.":"Color applies to static, solid and breathing modes.";
        }catch(Exception ex){Info.Text=ex.Message;}
        finally{Detect.IsEnabled=true;}
    }
    void Choose(object s,SelectionChangedEventArgs e){
        Modes.ItemsSource=(Devices.SelectedItem as Keyboard)?.Effects;
        Modes.IsEnabled=Apply.IsEnabled=Modes.Items.Count>0;
        Modes.SelectedIndex=Modes.Items.Count>0?0:-1;
    }
    async void Send(object s,RoutedEventArgs e){
        if(Devices.SelectedItem is not Keyboard k||Modes.SelectedItem is not string mode)return;
        var args=new List<string>{"--device",k.Id,"--mode",mode};
        if(mode.ToLowerInvariant() is "static" or "solid" or "breathing"){
            if(!Regex.IsMatch(ColorCode.Text,@"\A[0-9a-fA-F]{6}\z")){Info.Text="Use six hexadecimal digits.";return;}
            args.Add("--color");args.Add(ColorCode.Text);
        }
        IsEnabled=false;
        try{
            if(!Parse(await Run("--list-devices")).Any(x=>x.Id==k.Id && x.Name==k.Name && x.Effects.Contains(mode)))throw new IOException("Devices changed. Detect keyboards again.");
            await Run(args.ToArray());Info.Text="Sent "+mode+" to "+k.Name;
        }catch(Exception ex){Info.Text=ex.Message;}finally{IsEnabled=true;}
    }
    OemSettings? profile;
    async void DetectOem(object sender,RoutedEventArgs e){
        Probe.IsEnabled=SaveMode.IsEnabled=Options.IsEnabled=false;
        Options.ItemsSource=null;
        OemStatus.Text="Checking firmware provider...";
        try{
            profile=await Task.Run(OemSettings.Read);
            if(profile==null){OemStatus.Text=DeviceInfo.IsAsus?"ASUS detected. Use the built-in TUF controls above and the Performance mode card below.":"No supported thermal control exposed by the manufacturer.";return;}
            Options.ItemsSource=profile.Values;
            Options.SelectedItem=profile.Current;
            Options.IsEnabled=SaveMode.IsEnabled=true;
            OemStatus.Text=profile.Label+"   /   Current: "+profile.Current;
        }catch(Exception ex){OemStatus.Text="Unavailable: "+ex.Message;}
        finally{Probe.IsEnabled=true;}
    }
    async void SetOem(object sender,RoutedEventArgs e){
        if(profile==null||Options.SelectedItem is not string target||target==profile.Current)return;
        if(SkinDialog.Show(Window.GetWindow(this),$"Change {profile.Label} from {profile.Current} to {target}?\nThis changes a persistent firmware setting and may require a restart. Close other firmware utilities first. Lenovo Save also commits any pending BIOS changes.", "Confirm firmware change",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        Probe.IsEnabled=Options.IsEnabled=SaveMode.IsEnabled=false;
        try{
            await Task.Run(()=>profile.Apply(target));
            var after=await Task.Run(OemSettings.Read);
            OemStatus.Text=after?.Current==target?"Verified: "+target:"Provider accepted the request. Restart and recheck to confirm.";
        }catch(Exception ex){OemStatus.Text=ex.Message;}finally{Probe.IsEnabled=true;}
    }
    async void Firmware(object s,RoutedEventArgs e){
        var button=(Button)s;button.IsEnabled=false;
        Settings.Content="Reading firmware...";
        try{Settings.Content=Views.ToolkitView.HistoryTable(["Firmware setting","Value"],(await Task.Run(ReadFirmware)).Split('\n'),"   ");}
        catch(Exception ex){Settings.Content="Firmware provider unavailable. "+ex.Message;}
        finally{button.IsEnabled=true;}
    }
    static string ReadFirmware(){
        string maker=DeviceInfo.Current.Value.Item1.ToUpperInvariant();
        (string scope,string table,string key,string val)=maker switch{
            var m when m.Contains("LENOVO")=>(@"root\wmi","Lenovo_BiosSetting","CurrentSetting",""),
            var m when m.Contains("DELL")=>(@"root\dcim\sysman\biosattributes","EnumerationAttribute","AttributeName","CurrentValue"),
            var m when m.Contains("HP")||m.Contains("HEWLETT")=>(@"root\HP\InstrumentedBIOS","HP_BIOSSetting","Name","CurrentValue"),
            _=>("","","","")
        };
        if(table=="")return "No additional firmware provider for "+maker;
        using var query=new ManagementObjectSearcher(scope,"SELECT * FROM "+table);
        using var data=query.Get();
        List<string> values=[];
        foreach(ManagementObject row in data){
            string label=row[key]?.ToString()??"";
            if(!Regex.IsMatch(label.Split(',')[0],"(?i)power|thermal|battery|fan|performance|cooling|charging"))continue;
            values.Add(val==""?label.Replace(",","   "):label+"   "+row[val]);
        }
        return string.Join("\n",values.Order().DefaultIfEmpty("No compatible settings reported."));
    }
}
