using System.Windows;
using PCOptimizer.Services;
using PCOptimizer.Windows;

namespace PCOptimizer.Views;

public partial class ThermalView
{
    bool armouryClear, closingArmoury;
    ArmouryApp.Target? armouryTarget, attempted;
    ArmouryApp.Snapshot? lastArmoury;

    ArmouryService.Snapshot serviceState=new("Checking…");
    bool checkingService;
    int serviceRevision;
    bool CanManageArmoury=>!closingArmoury&&!curveBusy&&!CurveTrial.Pending&&!StressTest.Running&&_stressCts==null&&!CurveTrial.TargetBusy;
    void UpdateArmouryButtons()
    {
        ArmouryStart.Visibility=armouryClear?Visibility.Visible:Visibility.Collapsed;
        ArmouryStart.IsEnabled=CanManageArmoury&&armouryClear;
        ArmouryServiceStart.IsEnabled=CanManageArmoury&&serviceState.CanStart;
        ArmouryServiceStop.IsEnabled=CanManageArmoury&&serviceState.CanStop;
        ArmouryServiceState.Text=serviceState.Label;
    }
    async void CheckService()
    {
        if(checkingService)return;
        checkingService=true;
        int stamp=serviceRevision;
        try
        {
            var snapshot=await Task.Run(ArmouryService.Inspect);
            if(stamp!=serviceRevision||closingArmoury)return;
            serviceState=snapshot;
            UpdateArmouryButtons();
        }
        finally{checkingService=false;}
    }
    async void StartOrChangeArmoury(object sender,RoutedEventArgs e)
    {
        if(!CanManageArmoury||sender is not System.Windows.Controls.Button {IsEnabled:true} button)return;
        bool desktop=button==ArmouryStart, start=button==ArmouryServiceStart;
        if(!desktop&&!start&&button!=ArmouryServiceStop)return;
        string question=desktop?"Open Armoury Crate? The app may start ASUS services and apply a performance profile.":
            start?"Start Armoury Crate Service? It may reapply ASUS performance and lighting settings.":
            "Stop Armoury Crate Service temporarily? ASUS fan profiles, lighting and hotkeys may be interrupted. Windows startup settings will stay unchanged.";
        if(SkinDialog.Show(Window.GetWindow(this),question,"Armoury Crate",MessageBoxButton.YesNo,
            MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes||!IsLoaded||!button.IsEnabled||!CanManageArmoury)return;
        closingArmoury=true;
        serviceRevision++;
        curveBaseline=null;
        UvComparison.Content=UvLive.Text="";
        ArmouryResult.Text=desktop?"Opening desktop app…":start?"Starting service…":"Stopping service…";
        UpdateCurve();
        try
        {
            if(desktop)
                ArmouryResult.Text=await Task.Run(ArmouryService.OpenDesktop)?"Desktop app opened.":"Launch unconfirmed. Check the service and the installed Armoury Crate app.";
            else
            {
                serviceState=await Task.Run(()=>ArmouryService.Change(start));
                ArmouryResult.Text=start?"Windows confirmed service start.":"Windows confirmed service stop.";
            }
        }
        catch(Exception ex){ArmouryResult.Text="Change unconfirmed. "+ArmouryError(ex,start);}
        finally
        {
            closingArmoury=false;
            lastArmoury=null;
            RefreshArmoury();
            UpdateCurve();
        }
    }

    // Windows error 109 ("The pipe has been ended") means the service started and then quit by itself.
    static string ArmouryError(Exception ex,bool start)
    {
        int code=(ex as System.ComponentModel.Win32Exception)?.NativeErrorCode??(ex.InnerException as System.ComponentModel.Win32Exception)?.NativeErrorCode??0;
        if(code==109||ex.Message.Contains("pipe has been ended",StringComparison.OrdinalIgnoreCase))
            return start?"The Armoury Crate service started and then stopped on its own. Armoury Crate may be missing, being updated, or blocked by another tool such as G-Helper. Reinstall or repair Armoury Crate, or keep the service off.":"The service stopped unexpectedly. Check its state again in a moment.";
        if(code==1058)return "The service is disabled in Windows Services. Set it to Manual first.";
        if(code==1060)return "The Armoury Crate service is not installed.";
        return ex.Message;
    }
    void RefreshArmoury()
    {
        if (closingArmoury || !UvSwitch.IsVisible) return;
        CheckService();
        var state = ArmouryApp.Inspect();
        ArmouryHelpers.Text=ArmouryApp.Helpers();
        if (lastArmoury == state) return;
        bool returned = state.App != null && (lastArmoury?.Clear == true ||
            (lastArmoury?.App != null && lastArmoury.App != state.App));
        lastArmoury = state;
        armouryClear = state.Clear;
        armouryTarget = state.App;
        if (attempted != state.App) attempted = null;
        if (!state.Clear && curveBaseline != null)
        {
            curveBaseline = null;
            UvComparison.Content = "Record a new baseline after closing other tuning tools.";
        }
        if (UvLive.Text.StartsWith("Close ArmouryCrate", StringComparison.Ordinal)) UvLive.Text = "";
        bool stuck = attempted != null;
        ArmouryState.Text = state.Clear ? "Closed" : returned ? "Restarted" :
            stuck ? "Still running" : state.App != null ? "Running" : "Check required";
        ArmouryState.SetResourceReference(ForegroundProperty, state.Clear ? "AccentLightBrush" : "WarnBrush");
        ArmouryClose.Visibility=state.App==null?Visibility.Collapsed:Visibility.Visible;
        ArmouryEnd.Visibility = stuck ? Visibility.Visible : Visibility.Collapsed;
        ArmouryHint.Text = returned ? "Armoury Crate opened again. Testing is blocked. Check Windows Startup apps if it keeps returning." :
            stuck ? "The app stayed open. Save changes before ending its task. Background services may restart it." : state.Hint;
        UpdateCurve();
    }

    async void CloseArmoury(object sender, RoutedEventArgs e)
    {
        if (closingArmoury || !ArmouryClose.IsEnabled || armouryTarget is not {} target) return;
        bool force = sender == ArmouryEnd;
        if (force && attempted != target) return;
        string message = force
            ? "End the Armoury Crate app now? Unsaved changes may be lost. This will not stop ASUS services or prevent a restart."
            : "Ask Armoury Crate to close? Save any changes first. ASUS services and startup settings will stay unchanged.";
        if (SkinDialog.Show(Window.GetWindow(this), message, force ? "End Armoury Crate task" : "Close Armoury Crate",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes ||
            !IsLoaded || !ArmouryClose.IsEnabled || target != armouryTarget) return;
        closingArmoury = true;
        ArmouryResult.Text="";
        attempted = target;
        ArmouryState.Text = "Closing...";
        ArmouryHint.Text = "Waiting for Windows to confirm.";
        UpdateCurve();
        bool failed = false;
        try { await Task.Run(() => ArmouryApp.Close(target, force)); }
        catch (Exception) { failed = true; }
        finally
        {
            closingArmoury = false;
            lastArmoury = null;
            RefreshArmoury();
            if (armouryTarget != null && armouryTarget != target)
            {
                ArmouryState.Text = "Restarted";
                ArmouryHint.Text = "A new instance opened. Testing stays blocked. No automatic retries.";
            }
            else if (failed && armouryTarget == target)
                ArmouryHint.Text = "Windows could not close Armoury Crate. Check Task Manager before retrying.";
        }
    }
}
