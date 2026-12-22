using Microsoft.Win32;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
using PCOptimizer.Services;

namespace PCOptimizer.Controls;

public partial class WindowsTweaks : UserControl
{
    private record Option(string Name, string Key, string Value, string Description){public override string ToString()=>Name;}
    private static readonly Option[] Options =
    {
        new("Transparency effects", @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency","On lets supported windows show translucent backgrounds. Off uses solid colors and can reduce visual effects work. This does not change game graphics."),
        new("Game Mode", @"Software\Microsoft\GameBar","AutoGameModeEnabled","On asks Windows to prioritize gaming when it recognizes a game. Off uses normal scheduling. Compare frame times with the same game and settings."),
        new("Background game recording", @"Software\Microsoft\Windows\CurrentVersion\GameDVR","HistoricalCaptureEnabled","On keeps a recent gameplay buffer when supported, using encoding and storage resources. Off stops retrospective clips. Manual recording is separate."),
        new("Taskbar animations", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced","TaskbarAnimations","On animates taskbar changes. Off can make navigation feel faster without changing CPU or GPU speed. Some Windows builds ignore this setting."),
        new("Icons instead of thumbnails", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced","IconsOnly","On replaces thumbnail previews with file icons. Large photo folders may open faster. Off allows image previews again."),
        new("File details in folder tips", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced","FolderContentsInfoTip","On lets Explorer read folder contents for size and file details when you hover. Off reduces those requests on large or network folders."),
        new("Game recording audio", @"Software\Microsoft\Windows\CurrentVersion\GameDVR","AudioCaptureEnabled","Include audio in game recordings. Turning this off makes new clips silent. Restart Game Bar after a change."),
        new("Notification banners", @"Software\Microsoft\Windows\CurrentVersion\PushNotifications","ToastEnabled","Allow Windows toast notifications for this user. Turning this off can hide reminders. Apps with their own popups can still show them. Sign out and back in if needed.")
    };
    private static readonly string Backup=Path.Combine(AppSettings.Folder,"windows-tweaks.json");
    private static Dictionary<string,int?> ReadBackup() =>
        File.Exists(Backup) ? JsonSerializer.Deserialize<Dictionary<string,int?>>(File.ReadAllText(Backup))
            ?? throw new InvalidDataException("Unreadable tweaks backup.") : new();
    private static void SaveBackup(Dictionary<string,int?> data)
    {
        Directory.CreateDirectory(AppSettings.Folder);
        File.WriteAllText(Backup+".tmp",JsonSerializer.Serialize(data));
        File.Move(Backup+".tmp",Backup,true);
    }
    public WindowsTweaks()
    {
        InitializeComponent();
        Choice.ItemsSource=Options;
        Choice.SelectedIndex=0;
        Loaded+=Refresh;
        foreach(var (label,icon) in new[]{("Startup apps","\uE768"),("Power mode","\uE945")}){
            var shortcut=new Button{Content=label,Margin=new Thickness(0,2,6,2)};
            Helpers.Icon.SetGlyph(shortcut,icon);
            shortcut.Click+=(_,_)=>{
                if(label=="Startup apps")Helpers.Jump.To(FeatureIndex.All.First(x=>x.Title=="Startup apps"));
                else Helpers.Jump.To(new Feature("Power mode","performance",null,"Windows power mode","\uE945"));
            };
            Quick.Children.Add(shortcut);
        }
    }
    static string GlyphOf(Option o)=>o.Name switch{
        "Transparency effects"=>"\uE790","Game Mode"=>"\uE7FC","Background game recording"=>"\uE714",
        "Taskbar animations"=>"\uE8A5","Icons instead of thumbnails"=>"\uE8B9","File details in folder tips"=>"\uE8B7",
        "Game recording audio"=>"\uE767","Notification banners"=>"\uEA8F",_=>"\uE713"};
    internal static void Titles(Grid host,string left,string right){
        host.Children.Clear();
        var d=new DockPanel{Margin=new Thickness(4,0,4,0)};
        var r=Helpers.ListUi.ColumnTitle(right);DockPanel.SetDock(r,Dock.Right);d.Children.Add(r);
        d.Children.Add(Helpers.ListUi.ColumnTitle(left));
        host.Children.Add(d);
    }
    void DrawSwitches(){
        SwitchRows.Children.Clear();
        Titles(SwitchTitles,"Setting","State  ·  switch  ·  undo");
        Dictionary<string,int?> saved;
        try{saved=ReadBackup();}catch{saved=new();}
        foreach(var option in Options){
            var controls=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            var toggle=new CheckBox{Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center,MinWidth=78};
            System.Windows.Automation.AutomationProperties.SetName(toggle,option.Name);
            var undo=new Button{Content="Undo",VerticalAlignment=VerticalAlignment.Center,IsEnabled=false,Margin=new Thickness(0)};
            Helpers.Icon.SetGlyph(undo,"\uE7A7");
            controls.Children.Add(toggle);controls.Children.Add(undo);
            var text=RowParts.TitleBlock(option.Name,option.Description.Split(". ")[0].TrimEnd('.')+".",option.Description);
            var description=(TextBlock)text.Children[1];
            UIElement pill;Helpers.ListUi.Tone mark=Helpers.ListUi.Tone.Neutral;
            try{
                int? original=Read(option);
                bool ours=saved.ContainsKey(option.Value);
                undo.IsEnabled=ours;
                toggle.IsChecked=original==1;
                toggle.Content=original switch{1=>"On",0=>"Off",_=>"Default"};
                // Changed from the Windows default = a stored value. Green when set (by you or here), grey when untouched.
                if(original==null)pill=Helpers.ListUi.Pill("Default");
                else{mark=Helpers.ListUi.Tone.Good;pill=Helpers.ListUi.Pill((original==1?"On":"Off")+"  ·  Changed ✓",Helpers.ListUi.Tone.Good);}
                if(pill is FrameworkElement pf)pf.ToolTip=original==null?"No preference is stored – Windows decides.":ours?"Changed with FusionDeck. Undo puts back the earlier value.":"A preference is stored for this user (set in Windows Settings or by another app).";
                toggle.Click+=(_,e)=>{
                    bool turnOn=toggle.IsChecked==true;
                    toggle.IsChecked=original==1;
                    Choice.SelectedItem=option;
                    if(original==null){
                        var answer=SkinDialog.Show(Window.GetWindow(this),"Windows has no stored preference for "+option.Name+".\n\nYes turns it on. No turns it off. Cancel leaves the Windows default.","Choose preference",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
                        if(answer==MessageBoxResult.Cancel||answer==MessageBoxResult.None)return;
                        turnOn=answer==MessageBoxResult.Yes;
                        StoreChoice(option,turnOn,e);
                    }else Apply(turnOn?Enable:Disable,e);
                    DrawSwitches();
                };
                undo.Click+=(_,e)=>{Choice.SelectedItem=option;Restore(Undo,e);};
            }catch(Exception ex){
                toggle.IsEnabled=false;toggle.Content="Unavailable";
                description.Text=ex.Message;mark=Helpers.ListUi.Tone.Warn;
                pill=Helpers.ListUi.Pill("Can't read",Helpers.ListUi.Tone.Warn);
            }
            var icon=RowParts.GlyphTile(GlyphOf(option),mark==Helpers.ListUi.Tone.Good?Helpers.ListUi.Tone.Good:Helpers.ListUi.Tone.Accent);
            SwitchRows.Children.Add(RowParts.Row(icon,text,pill,controls,mark,!toggle.IsEnabled));
        }
    }
    private static int? Read(Option item)
    {
        using var key=Registry.CurrentUser.OpenSubKey(item.Key);
        var value=key?.GetValue(item.Value);
        if(value==null)return null;
        if(value is int n && n is 0 or 1)return n;
        throw new InvalidDataException("Unrecognized Windows setting value.");
    }
    private void Changed(object sender,SelectionChangedEventArgs e)=>Refresh(sender,e);
    private void Refresh(object sender,RoutedEventArgs e)
    {
        if(Choice.SelectedItem is not Option item)return;
        if(SwitchRows!=null){DrawSwitches();DrawAdvanced();}
        Details.Text=item.Description;
        Result.Text="";
        Enable.IsEnabled=Disable.IsEnabled=Undo.IsEnabled=UndoAll.IsEnabled=false;
        try
        {
            var backup=ReadBackup();
            UndoAll.IsEnabled=backup.Count>0||ReadAdvanced().Count>0;
            int? value=Read(item);
            State.Text=value switch {0=>"Stored preference · Off",1=>"Stored preference · On",_=>"Windows default · No explicit preference"};
            Enable.IsEnabled=value!=1;
            Disable.IsEnabled=value!=0;
            Undo.IsEnabled=backup.ContainsKey(item.Value);
        }
        catch(Exception ex){State.Text=ex.Message;}
    }
    private static void Set(Option item,int? value)
    {
        using var key=Registry.CurrentUser.CreateSubKey(item.Key);
        if(value.HasValue)key.SetValue(item.Value,value.Value,RegistryValueKind.DWord);
        else key.DeleteValue(item.Value,false);
        if(Read(item)!=value)throw new IOException("Windows did not confirm the new preference.");
        ActivityLog.Add("Windows tweaks",item.Name+" · "+(value?.ToString()??"Default"));
    }
    private void Apply(object sender,RoutedEventArgs e)
    {
        if(Choice.SelectedItem is not Option item)return;
        if(SkinDialog.Show(Window.GetWindow(this),$"Turn {(sender==Enable?"on":"off")} {item.Name}?","Windows tweaks",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        StoreChoice(item,sender==Enable,e);
    }
    void StoreChoice(Option item,bool turnOn,RoutedEventArgs e){
        try
        {
            var backup=ReadBackup();
            if(backup.TryAdd(item.Value,Read(item)))SaveBackup(backup);
            Set(item,turnOn?1:0);
            Refresh(this,e);
            Result.Text="Saved for this Windows user. Restart the game or sign out and back in for changes to take effect.";
        }
        catch(Exception ex){Refresh(this,e);Result.Text=ex.Message;}
    }
    internal static IEnumerable<(string Title,Action Undo)> UndoList()
    {
        var saved=ReadBackup();
        foreach(var o in Options)
            if(saved.ContainsKey(o.Value))yield return (o.Name,()=>RestoreBackup(false,o));
        foreach(var id in ReadAdvanced().Keys)
            yield return (Resolve(id).Title+(IsExe(id)?"   "+id:""),()=>UndoEntry(ReadAdvanced(),id));
    }
    internal static void RestoreAll()=>RestoreBackup(true,null);
    private static void RestoreBackup(bool all,object? selected)
    {
        Exception? failed=null;
        if(all)try{RestoreAdvanced();}catch(Exception ex){failed=ex;}
        var backup=ReadBackup();
        foreach(var option in Options)
        {
            if(!all && !ReferenceEquals(option,selected))continue;
            if(!backup.TryGetValue(option.Value,out var original))continue;
            Set(option,original);
            backup.Remove(option.Value);
            SaveBackup(backup);
        }
        if(failed!=null)throw new IOException(failed.Message,failed);
    }
    private void Restore(object sender,RoutedEventArgs e)
    {
        bool all=sender==UndoAll;
        var question=all?"Restore all backed-up Windows tweaks, including per-app graphics preferences and PC-wide restrictions? Restoring Storage Sense can resume automatic cleanup under your previous rules.":$"Restore the original preference for {Choice.SelectedItem}?";
        if(SkinDialog.Show(Window.GetWindow(this),question,"Restore Windows tweaks",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try
        {
            RestoreBackup(all,Choice.SelectedItem);
            Refresh(sender,e);
            Result.Text="Original preference restored. Sign out and back in if needed.";
        }
        catch(Exception ex){Refresh(sender,e);Result.Text="Restore incomplete. "+ex.Message;}
    }
}