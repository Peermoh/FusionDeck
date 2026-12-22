using System.Windows;
using PCOptimizer.Services;
using PCOptimizer.Windows;

namespace PCOptimizer.Views;

public partial class ThermalView
{
    string? targetBlock;
    bool targetWorking;
    void SetupTarget()
    {
        targetBlock=CurveTrial.BlockReason();
        RefreshTarget();
        Loaded+=(_,_)=>RefreshTarget();
    }

    void RefreshTarget()
    {
        if(_loading||TargetInfo==null)return;
        bool busy=targetWorking||CurveTrial.TargetBusy;
        bool saved=CurveTrial.HasTarget;
        bool idle=!busy&&!curveBusy&&!CurveTrial.Pending&&!StressTest.Running&&_stressCts==null;
        int target=S.ThermalThreshold;
        TargetTable.Text=CurveTrial.TableInfo;
        TargetTable.Visibility=!busy && TargetTable.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        TargetInfo.Text=busy?"Checking firmware...":targetBlock??CurveTrial.TargetStatus;
        TargetRead.Content=CurveTrial.LastTarget!=null?"Read again":"Check support";
        TargetRead.IsEnabled=idle && targetBlock==null;
        TargetApply.Content=$"Apply {target} °C";
        TargetRestore.Content=saved?$"Restore {CurveTrial.PreviousTarget} °C":"Restore previous";
        TargetRestore.IsEnabled=idle&&saved;
        GuardOn.IsEnabled=Threshold.IsEnabled=!busy&&!saved;
        string? reason=targetBlock!=null?"The Windows guard remains available.":
            saved?"Session only. Restore before turning off the guard. Normal exit attempts to restore the previous target.":
            !S.ThermalGuardEnabled?"Turn on the temperature guard above first.":
            target is <70 or >95?"Choose a trigger between 70 and 95 °C.":
            ThermalGuard.Active?"Wait until the Windows guard releases its limits.":
            CurveTrial.LastTarget is null && CurveTrial.TableInfo.Length>0?"Software guard enabled. Applying a firmware target requires a valid reading.":
            CurveTrial.LastTarget is not int verified?"Read the current target before applying.":
            target>=verified?"Choose a trigger lower than the firmware target. FusionDeck will not increase it.":
            !CurveTrial.OnAc?"Plug in the charger to apply.":null;
        TargetApply.IsEnabled=idle&&reason==null;
        TargetHint.Text=reason??"Close other tuning tools. The CPU must be below 75 °C. Brief overshoot is possible.";
    }

    async void Target_Click(object sender,RoutedEventArgs e)
    {
        if(targetWorking||sender is not System.Windows.Controls.Button {IsEnabled:true})return;
        var action=sender==TargetApply?CurveTrial.TargetAction.Apply:
            sender==TargetRestore?CurveTrial.TargetAction.Restore:CurveTrial.TargetAction.Read;
        int wanted=S.ThermalThreshold;
        string prompt=action switch
        {
            CurveTrial.TargetAction.Read=>"Read the AMD temperature target using the installed PawnIO runtime? FusionDeck downloads the pinned RyzenSMU module from G-Helper on GitHub into memory if needed and checks its SHA-256. No driver is installed and no target is changed.",
            CurveTrial.TargetAction.Apply=>$"Request a {wanted} °C AMD CPU target for this session? Performance may decrease. The Windows guard stays on. Normal exit attempts restoration. A crash can prevent restoration. Close other tuning utilities and save your work first.",
            _=>$"Restore the previous {CurveTrial.PreviousTarget} °C firmware target? This can allow a higher temperature. A different target set by another profile will be left unchanged."
        };
        if(SkinDialog.Show(Window.GetWindow(this),prompt,"AMD temperature target",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes||!IsLoaded)return;
        targetWorking=true;
        RefreshTarget();
        try
        {
            await CurveTrial.TargetAsync(action,wanted);
            if(action!=CurveTrial.TargetAction.Read){curveBaseline=null;UvComparison.Content="";UpdateCurve();}
        }
        catch(Exception ex){ActivityLog.Add("AMD temperature",ex.Message);}
        finally { targetWorking=false; RefreshTarget(); }
    }
}
