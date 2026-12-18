using Microsoft.Win32;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;
using System;

namespace PCOptimizer.Controls;

public partial class WindowsTweaks
{
    const string PolicyRoot=@"SOFTWARE\Policies\Microsoft\Windows\";
    record Setting(string Title,string Key,string Value,string Glyph,string Help,Dictionary<int,string> Choices);
    const string Windowed="DirectXUserGlobalSettings", Quality="VideoEncodingBitrateMode";
    static bool IsText(string id)=>id==Windowed||IsExe(id);
    static bool Personal(string id)=>id==""||id==Quality||IsText(id);
    static readonly Setting[] Advanced=[
        new("App GPU",@"Software\Microsoft\DirectX\UserGpuPreferences","","\uE7F4",
            "Choose an executable and restart it after applying. High performance may use more battery. Windows and the app decide which GPUs are available.",
            new(){{0,"Windows decides"},{1,"Power saving"},{2,"High performance"}}),
        new("Windowed games",@"Software\Microsoft\DirectX\UserGpuPreferences",Windowed,"\uE7FC",
            "Optimize supported windowed and borderless games on Windows 11. Restart games after changing this. Auto HDR can keep optimizations enabled.",
            new(){{1,"Optimize windowed games"},{0,"Disable optimization"}}),
        new("Recording quality",@"Software\Microsoft\Windows\CurrentVersion\GameDVR",Quality,"\uE714",
            "High quality captures more detail using more disk space. Applies to new Game Bar recordings.",
            new(){{2,"Standard"},{1,"High"}}),
        new("Background apps",PolicyRoot+"AppPrivacy","LetAppsRunInBackground","\uE71D",
            "Restrict background activity for supported Windows apps. Messages and sync may be delayed. Desktop programs may continue running.",
            new(){{2,"Restrict background apps"}}),
        new("Indexing",PolicyRoot+"Windows Search","PreventIndexOnBattery","\uE721",
            "Pause search indexing on battery. New files may be missing from searches until you plug in.",
            new(){{1,"Pause on battery"}}),
        new("Update bandwidth",PolicyRoot+"DeliveryOptimization","DOMaxBackgroundDownloadBandwidth","\uE896",
            "Cap background Delivery Optimization downloads. Windows updates may take longer. Foreground downloads are separate.",
            new(){{256,"256 KB/s"},{512,"512 KB/s"},{1024,"1,024 KB/s"},{2048,"2,048 KB/s"},{4096,"4,096 KB/s"}}),
        new("Storage Sense",PolicyRoot+"StorageSense","AllowStorageSenseGlobal","\uEDA2",
            "Suspend automatic Storage Sense cleanup. No files are removed. Undo allows existing cleanup and retention rules to resume.",
            new(){{0,"Suspend cleanup"}})
    ];
    static readonly string AdvancedFile=Path.Combine(AppSettings.Folder,"advanced-tweaks.json");
    internal record Saved(string? Original,string Applied);
    static Dictionary<string,Saved> ReadAdvanced()=>new(File.Exists(AdvancedFile)?
        JsonSerializer.Deserialize<Dictionary<string,Saved>>(File.ReadAllText(AdvancedFile))??throw new InvalidDataException("Unreadable advanced backup."):
        new Dictionary<string,Saved>(),StringComparer.OrdinalIgnoreCase);
    static void Store(Dictionary<string,Saved> entries)
    {
        Directory.CreateDirectory(AppSettings.Folder);
        File.WriteAllText(AdvancedFile+".tmp",JsonSerializer.Serialize(entries));
        File.Move(AdvancedFile+".tmp",AdvancedFile,true);
    }
    static bool IsExe(string id)=>Path.IsPathFullyQualified(id)&&id.EndsWith(".exe",StringComparison.OrdinalIgnoreCase);
    static Setting Resolve(string id)=>IsExe(id)?Advanced[0]:Advanced.Skip(1).Single(x=>x.Value==id);
    static RegistryKey Hive(Setting s)=>Personal(s.Value)?Registry.CurrentUser:Registry.LocalMachine;
    static string? Current(string id)
    {
        var s=Resolve(id);
        using var key=Hive(s).OpenSubKey(s.Key);
        if(key?.GetValue(id,null,RegistryValueOptions.DoNotExpandEnvironmentNames)==null)return null;
        if(key.GetValueKind(id)!=(IsText(id)?RegistryValueKind.String:RegistryValueKind.DWord))
            throw new InvalidDataException("Unrecognized preference type.");
        return key.GetValue(id)?.ToString();
    }
    internal static string Graphics(string? previous,int value,string field="GpuPreference")
    {
        var parts=(previous??"").Split(';',StringSplitOptions.RemoveEmptyEntries)
            .Where(x=>!x.TrimStart().StartsWith(field+"=",StringComparison.OrdinalIgnoreCase));
        return string.Join(";",parts.Append($"{field}={value}"))+";";
    }
    static void WriteAdvanced(string id,string? expected,string? next)
    {
        var s=Resolve(id);
        if(Current(id)!=expected)throw new IOException("Setting changed elsewhere. Refresh before trying again.");
        using var key=Hive(s).CreateSubKey(s.Key);
        if(next==null)key.DeleteValue(id,false);
        else if(IsText(id))key.SetValue(id,next,RegistryValueKind.String);
        else if(int.TryParse(next,out var n)&&s.Choices.ContainsKey(n))key.SetValue(id,n,RegistryValueKind.DWord);
        else throw new InvalidDataException("Invalid restriction.");
        if(Current(id)!=next)throw new IOException("Windows did not confirm the stored preference.");
    }
    static void UndoEntry(Dictionary<string,Saved> entries,string id)
    {
        var s=Resolve(id);
        var saved=entries[id];
        if(!Personal(id)&&(saved.Original!=null||!s.Choices.Keys.Any(n=>saved.Applied==n.ToString())))
            throw new InvalidDataException("Unexpected policy backup.");
        if(Current(id)!=saved.Original)
        {
            CheckPolicy(s);
            WriteAdvanced(id,saved.Applied,saved.Original);
        }
        entries.Remove(id);
        Store(entries);
    }
    static void RestoreAdvanced()
    {
        var entries=ReadAdvanced();
        var errors=new List<string>();
        foreach(var id in entries.Keys.ToArray())
            try{UndoEntry(entries,id);}catch(Exception ex){errors.Add(id+" - "+ex.Message);}
        if(errors.Count>0)throw new IOException(string.Join("\n",errors));
    }
    Setting active=Advanced[0];
    string? Id=>active.Value==""?GpuApps.SelectedItem as string:active.Value;
    void InitAdvanced()
    {
        foreach(var s in Advanced)
        {
            var button=new Button{Content=s.Title,ToolTip=s.Help,Margin=new Thickness(0,2,6,2)};
            Helpers.Icon.SetGlyph(button,s.Glyph);
            button.Click+=(_,_)=>SelectSetting(s);
            Links.Children.Add(button);
        }
        Helpers.Icon.SetGlyph(SaveAdvancedButton,"\uE73E");
        Helpers.Icon.SetGlyph(UndoAdvanced,"\uE7A7");
        SelectSetting(active);
    }
    void SelectSetting(Setting s)
    {
        active=s;
        Explanation.Text=s.Title+"  /  "+(Personal(s.Value)?"Current user":"All users / PC-wide policy")+"\n"+s.Help;
        GpuRow.Visibility=s.Value==""?Visibility.Visible:Visibility.Collapsed;
        Values.ItemsSource=s.Choices.Values.ToArray();
        Values.SelectedIndex=0;
        RefreshAdvanced();
    }
    void PickGpu(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Filter="Application (*.exe)|*.exe",CheckFileExists=true};
        if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
        if(!GpuApps.Items.Contains(dialog.FileName))GpuApps.Items.Add(dialog.FileName);
        GpuApps.SelectedItem=dialog.FileName;
    }
    void GpuChanged(object sender,SelectionChangedEventArgs e)=>RefreshAdvanced();
    static void CheckPolicy(Setting s)
    {
        if(s.Value==Windowed&&!OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))throw new IOException("Requires Windows 11 22H2 or later.");
        if(Personal(s.Value))return;
        var sku=Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion","EditionID",null) as string;
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19041)||sku==null||
           !new[]{"Professional","Education","Enterprise","IoTEnterprise"}.Any(x=>sku.StartsWith(x,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("This control requires a supported Pro, Education or Enterprise edition of Windows.");
        if(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\PolicyManager\current\device\"+Path.GetFileName(s.Key),s.Value,null)!=null)
            throw new IOException("A device policy already controls this setting.");
    }
    static void CheckOwnership(string id,string? current,Saved? saved)
    {
        if(saved==null&&current!=null&&!Personal(id))throw new IOException("Existing PC policy. Read only.");
        if(saved!=null&&saved.Applied!=current&&current!=saved.Original)
            throw new IOException("Changed outside FusionDeck. Kept unchanged.");
    }
    void RefreshAdvanced()
    {
        if(AdvancedResult==null||Values.ItemsSource==null)return;
        AdvancedState.Text="";
        AdvancedResult.Text="";
        SaveAdvancedButton.IsEnabled=UndoAdvanced.IsEnabled=false;
        try
        {
            var entries=ReadAdvanced();
            foreach(var app in entries.Keys.Where(IsExe))
                if(!GpuApps.Items.Contains(app))GpuApps.Items.Add(app);
            if(Id is not string id){AdvancedState.Text="Choose an application to see its graphics preference.";return;}
            var current=Current(id);
            var field=id==Windowed?"SwapEffectUpgradeEnable":"GpuPreference";
            var value=IsText(id)?current?.Split(';').FirstOrDefault(x=>x.StartsWith(field+"=",StringComparison.OrdinalIgnoreCase))?.Split('=').Last():current;
            var label=int.TryParse(value,out var n)?active.Choices.GetValueOrDefault(n,value):value;
            if(active.Choices.Values.Contains(label??""))Values.SelectedItem=label;
            AdvancedState.Text="Stored preference / "+(label??"Windows default")+(IsExe(id)?"\n"+id:"");
            entries.TryGetValue(id,out var saved);
            CheckOwnership(id,current,saved);
            CheckPolicy(active);
            UndoAdvanced.IsEnabled=saved!=null;
            SaveAdvancedButton.IsEnabled=true;
        }
        catch(Exception ex){AdvancedResult.Text=ex.Message;}
    }
    void ChangeAdvanced(object sender,RoutedEventArgs e)
    {
        if(Id is not string id||Values.SelectedIndex<0)return;
        var undo=sender==UndoAdvanced;
        try
        {
            var option=active.Choices.ElementAt(Values.SelectedIndex);
            string action=undo?"Restore original setting":option.Value;
            var current=Current(id);
            if(SkinDialog.Show(Window.GetWindow(this),$"{action}?\n\n{Explanation.Text}"+(IsExe(id)?"\n"+id:"\nWindows may need a restart."),
                "Windows tweaks",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            var entries=ReadAdvanced();
            entries.TryGetValue(id,out var saved);
            CheckOwnership(id,current,saved);
            if(undo)UndoEntry(entries,id);
            else
            {
                CheckPolicy(active);
                if(id==Quality&&current!=null&&current is not ("1" or "2"))throw new IOException("Unknown recording quality. Kept unchanged.");
                var next=IsText(id)?Graphics(current,option.Key,id==Windowed?"SwapEffectUpgradeEnable":"GpuPreference"):option.Key.ToString();
                if(next==current){AdvancedResult.Text="Already set.";return;}
                entries[id]=new(saved==null?current:saved.Original,next);
                Store(entries);
                try{WriteAdvanced(id,current,next);}
                catch
                {
                    if(Current(id)==current)
                    {
                        if(saved==null)entries.Remove(id);else entries[id]=saved;
                        Store(entries);
                    }
                    throw;
                }
            }
            Refresh(sender,e);
            AdvancedResult.Text="Preference saved. Restart the app or Windows if needed.";
        }
        catch(Exception ex){Refresh(sender,e);AdvancedResult.Text=ex.Message;}
    }
}
