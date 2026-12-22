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
    // ---- rows -------------------------------------------------------------------------------------------------
    string? gpuApp;
    readonly List<string> gpuApps=new();
    static string Explain(Setting s)=>s.Title+"  /  "+(Personal(s.Value)?"Current user":"All users / PC-wide policy")+"\n"+s.Help;
    static bool IsSwitch(Setting s)=>s.Choices.Count==1||s.Choices.Keys.OrderBy(k=>k).SequenceEqual(new[]{0,1});
    static string? ValueOf(string id,string? current)
    {
        var field=id==Windowed?"SwapEffectUpgradeEnable":"GpuPreference";
        return IsText(id)?current?.Split(';').FirstOrDefault(x=>x.StartsWith(field+"=",StringComparison.OrdinalIgnoreCase))?.Split('=').Last():current;
    }
    void DrawAdvanced()
    {
        if(AdvancedRows==null)return;
        Titles(AdvancedTitles,"Control","State  ·  change  ·  undo");
        AdvancedRows.Children.Clear();
        Dictionary<string,Saved> entries;
        try{entries=ReadAdvanced();}
        catch(Exception ex){AdvancedResult.Text=ex.Message;entries=new(StringComparer.OrdinalIgnoreCase);}
        foreach(var app in entries.Keys.Where(IsExe))
            if(!gpuApps.Contains(app,StringComparer.OrdinalIgnoreCase))gpuApps.Add(app);
        foreach(var s in Advanced)AdvancedRows.Children.Add(AdvancedRow(s,entries));
    }
    Border AdvancedRow(Setting s,Dictionary<string,Saved> entries)
    {
        var good=Helpers.ListUi.Tone.Good;
        string? id=s.Value==""?gpuApp:s.Value;
        bool single=s.Choices.Count==1;
        var text=RowParts.TitleBlock(single?s.Title+"  ·  "+s.Choices.Values.First():s.Title,s.Help.Split(". ")[0].TrimEnd('.')+".",s.Help);
        var scope=Helpers.ListUi.Pill(Personal(s.Value)?"This user":"PC-wide policy",Personal(s.Value)?Helpers.ListUi.Tone.Neutral:Helpers.ListUi.Tone.Accent,11.5);
        scope.Margin=new Thickness(0,5,0,0);scope.Padding=new Thickness(8,1,8,2);
        text.Children.Add(scope);
        if(s.Value=="")
        {
            var pickRow=new WrapPanel{Margin=new Thickness(0,6,0,0)};
            var pick=new Button{Content="Choose app…",Margin=new Thickness(0,0,6,0)};
            Helpers.Icon.SetGlyph(pick,"\uE8E5");
            pick.Click+=PickGpu;
            var apps=new ComboBox{MinWidth=200,MaxWidth=320,VerticalAlignment=VerticalAlignment.Center};
            foreach(var app in gpuApps)apps.Items.Add(new ComboBoxItem{Content=Path.GetFileName(app),Tag=app,ToolTip=app});
            apps.SelectedItem=apps.Items.OfType<ComboBoxItem>().FirstOrDefault(i=>string.Equals(i.Tag as string,gpuApp,StringComparison.OrdinalIgnoreCase));
            apps.SelectionChanged+=(_,_)=>{gpuApp=(apps.SelectedItem as ComboBoxItem)?.Tag as string;DrawAdvanced();};
            System.Windows.Automation.AutomationProperties.SetName(apps,"Application for graphics preference");
            pickRow.Children.Add(pick);if(gpuApps.Count>0)pickRow.Children.Add(apps);
            text.Children.Add(pickRow);
        }
        var controls=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        var undo=new Button{Content="Undo",IsEnabled=false,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0)};
        Helpers.Icon.SetGlyph(undo,"\uE7A7");
        UIElement pill=Helpers.ListUi.Pill("Windows default");
        var mark=Helpers.ListUi.Tone.Neutral;
        string? unsupported=null,problem=null;
        string? value=null;Saved? saved=null;
        try
        {
            try{CheckPolicy(s);}catch(Exception ex){unsupported=ex.Message;}
            if(id==null)pill=Helpers.ListUi.Pill("Choose an app");
            else
            {
                var current=Current(id);
                value=ValueOf(id,current);
                var label=int.TryParse(value,out var n)?s.Choices.GetValueOrDefault(n,value):value;
                entries.TryGetValue(id,out saved);
                if(saved!=null&&current==saved.Applied){mark=good;pill=Helpers.ListUi.Pill((label??"Windows default")+"  ·  Set by you ✓",good);}
                else if(saved!=null&&current==saved.Original)pill=Helpers.ListUi.Pill("Back to default (changed elsewhere)");
                else if(label!=null){mark=Helpers.ListUi.Tone.Accent;pill=Helpers.ListUi.Pill(label+"  ·  set elsewhere",Helpers.ListUi.Tone.Accent);}
                if(IsExe(id))((Border)pill).ToolTip=id;
                CheckOwnership(id,current,saved);
            }
        }
        catch(Exception ex){problem=ex.Message;}
        bool usable=id!=null&&unsupported==null&&problem==null;
        if(IsSwitch(s))
        {
            int onKey=single?s.Choices.Keys.First():1;
            bool on=value==onKey.ToString();
            var toggle=new CheckBox{IsChecked=on,Content=value==null&&!single?"Default":on?"On":"Off",MinWidth=78,Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center,IsEnabled=usable};
            System.Windows.Automation.AutomationProperties.SetName(toggle,s.Title);
            toggle.Click+=(_,e)=>{
                bool turnOn=toggle.IsChecked==true;
                toggle.IsChecked=on;
                if(id==null)return;
                if(turnOn)ApplyAdvanced(s,id,onKey,e);
                else if(!single)ApplyAdvanced(s,id,0,e);
                else if(saved!=null)UndoAdvancedRow(s,id,e);
                else AdvancedResult.Text=s.Title+" was not set by FusionDeck, so it is left as it is.";
            };
            controls.Children.Add(toggle);
        }
        else
        {
            var values=new ComboBox{Width=150,Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center,IsEnabled=usable,ItemsSource=s.Choices.Values.ToArray()};
            System.Windows.Automation.AutomationProperties.SetName(values,s.Title);
            values.SelectedItem=int.TryParse(value,out var k)&&s.Choices.TryGetValue(k,out var l)?l:s.Choices.Values.First();
            var apply=new Button{Content="Apply",IsEnabled=usable,Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center};
            Helpers.Icon.SetGlyph(apply,"\uE73E");
            apply.Click+=(_,e)=>{if(id!=null&&values.SelectedIndex>=0)ApplyAdvanced(s,id,s.Choices.ElementAt(values.SelectedIndex).Key,e);};
            controls.Children.Add(values);controls.Children.Add(apply);
        }
        undo.IsEnabled=usable&&saved!=null;
        undo.Click+=(_,e)=>{if(id!=null)UndoAdvancedRow(s,id,e);};
        controls.Children.Add(undo);
        if(unsupported!=null){text.Children.Add(RowParts.Note(unsupported,Helpers.ListUi.Tone.Warn,"\uE7BA"));pill=Helpers.ListUi.Pill("Not supported here");mark=Helpers.ListUi.Tone.Neutral;}
        else if(problem!=null){text.Children.Add(RowParts.Note(problem,Helpers.ListUi.Tone.Warn,"\uE7BA"));mark=Helpers.ListUi.Tone.Warn;}
        var icon=RowParts.GlyphTile(s.Glyph,mark==good?good:unsupported!=null?Helpers.ListUi.Tone.Neutral:Helpers.ListUi.Tone.Accent);
        return RowParts.Row(icon,text,pill,controls,mark,unsupported!=null);
    }
    void PickGpu(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Filter="Application (*.exe)|*.exe",CheckFileExists=true};
        if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
        if(!gpuApps.Contains(dialog.FileName,StringComparer.OrdinalIgnoreCase))gpuApps.Add(dialog.FileName);
        gpuApp=dialog.FileName;
        DrawAdvanced();
    }
    static void CheckPolicy(Setting s)
    {
        if(s.Value==Windowed&&!OperatingSystem.IsWindowsVersionAtLeast(10,0,22621))
            throw new IOException("Needs Windows 11 22H2 or later – this PC runs "+RowParts.WindowsName()+".");
        if(Personal(s.Value))return;
        var sku=Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion","EditionID",null) as string;
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19041))
            throw new IOException("Needs Windows 10 version 2004 or later – this PC runs "+RowParts.WindowsName()+".");
        if(sku==null||!new[]{"Professional","Education","Enterprise","IoTEnterprise"}.Any(x=>sku.StartsWith(x,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Needs Windows Pro, Education or Enterprise – this PC runs "+RowParts.WindowsName()+". Windows Home ignores this policy.");
        if(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\PolicyManager\current\device\"+Path.GetFileName(s.Key),s.Value,null)!=null)
            throw new IOException("A device policy (work or school management) already controls this setting on this PC.");
    }
    static void CheckOwnership(string id,string? current,Saved? saved)
    {
        if(saved==null&&current!=null&&!Personal(id))throw new IOException("Existing PC policy. Read only.");
        if(saved!=null&&saved.Applied!=current&&current!=saved.Original)
            throw new IOException("Changed outside FusionDeck. Kept unchanged.");
    }
    void ApplyAdvanced(Setting s,string id,int key,RoutedEventArgs e)
    {
        try
        {
            var current=Current(id);
            if(SkinDialog.Show(Window.GetWindow(this),$"{s.Choices[key]}?\n\n{Explain(s)}"+(IsExe(id)?"\n"+id:"\nWindows may need a restart."),
                "Windows tweaks",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            var entries=ReadAdvanced();
            entries.TryGetValue(id,out var saved);
            CheckOwnership(id,current,saved);
            CheckPolicy(s);
            if(id==Quality&&current!=null&&current is not ("1" or "2"))throw new IOException("Unknown recording quality. Kept unchanged.");
            var next=IsText(id)?Graphics(current,key,id==Windowed?"SwapEffectUpgradeEnable":"GpuPreference"):key.ToString();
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
            Refresh(this,e);
            AdvancedResult.Text=s.Title+": preference saved. Restart the app or Windows if needed.";
        }
        catch(Exception ex){Refresh(this,e);AdvancedResult.Text=ex.Message;}
    }
    void UndoAdvancedRow(Setting s,string id,RoutedEventArgs e)
    {
        try
        {
            var current=Current(id);
            if(SkinDialog.Show(Window.GetWindow(this),$"Restore original setting?\n\n{Explain(s)}"+(IsExe(id)?"\n"+id:"\nWindows may need a restart."),
                "Windows tweaks",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            var entries=ReadAdvanced();
            entries.TryGetValue(id,out var saved);
            CheckOwnership(id,current,saved);
            UndoEntry(entries,id);
            Refresh(this,e);
            AdvancedResult.Text=s.Title+": original setting restored. Restart the app or Windows if needed.";
        }
        catch(Exception ex){Refresh(this,e);AdvancedResult.Text=ex.Message;}
    }
}
