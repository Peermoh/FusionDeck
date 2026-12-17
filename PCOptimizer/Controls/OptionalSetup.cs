using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;

namespace PCOptimizer.Controls;

public sealed class OptionalSetup : StackPanel
{
    internal record Package(string Name,string Url,string Hash,string Details,string[] Locations)
    {
        internal string? Installed => new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86}
            .Select(Environment.GetFolderPath).Where(Path.IsPathFullyQualified)
            .SelectMany(root=>Locations.Select(relative=>Path.Combine(root,relative))).FirstOrDefault(File.Exists);
        internal bool Matches(byte[] digest)=>Convert.ToHexString(digest)==Hash;
    }
    internal static readonly Package Lighting=new("OpenRGB",
        "https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.1/OpenRGB_1.1_Windows_64_8e16de2.msi",
        "A4CE48A5E1532750AD4F5248424D42F7F2C710775CEE88DB070CCDB63C549CAA",
        "Optional keyboard effects. Version 1.1 is an unsigned MSI. Its SHA-256 must match this release. Use the default Program Files folder.",
        [@"OpenRGB\OpenRGB.exe"]);
    public string Feature {get;set;}="";
    Package Target=>Feature switch {"RGB"=>Lighting,_=>throw new InvalidOperationException("Unknown feature")};
    public event EventHandler? Refreshed;
    static readonly SemaphoreSlim Gate=new(1,1);
    readonly Button install=new(),check=new(){Content="Check again"},cancel=new(){Content="Cancel download",Visibility=Visibility.Collapsed};
    readonly TextBlock note=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};
    CancellationTokenSource? active;
    public OptionalSetup(){
        var row=new WrapPanel();
        Children.Add(note);Children.Add(row);
        row.Children.Add(install);row.Children.Add(check);row.Children.Add(cancel);
        note.SetResourceReference(StyleProperty,"Sub");
        install.Click+=Install;check.Click+=(_,_)=>Refresh();cancel.Click+=(_,_)=>active?.Cancel();
        Loaded+=(_,_)=>{if(active==null)Refresh();};
    }
    void Refresh(string message=""){
        bool found=Target.Installed!=null;
        note.Text=message+(found?Target.Name+" detected.":Target.Details);
        install.Content="Install "+Target.Name+" interactively";
        install.Visibility=found?Visibility.Collapsed:Visibility.Visible;
        Refreshed?.Invoke(this,EventArgs.Empty);
    }
    async void Install(object sender,RoutedEventArgs e){
        var pkg=Target;
        if(pkg.Installed!=null){Refresh();return;}
        if(SkinDialog.Show(Window.GetWindow(this),pkg.Details+"\n\nDownload from "+new Uri(pkg.Url).Host+", verify the file and open setup? Review the installer before continuing.",
            "Install "+pkg.Name,MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        if(!Gate.Wait(0)){note.Text="Another setup is running. Try again when it finishes.";return;}
        using var cts=active=new CancellationTokenSource(TimeSpan.FromMinutes(10));
        install.IsEnabled=check.IsEnabled=false;
        cancel.Visibility=Visibility.Visible;
        string message="";
        DirectoryInfo? dir=null;
        try{
            dir=Directory.CreateTempSubdirectory("PCOptimizer-");
            var path=Path.Combine(dir.FullName,Path.GetFileName(pkg.Url));
            using var client=new HttpClient{Timeout=Timeout.InfiniteTimeSpan,MaxResponseContentBufferSize=100*1024*1024};
            note.Text="Downloading "+pkg.Name+" ...";
            var bytes=await client.GetByteArrayAsync(pkg.Url,cts.Token);
            note.Text="Checking SHA-256 ...";
            await File.WriteAllBytesAsync(path,bytes,cts.Token);
            await using var locked=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,81920,true);
            if(!pkg.Matches(await SHA256.HashDataAsync(locked,cts.Token)))throw new IOException("Unexpected installer checksum. Setup was blocked.");
            cts.Token.ThrowIfCancellationRequested();
            cancel.Visibility=Visibility.Collapsed;
            note.Text="Complete the setup window, then return here.";
            bool msi=path.EndsWith(".msi",StringComparison.OrdinalIgnoreCase);
            var start=new ProcessStartInfo(msi?Path.Combine(Environment.SystemDirectory,"msiexec.exe"):path){UseShellExecute=false,WorkingDirectory=dir.FullName};
            if(msi){start.ArgumentList.Add("/i");start.ArgumentList.Add(path);start.ArgumentList.Add("/norestart");}
            using var process=Process.Start(start)??throw new IOException("Cannot start setup.");
            await process.WaitForExitAsync();
            message=process.ExitCode switch {0=>pkg.Installed==null?"Setup ended. Check again after installation or restart. ":"",3010=>"Restart Windows to finish. ",1602=>"Setup cancelled. ",_=>"Setup returned "+process.ExitCode+". "};
        }catch(OperationCanceledException){message="Download cancelled or timed out. ";}
        catch(Exception ex){message=ex.Message+" ";}
        finally{
            try{if(dir!=null){File.Delete(Path.Combine(dir.FullName,Path.GetFileName(pkg.Url)));dir.Delete();}}catch{}
            active=null;Gate.Release();install.IsEnabled=check.IsEnabled=true;cancel.Visibility=Visibility.Collapsed;
            Refresh(message);
        }
    }
}
