using System.Management;
using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;
using PCOptimizer.Windows;

namespace PCOptimizer.Controls;

/// <summary>
/// ASUS background services that can take over the same firmware controls FusionDeck uses (performance mode,
/// fans, lighting, undervolt). Each can be stopped or started here. Stopping is temporary: the startup type is
/// not changed, so Windows starts them again at the next restart. "Start again" restarts only the services
/// FusionDeck stopped.
/// </summary>
public sealed class AsusServicesPanel : Border
{
    record Known(string Name,string What,string Note);
    // Public Windows service names used by ASUS software; the note says what stops working while it is stopped.
    static readonly Known[] Catalog=
    [
        new("ArmouryCrateService","Armoury Crate Service","Armoury Crate app stops working. Often fights other tools over modes and fans."),
        new("ArmouryCrateControlInterface","Armoury Crate Control Interface","Used by Armoury Crate to change firmware settings."),
        new("AsusAppService","ASUS App Service","Helper for MyASUS and Armoury Crate."),
        new("ASUSOptimization","ASUS Optimization","Handles Fn hotkeys (including Fn+F5) and some power settings. Fn keys may stop working while stopped."),
        new("ASUSSoftwareManager","ASUS Software Manager","Updates ASUS apps in the background."),
        new("ASUSSwitch","ASUS Switch","MyASUS device switching."),
        new("ASUSSystemAnalysis","ASUS System Analysis","MyASUS diagnostics."),
        new("ASUSSystemDiagnosis","ASUS System Diagnosis","MyASUS diagnostics."),
        new("ASUSLinkNear","ASUS Link Near","MyASUS phone link."),
        new("ASUSLinkRemote","ASUS Link Remote","MyASUS phone link."),
        new("AsusCertService","ASUS Certificate Service","Certificate helper for ASUS apps."),
        new("LightingService","ASUS Aura lighting","Aura keyboard lighting from Armoury Crate stops. Can block Dynamic Lighting and OpenRGB."),
        new("AsusFanControlService","ASUS Fan Control","ASUS fan profiles. Can override FusionDeck fan curves."),
        new("ROGLiveService","ROG Live Service","Armoury Crate live features."),
    ];
    static readonly HashSet<string> stoppedByUs=new(StringComparer.OrdinalIgnoreCase);

    readonly StackPanel rows=new();
    readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,8)};
    readonly TextBlock result=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,0)};
    readonly Button stopAll=new(){Content="Stop all that can block",Margin=new Thickness(0,0,8,0)};
    readonly Button startAgain=new(){Content="Start again what FusionDeck stopped",Margin=new Thickness(0,0,8,0)};
    readonly Button refresh=new(){Content="Check again"};
    bool busy;

    /// <summary>Raised after services were stopped or started, so the page can recheck its controls.</summary>
    public event EventHandler? Changed;

    public AsusServicesPanel()
    {
        SetResourceReference(StyleProperty,"Card");
        var panel=new StackPanel();
        var title=new TextBlock{Text="ASUS background services"};
        title.SetResourceReference(StyleProperty,"H2");
        panel.Children.Add(title);
        var sub=new TextBlock{TextWrapping=TextWrapping.Wrap,
            Text="These ASUS services can take over performance mode, fans, lighting and undervolting, so FusionDeck's controls are blocked or overwritten. Stop the ones you don't need. Stopping is temporary: Windows starts them again after a restart, and nothing is uninstalled or disabled."};
        sub.SetResourceReference(StyleProperty,"Sub");
        panel.Children.Add(sub);
        panel.Children.Add(summary);
        panel.Children.Add(rows);
        var buttons=new WrapPanel{Margin=new Thickness(0,8,0,0)};
        buttons.Children.Add(stopAll);buttons.Children.Add(startAgain);buttons.Children.Add(refresh);
        Helpers.Icon.SetGlyph(stopAll,"\uE71A");Helpers.Icon.SetGlyph(startAgain,"\uE768");Helpers.Icon.SetGlyph(refresh,"\uE72C");
        panel.Children.Add(buttons);
        result.SetResourceReference(TextBlock.ForegroundProperty,"AccentLightBrush");
        panel.Children.Add(result);
        Child=panel;
        stopAll.Click+=(_,_)=>StopAll();
        startAgain.Click+=(_,_)=>StartAgain();
        refresh.Click+=(_,_)=>Refresh();
        Loaded+=(_,_)=>Refresh();
    }

    record Found(string Name,string Display,string State,bool CanStop,string Note);

    /// <summary>Installed ASUS services: the catalog plus anything named ASUS/Armoury that Windows lists.</summary>
    static List<Found> Scan()
    {
        var list=new List<Found>();
        using var query=new ManagementObjectSearcher("root\\CIMV2",
            "SELECT Name, DisplayName, State, AcceptStop FROM Win32_Service WHERE Name LIKE 'ASUS%' OR Name LIKE 'Armoury%' OR DisplayName LIKE 'ASUS%' OR Name='LightingService' OR Name='ROGLiveService'");
        query.Options.Timeout=TimeSpan.FromSeconds(5);
        foreach(ManagementObject o in query.Get())
        using(o)
        {
            string name=o["Name"] as string??"";
            var known=Catalog.FirstOrDefault(k=>k.Name.Equals(name,StringComparison.OrdinalIgnoreCase));
            list.Add(new(name,known?.What??(o["DisplayName"] as string??name),o["State"] as string??"Unknown",o["AcceptStop"] is true,known?.Note??"ASUS service."));
        }
        return list.OrderBy(f=>f.State=="Running"?0:1).ThenBy(f=>f.Display).ToList();
    }

    async void Refresh()
    {
        if(busy)return;
        List<Found> found;
        try{found=await Task.Run(Scan);}
        catch(Exception ex){summary.Text="Services could not be read: "+ex.Message;return;}
        Visibility=found.Count==0&&stoppedByUs.Count==0?Visibility.Collapsed:Visibility.Visible;
        rows.Children.Clear();
        foreach(var f in found)rows.Children.Add(Row(f));
        int running=found.Count(f=>f.State=="Running");
        summary.Text=running==0?"✓  No ASUS services are running. Nothing can block FusionDeck's controls."
            :$"{running} of {found.Count} ASUS service(s) running.";
        summary.SetResourceReference(TextBlock.ForegroundProperty,running==0?"GoodBrush":"TextBrush");
        stopAll.IsEnabled=found.Any(f=>f.State=="Running"&&f.CanStop);
        startAgain.Visibility=stoppedByUs.Count>0?Visibility.Visible:Visibility.Collapsed;
    }

    UIElement Row(Found f)
    {
        var grid=new Grid{Margin=new Thickness(0,3,0,3)};
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(110)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var text=new StackPanel();
        text.Children.Add(new TextBlock{Text=f.Display,FontWeight=FontWeights.SemiBold});
        var note=new TextBlock{Text=f.Note,TextWrapping=TextWrapping.Wrap,FontSize=12};
        note.SetResourceReference(StyleProperty,"Sub");
        text.Children.Add(note);
        bool running=f.State=="Running";
        var state=new TextBlock{Text=running?"● Running":f.State=="Stopped"?"○ Stopped":f.State,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,10,0)};
        state.SetResourceReference(TextBlock.ForegroundProperty,running?"WarnBrush":"SubTextBrush");
        var action=new Button{Content=running?"Stop":"Start",MinWidth=80,VerticalAlignment=VerticalAlignment.Center,
            IsEnabled=running?f.CanStop:f.State=="Stopped"};
        if(running&&!f.CanStop)action.ToolTip="Windows does not allow this service to be stopped.";
        action.Click+=(_,_)=>Change(f,!running);
        Grid.SetColumn(state,1);Grid.SetColumn(action,2);
        grid.Children.Add(text);grid.Children.Add(state);grid.Children.Add(action);
        return grid;
    }

    bool Confirm(string message)=>SkinDialog.Show(Window.GetWindow(this),message,"ASUS services",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;

    async void Change(Found f,bool start)
    {
        if(busy)return;
        if(!Confirm(start?$"Start {f.Display}?\n\nIt may take over performance mode, fans or lighting again."
            :$"Stop {f.Display}?\n\n{f.Note}\n\nThis is temporary: Windows starts it again after a restart. You can also start it here."))return;
        busy=true;
        try
        {
            await Task.Run(()=>ArmouryService.Access(f.Name,start));
            if(start)stoppedByUs.Remove(f.Name);else stoppedByUs.Add(f.Name);
            result.Text=$"{f.Display} {(start?"started":"stopped")}.";
            ActivityLog.Add("ASUS services",result.Text);
        }
        catch(Exception ex){result.Text=$"{f.Display}: {Explain(ex)}";}
        finally{busy=false;Refresh();Changed?.Invoke(this,EventArgs.Empty);}
    }

    async void StopAll()
    {
        if(busy)return;
        List<Found> running;
        try{running=(await Task.Run(Scan)).Where(f=>f.State=="Running"&&f.CanStop).ToList();}catch{return;}
        if(running.Count==0)return;
        if(!Confirm("Stop these ASUS services until the next restart?\n\n"+string.Join("\n",running.Select(f=>"• "+f.Display))+
            "\n\nArmoury Crate, MyASUS and Fn hotkeys may stop working until you start them again here or restart Windows."))return;
        busy=true;
        var failed=new List<string>();
        foreach(var f in running)
        {
            try{await Task.Run(()=>ArmouryService.Access(f.Name,false));stoppedByUs.Add(f.Name);}
            catch(Exception ex){failed.Add($"{f.Display}: {Explain(ex)}");}
        }
        result.Text=failed.Count==0?$"Stopped {running.Count} service(s). They start again after a restart.":"Some could not be stopped (ASUS may restart them):\n"+string.Join("\n",failed);
        ActivityLog.Add("ASUS services",result.Text);
        busy=false;Refresh();Changed?.Invoke(this,EventArgs.Empty);
    }

    async void StartAgain()
    {
        if(busy||stoppedByUs.Count==0)return;
        busy=true;
        var failed=new List<string>();
        foreach(var name in stoppedByUs.ToList())
        {
            try{await Task.Run(()=>ArmouryService.Access(name,true));stoppedByUs.Remove(name);}
            catch(Exception ex){failed.Add($"{name}: {Explain(ex)}");}
        }
        result.Text=failed.Count==0?"Started again.":"Some could not be started:\n"+string.Join("\n",failed);
        busy=false;Refresh();Changed?.Invoke(this,EventArgs.Empty);
    }

    /// <summary>For one-click quiet: stops running ASUS services except ASUS Optimization (Fn keys). The caller has asked.</summary>
    internal async Task<string> StopForQuietAsync()
    {
        if(busy)return "Services are busy; try again.";
        busy=true;
        int stopped=0;var failed=new List<string>();
        try
        {
            var running=(await Task.Run(Scan)).Where(f=>f.State=="Running"&&f.CanStop&&!f.Name.Equals("ASUSOptimization",StringComparison.OrdinalIgnoreCase)).ToList();
            foreach(var f in running)
            {
                try{await Task.Run(()=>ArmouryService.Access(f.Name,false));stoppedByUs.Add(f.Name);stopped++;}
                catch(Exception ex){failed.Add(f.Display+": "+Explain(ex));}
            }
        }
        catch(Exception ex){failed.Add(ex.Message);}
        finally{busy=false;Refresh();}
        return (stopped==0?"No ASUS services needed stopping.":$"Stopped {stopped} ASUS service(s).")+(failed.Count>0?" Not stopped: "+string.Join("; ",failed):"");
    }

    internal async Task<string> StartAgainAsync()
    {
        if(stoppedByUs.Count==0)return "";
        if(busy)return "Services are busy; try again.";
        int before=stoppedByUs.Count;
        StartAgain();                       // sets busy before its first await
        while(busy)await Task.Delay(200);
        return stoppedByUs.Count==0?$"Started {before} ASUS service(s) again.":"Some ASUS services could not be started again.";
    }

    static string Explain(Exception ex)=>ex is System.ComponentModel.Win32Exception w?w.NativeErrorCode switch
    {
        5=>"access denied.",
        1051=>"other services depend on it; stop those first.",
        1052=>"Windows does not allow stopping it.",
        1058=>"it is disabled in Windows.",
        1060=>"not installed.",
        1062=>"already stopped.",
        _=>w.Message
    }:ex.Message;
}
