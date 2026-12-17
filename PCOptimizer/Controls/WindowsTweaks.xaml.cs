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
        new("File details in folder tips", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced","FolderContentsInfoTip","On lets Explorer read folder contents for size and file details when you hover. Off reduces those requests on large or network folders.")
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
        foreach(var (name,page) in new (string,string)[]{
            ("App GPU & windowed games","display-advancedgraphics"),("Visual effects","easeofaccess-visualeffects"),
            ("Game Mode","gaming-gamemode"),("Captures","gaming-gamedvr"),("Startup apps","startupapps"),
            ("Background apps","appsfeatures"),("Indexing","search-windows"),("Update bandwidth","delivery-optimization-advanced"),
            ("Storage Sense","storagepolicies"),("Notifications","notifications"),("Power mode","powersleep")})
        {
            var info=page switch{
                "display-advancedgraphics"=>"Choose the graphics processor for an app. The discrete GPU can improve gaming at a battery cost.",
                "easeofaccess-visualeffects"=>"Reduce desktop animation and transparency to simplify transitions.",
                "gaming-gamemode"=>"Check whether Windows prioritizes detected games.",
                "gaming-gamedvr"=>"Adjust recording quality, audio and the background clip buffer.",
                "startupapps"=>"Stop optional apps launching at sign-in. Keep utilities you depend on.",
                "appsfeatures"=>"Review installed apps. Some provide background permissions under Advanced options.",
                "search-windows"=>"Exclude large folders to reduce indexing work. Searches there may take longer.",
                "delivery-optimization-advanced"=>"Limit Windows update transfers on shared connections. Updates can take longer.",
                "storagepolicies"=>"Schedule cleanup. Check Downloads and Recycle Bin retention before enabling.",
                "notifications"=>"Reduce popups and interruptions from selected apps.",
                _=>"Trade battery life and fan noise for performance, or choose Balanced."
            };
            var row=new StackPanel{Margin=new Thickness(0,0,0,10)};
            var button=new Button { Content=name, ToolTip=info,HorizontalAlignment=HorizontalAlignment.Left};
            PCOptimizer.Helpers.Icon.SetGlyph(button,"\uE8A7");
            row.Children.Add(button);
            row.Children.Add(new TextBlock{Text=info,TextWrapping=TextWrapping.Wrap,Style=(Style)FindResource("Sub")});
            button.Click+=(_,_)=>{
                try { Process.Start(new ProcessStartInfo("ms-settings:"+page){UseShellExecute=true}); }
                catch(Exception ex){Result.Text=ex.Message;}
            };
            Links.Children.Add(row);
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
        Details.Text=item.Description;
        Result.Text="";
        Enable.IsEnabled=Disable.IsEnabled=Undo.IsEnabled=UndoAll.IsEnabled=false;
        try
        {
            var backup=ReadBackup();
            UndoAll.IsEnabled=backup.Count>0;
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
        try
        {
            var backup=ReadBackup();
            if(backup.TryAdd(item.Value,Read(item)))SaveBackup(backup);
            Set(item,sender==Enable?1:0);
            Refresh(sender,e);
            Result.Text="Saved for this Windows user. Restart the game or sign out and back in for changes to take effect.";
        }
        catch(Exception ex){Refresh(sender,e);Result.Text=ex.Message;}
    }
    internal static void RestoreAll()=>RestoreBackup(true,null);
    private static void RestoreBackup(bool all,object? selected)
    {
        var backup=ReadBackup();
        foreach(var option in Options)
        {
            if(!all && !ReferenceEquals(option,selected))continue;
            if(!backup.TryGetValue(option.Value,out var original))continue;
            Set(option,original);
            backup.Remove(option.Value);
            SaveBackup(backup);
        }
    }
    private void Restore(object sender,RoutedEventArgs e)
    {
        bool all=sender==UndoAll;
        var question=all?"Restore every preference changed in Windows tweaks to its original value?":$"Restore the original preference for {Choice.SelectedItem}?";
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