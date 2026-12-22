using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Helpers;
using PCOptimizer.Services;
using Tone=PCOptimizer.Helpers.ListUi.Tone;

namespace PCOptimizer.Views;

/// <summary>USB monitor: drives with a letter, "Safely eject" and "What's using it?" with a guarded "Stop process".</summary>
internal sealed partial class ToolkitView
{
    readonly Dictionary<string,StackPanel> usbUsers=new();
    static string Size(long bytes)=>bytes>=1L<<40?$"{bytes/(double)(1L<<40):0.0} TB":bytes>=1L<<30?$"{bytes/(double)(1L<<30):0.0} GB":$"{bytes/(double)(1L<<20):0} MB";

    async Task UsbDrivesCard()
    {
        var drives=await Task.Run(UsbDrives.List);
        usbUsers.Clear();
        if(drives.Count==0){Card("USB drives","No USB or removable drive with a drive letter is connected.");return;}
        var host=new StackPanel();
        host.Children.Add(FlagTable(["Drive","Space","Actions"],[42,22,36],drives.Select(d=>{
            var who=new DockPanel();
            var icon=new TextBlock{Text="\uE88E",FontSize=20,Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center};
            icon.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont");icon.SetResourceReference(TextBlock.ForegroundProperty,"AccentLightBrush");
            DockPanel.SetDock(icon,Dock.Left);who.Children.Add(icon);
            who.Children.Add(Stacked($"{d.Letter}  {(d.Label.Length>0?d.Label:"USB drive")}",(d.Model.Length>0?d.Model+" · ":"")+d.Format+(d.Usb?" · USB":" · removable")));
            bool low=d.Size>0&&d.Free<d.Size/20;
            var space=Stacked($"{Size(d.Free)} free",$"of {Size(d.Size)}",low?"WarnBrush":"TextBrush");
            var act=new WrapPanel();
            ButtonFor(act,"Safely eject",async ()=>{
                if(!AskQuestion($"Safely eject {d.Letter} ({(d.Label.Length>0?d.Label:"USB drive")})?\n\nClose files on it first. Windows refuses if something is still using the drive."))return;
                var refused=await Task.Run(()=>UsbDrives.Eject(d));
                if(refused==null){status.Text=$"{d.Letter} can be unplugged now.";ActivityLog.Add("USB","Ejected "+d.Letter);await Refresh();return;}
                status.Text=refused;
                await ShowUsbUsers(d,refused);
            },"\uE7E8");
            ButtonFor(act,"What's using it?",()=>ShowUsbUsers(d,null),"\uE721");
            var cell=new StackPanel();cell.Children.Add(act);
            var users=new StackPanel();usbUsers[d.Letter]=users;cell.Children.Add(users);
            return (new object[]{who,space,cell},low?(Tone?)Tone.Warn:null,"");
        })));
        Card("USB drives","Eject before unplugging to avoid losing data.",host,help:"Safely eject asks Windows to stop the drive, exactly like the taskbar icon. If Windows refuses, its reason is shown with the programs FusionDeck could find using the drive. Detection is partial: it finds programs started from the drive and programs with one of its first 4,000 files open. A program that only has a folder open (for example a File Explorer window) may not be listed; close those windows yourself.");
    }

    async Task ShowUsbUsers(UsbDrives.Drive d,string? refused)
    {
        if(!usbUsers.TryGetValue(d.Letter,out var panel))return;
        panel.Children.Clear();
        panel.Children.Add(Secondary("Checking which programs use "+d.Letter+"…"));
        var (users,checkedFiles)=await Task.Run(()=>UsbDrives.Users(d));
        panel.Children.Clear();
        if(refused!=null)panel.Children.Add(Label(refused,"WarnBrush"));
        if(users.Count==0)
        {
            panel.Children.Add(Secondary($"No program found. Checked programs started from {d.Letter} and {checkedFiles:N0} files. A File Explorer window showing the drive, or an antivirus scan, can also block ejecting."));
            return;
        }
        foreach(var u in users)
        {
            var row=new DockPanel{Margin=new Thickness(0,6,0,0)};
            var act=new WrapPanel();DockPanel.SetDock(act,Dock.Right);
            if(u.Name.Equals("explorer",StringComparison.OrdinalIgnoreCase)&&u.AppType!=UsbDrives.RmCritical)
                ButtonFor(act,"Restart Explorer",async ()=>{
                    if(!AskQuestion("Restart Windows Explorer?\n\nThe taskbar and all File Explorer windows close for a few seconds and come back. Unsaved work in other apps is not affected."))return;
                    await UsbDrives.RestartExplorer();ActivityLog.Add("USB","Restarted Explorer to release "+d.Letter);
                    status.Text="Explorer restarted. Try ejecting again.";
                },"\uE72C");
            else if(UsbDrives.IsProtected(u))
                act.Children.Add(StatePill(GlyphLock,"Windows process · not stopped",Tone.Neutral,11.5));
            else
                ButtonFor(act,"Stop process",async ()=>{
                    if(!AskQuestion($"Stop {u.Display} (process {u.Pid})?\n\nUnsaved work in this program will be lost. Closing it normally is safer if you can."))return;
                    try{await Task.Run(()=>UsbDrives.Stop(u));ActivityLog.Add("USB",$"Stopped {u.Display} ({u.Pid}) using {d.Letter}");status.Text=$"{u.Display} stopped.";}
                    catch(Exception ex){status.Text="Not stopped. "+ex.Message;}
                    await ShowUsbUsers(d,null);
                },"\uE71A");
            row.Children.Add(act);
            row.Children.Add(Stacked($"{u.Display}  ·  PID {u.Pid}",u.How+(u.Path.Length>0?"  ·  "+u.Path:"")));
            panel.Children.Add(row);
        }
        panel.Children.Add(Secondary($"Checked programs started from {d.Letter} and {checkedFiles:N0} files. Other programs may still be using the drive."));
    }
}
