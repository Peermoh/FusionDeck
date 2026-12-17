using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class PerformanceView : UserControl
{
    public PerformanceView()
    {
        InitializeComponent();
        // re-read each time the page is shown: the fan mode may have changed on Fans & Thermals
        IsVisibleChanged += async (_, e) =>
        {
            if (!(bool)e.NewValue) { StopFps(); return; } // the counter only runs while this page is open (the gadget has its own)
            await LoadAll();
        };
    }

    private void PageWheel(object sender,System.Windows.Input.MouseWheelEventArgs e)
    {
        if (e.Handled || System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None) return;
        // Let lists scroll normally until they reach their boundary.
        var node=e.OriginalSource as DependencyObject;
        while(node is System.Windows.Media.Visual && node!=PageScroll)
        {
            if(node is ScrollViewer inner && (e.Delta>0 ? inner.VerticalOffset>0 : inner.VerticalOffset<inner.ScrollableHeight)) return;
            node=System.Windows.Media.VisualTreeHelper.GetParent(node);
        }
        if (sender == Procs && e.OriginalSource == Procs) return;
        var lines=SystemParameters.WheelScrollLines;
        double step=lines<0 ? PageScroll.ViewportHeight : 16*Math.Max(0,lines);
        PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset-step*e.Delta/120.0);
        e.Handled=true;
    }

    // ---------- game FPS ----------

    private bool _fpsOn;

    private void Fps_Click(object s, RoutedEventArgs e)
    {
        if (_fpsOn) { StopFps(); return; }
        _fpsOn = true;
        FpsMonitor.Updated += OnFps;
        FpsMonitor.Acquire();
        FpsBtn.Content = "Stop FPS counter";
        FpsGame.Text = FpsMonitor.Problem ?? "Waiting for a game… (start or switch to a game; this page keeps counting in the background)";
    }

    private void StopFps()
    {
        if (!_fpsOn) return;
        _fpsOn = false;
        FpsMonitor.Updated -= OnFps;
        FpsMonitor.Release();
        FpsBtn.Content = "Start FPS counter";
        FpsGame.Text = "";
        FpsNow.Text = FpsMs.Text = FpsLow.Text = FpsAvg.Text = FpsMinMax.Text = FpsGpu.Text = FpsCpuT.Text = "–";
    }

    private void FpsReset_Click(object s, RoutedEventArgs e) => FpsMonitor.ResetStats();

    private void OnFps(FpsSample? f) => Dispatcher.BeginInvoke(() =>
    {
        if (!_fpsOn) return;
        if (f == null)
        {
            FpsGame.Text = FpsMonitor.Problem ?? "No game or 3D program is drawing right now.";
            FpsNow.Text = FpsMs.Text = FpsLow.Text = FpsGpu.Text = FpsCpuT.Text = "–";
            return;
        }
        FpsGame.Text = $"{f.Game}  ·  {f.Api}";
        FpsNow.Text = $"{f.Fps:0}";
        FpsNow.Foreground = (System.Windows.Media.Brush)FindResource(f.Fps < 30 ? "BadBrush" : f.Fps < 50 ? "WarnBrush" : "GoodBrush");
        FpsMs.Text = f.FrameMs > 0 ? $"{f.FrameMs:0.0} ms" : "–";
        FpsLow.Text = f.Low1 > 0 ? $"{f.Low1:0}" : "…";
        FpsAvg.Text = $"{f.Avg:0}";
        FpsMinMax.Text = $"{f.Min:0} / {f.Max:0}";
        // GPU near 100% = the graphics card limits FPS; low GPU with low FPS = the CPU (or a frame cap) limits it
        FpsGpu.Text = f.GpuPct is { } g ? $"{g:0}%" : "–";
        FpsCpuT.Text = f.CpuTemp is { } t ? $"{t:0} °C" : "–";
        FpsCpuT.Foreground = (System.Windows.Media.Brush)FindResource(f.CpuTemp > 90 ? "BadBrush" : f.CpuTemp > 80 ? "WarnBrush" : "TextBrush");
        FpsGame.Text = $"{f.Game}  ·  {f.Api}" + (f.GpuPct is { } gp && f.Fps > 0
            ? gp >= 90 ? "  ·  limited by the graphics card" : gp < 60 ? "  ·  limited by the CPU or a frame cap / V-Sync" : ""
            : "");
    });

    private async Task LoadAll()
    {
        await LoadPlans();
        LoadPowerMode();
        await LoadFans();
        await LoadPoints();
        LoadProcs();
        StartProcTimer();
    }

    // ---------- power plans ----------

    private int request;
    internal async Task LoadPlans(){
        int ticket=++request;
        var list=await PerformanceService.GetPowerPlansAsync();
        if(ticket!=request)return;
        Plans.ItemsSource=list;
        var active=list.FirstOrDefault(p=>p.IsActive);
        Plans.SelectedItem=active;
        if(active!=null)Plans.ScrollIntoView(active);
        CurrentPlan.Text=active==null?"Active plan unavailable. Refresh to retry.":"Active plan: "+active.Name;
    }
    async void RefreshPlan(object sender,RoutedEventArgs e){await LoadPlans();LoadPowerMode();}

    private void LoadPowerMode()
    {
        var mode = PerformanceService.GetPowerMode();
        PowerModeButtons.IsEnabled = mode != null;
        PowerModeText.Text = mode == null
            ? "Power modes aren't supported on this Windows version."
            : $"Current: {mode}. Same as Settings → System → Power → Power mode. Works while the Balanced plan is active.";
    }

    private async void Activate_Click(object sender, RoutedEventArgs e)
    {
        if (Plans.SelectedItem is not PowerPlan plan) { Status.Text = "Select a power plan first."; return; }
        bool ok = await PerformanceService.SetActiveAsync(plan);
        Status.Text = ok ? $"Power plan set to {plan.Name}." : "Could not change the power plan – see Activity Log for Windows' message.";
        await LoadPlans();
        LoadPowerMode();
    }

    private async void Unlock_Click(object sender, RoutedEventArgs e)
    {
        UnlockBtn.IsEnabled = false;
        Status.Text = "Asking Windows for High / Ultimate Performance…";
        var (added, report) = await PerformanceService.UnlockHighPerformancePlansAsync();
        await LoadPlans();
        UnlockReport.Text = report;
        UnlockReport.Visibility = Visibility.Visible;
        Status.Text = added ? "New plan added – select it and press Activate." : "No new plan was added – see the details under the buttons.";
        UnlockBtn.IsEnabled = true;
    }

    private void PlanHelp_Click(object sender, RoutedEventArgs e)
    {
        bool ms = PerformanceService.IsModernStandby();
        SkinDialog.Show(Window.GetWindow(this),
            "POWER PLANS\n\n" +
            "•  Balanced (Windows default): the CPU speeds up only when there's work, then slows down to save power and heat. Best for everyday use.\n\n" +
            "•  High Performance: keeps the CPU at high speed all the time.\n\n" +
            "•  Ultimate Performance: like High Performance, and also turns off the tiny power-saving pauses inside the CPU and devices. Meant for workstations.\n\n" +
            "What you get: apps can feel slightly snappier and frame rates a little steadier – usually a small difference (a few %).\n" +
            "What it costs: the laptop runs warmer, fans spin more and louder, and battery life drops a lot. Use it plugged in, for gaming or heavy work, then switch back to Balanced.\n\n" +
            "\"Unlock High / Ultimate plans\" only ADDS these plans to the list (Windows hides them on many laptops). It doesn't switch to them – select one and press Activate. " +
            "If Windows refuses, PC Optimizer creates \"High performance (PC Optimizer)\" instead: Balanced with the CPU at full speed when plugged in (battery settings unchanged). " +
            "\"Remove PC Optimizer plan\" or Reset to defaults takes it away again.\n\n" +
            (ms
                ? "ON THIS LAPTOP: it uses Modern Standby, where Windows mostly uses Balanced. The bigger, safer gain is Windows power mode \"Best performance\" (below) together with the Turbo fan mode – no extra plan needed."
                : "TIP: Windows power mode \"Best performance\" (below) together with a performance fan mode gives most of the gain without a separate plan."),
            "What do the power plans do?", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void RemovePlan_Click(object sender, RoutedEventArgs e)
    {
        var plan = (Plans.ItemsSource as IEnumerable<PowerPlan>)?.FirstOrDefault(p => p.Name == PerformanceService.OurPlanName);
        if (plan == null) { Status.Text = "There is no PC Optimizer plan to remove."; return; }
        var (_, msg) = await PerformanceService.RemoveOurPlanAsync(plan);
        Status.Text = msg;
        await LoadPlans();
    }

    private void PowerMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string name }) return;
        if(SkinDialog.Show(Window.GetWindow(this),$"Change Windows power mode to {name}?","Power mode",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        var (_, msg) = PerformanceService.SetPowerMode(name);
        Status.Text = msg;
        LoadPowerMode();
    }

    // ---------- fans ----------

    private async Task LoadFans()
    {
        var (maker, model) = DeviceInfo.Current.Value;
        AsusModes.Visibility = CurveBox.Visibility = Visibility.Collapsed;
        if (AsusAcpi.Instance is { } a)
        {
            var (mode, cpu, gpu) = await Task.Run(() =>
            {
                int m = a.Get(AsusAcpi.PerformanceMode);
                var s = AppSettings.Current;
                bool custom = (s.AsusCustomCurves || FanSettings.Method == "direct") && s.AsusCpuCurve.Length == 16 && s.AsusGpuCurve.Length == 16;
                var c = custom ? FanCurve.MakeSafe(s.AsusCpuCurve).curve : a.ReadCurve(AsusAcpi.CpuFanCurve, Math.Max(0, m));
                var g = custom ? FanCurve.MakeSafe(s.AsusGpuCurve).curve : a.ReadCurve(AsusAcpi.GpuFanCurve, Math.Max(0, m));
                return (m, c, g);
            });
            AsusModes.Visibility = Visibility.Visible;
            FanInfo.Text = $"{maker} {model} · fan mode: {(mode >= 0 ? AsusAcpi.ModeName(mode) : "unknown")} · method: {FanSettings.MethodName(FanSettings.Method)}" +
                           (DirectFan.Running ? " (running)" : "") + ". Turbo = fastest fans and highest power limits; Silent = quietest.";
            if ((cpu != null || gpu != null) && FanSettings.Method != "modes")
            {
                CurveBox.Visibility = Visibility.Visible;
                CurveSource.Text = AppSettings.Current.AsusCustomCurves || FanSettings.Method == "direct" ? "Showing your custom curves." : $"Showing the BIOS curves for {AsusAcpi.ModeName(Math.Max(0, mode))}.";
                DrawCurves(cpu, gpu);
            }
        }
        else if (DeviceInfo.IsDell)
            FanInfo.Text = $"{maker} {model} · Dell thermal mode: {AppSettings.Current.DellThermalMode}. Dell sets fans by mode (no curve editing) – change it on Fans & Thermals.";
        else
            FanInfo.Text = $"{(maker.Length > 0 ? maker + " " + model : "This PC")}: no supported fan control found. Temperatures and the overheat warning are on Fans & Thermals.";
    }

    private void DrawCurves(int[]? cpu, int[]? gpu)
    {
        Chart.ShowGpu = gpu != null;
        if (cpu != null) Chart.Cpu = cpu;
        if (gpu != null) Chart.Gpu = gpu;
        Chart.LiveTemp = AsusAcpi.Instance?.CpuTempC();
    }

    private async void FanMode_Click(object sender, RoutedEventArgs e)
    {
        if (AsusAcpi.Instance is not { } a || sender is not Button { Tag: string tag }) return;
        var s = AppSettings.Current;
        int requested = int.Parse(tag);
        if (!a.SetMode(requested))
        {
            Status.Text = "Firmware could not confirm this mode. Check Device Control and charger status.";
            return;
        }
        s.AsusFanMode = requested;
        s.Save();
        await Task.Run(() => FanSettings.ApplyAsus(a)); // mode + custom curves (the BIOS resets curves on mode change)
        Status.Text = $"Fan mode set to {AsusAcpi.ModeName(s.AsusFanMode)}." + (s.AsusCustomCurves ? " Custom curves re-applied." : "");
        await LoadFans();
    }

    private void OpenThermals_Click(object sender, RoutedEventArgs e) =>
        (Window.GetWindow(this) as MainWindow)?.Navigate("thermal");

    // ---------- restore ----------

    private async Task LoadPoints()
    {
        try
        {
            var list = await Task.Run(PerformanceService.GetRestorePoints);
            Points.ItemsSource = list;
            PointsInfo.Text = list.Count == 0
                ? "No restore points yet. If \"Create\" fails, System Protection may be off for drive C: (Windows' System Restore window can turn it on)."
                : $"{list.Count} restore point(s). Windows deletes old ones automatically when their space fills up.";
        }
        catch (Exception ex)
        {
            Points.ItemsSource = null;
            PointsInfo.Text = "Couldn't read restore points: " + ex.Message;
        }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        RestoreBtn.IsEnabled = false;
        Status.Text = "Creating restore point… this can take a minute.";
        var (ok, msg) = await PerformanceService.CreateRestorePointAsync();
        Status.Text = ok ? "Restore point created." : $"Restore point failed: {msg}";
        RestoreBtn.IsEnabled = true;
        await LoadPoints();
    }

    private async void RestoreTo_Click(object sender, RoutedEventArgs e)
    {
        if (Points.SelectedItem is not RestorePoint p) { Status.Text = "Select a restore point in the list first."; return; }
        if (SkinDialog.Show(
                $"Roll Windows back to:\n\n   {p.Description}\n   {p.Created:f}  ({p.Type})\n\n" +
                "• The PC will RESTART about 15 seconds after you press Yes. Save and close your work first.\n" +
                "• Apps and drivers installed after that date are removed; settings go back to that date.\n" +
                "• Your personal files (documents, photos, downloads) are NOT changed.\n" +
                "• You can undo it afterwards from Windows' System Restore.\n\nRestore and restart now?",
                "Restore to this point", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Status.Text = "Starting System Restore…";
        var (ok, msg) = await PerformanceService.RestoreToAsync(p);
        Status.Text = msg;
        if (!ok && SkinDialog.Show($"{msg}\n\nOpen Windows' own System Restore instead?", "System Restore",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            PerformanceService.OpenWindowsSystemRestore();
    }

    private void OpenRstrui_Click(object sender, RoutedEventArgs e) => PerformanceService.OpenWindowsSystemRestore();
    private async void RefreshPoints_Click(object sender, RoutedEventArgs e) => await LoadPoints();

    // ---------- processes ----------

    private readonly System.Collections.ObjectModel.ObservableCollection<ProcessRow> _procs = new();
    private System.Windows.Threading.DispatcherTimer? _procTimer;
    private bool _procBusy;

    /// <summary>Updates the list in place (no flicker, scroll and selection kept), like Task Manager.</summary>
    private async void LoadProcs()
    {
        if (_procBusy) return;
        _procBusy = true;
        try
        {
            if (Procs.ItemsSource != _procs) Procs.ItemsSource = _procs;
            int? keep = (Procs.SelectedItem as ProcessRow)?.Pid;
            var fresh = await Task.Run(() => PerformanceService.TopProcesses());
            for (int i = 0; i < fresh.Count; i++)
            {
                if (i < _procs.Count) { if (_procs[i] != fresh[i]) _procs[i] = fresh[i]; }
                else _procs.Add(fresh[i]);
            }
            while (_procs.Count > fresh.Count) _procs.RemoveAt(_procs.Count - 1);
            if (keep is { } pid && (Procs.SelectedItem as ProcessRow)?.Pid != pid)
                Procs.SelectedItem = _procs.FirstOrDefault(r => r.Pid == pid);
        }
        catch { }
        finally { _procBusy = false; }
    }

    private void StartProcTimer()
    {
        if (_procTimer != null) return;
        _procTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _procTimer.Tick += (_, _) => { if (LiveProcs.IsChecked == true && IsVisible) LoadProcs(); };
        _procTimer.Start();
        Unloaded += (_, _) => { _procTimer?.Stop(); _procTimer = null; };
    }
    private void RefreshProcs_Click(object sender, RoutedEventArgs e) => LoadProcs();

    private void EndTask_Click(object sender, RoutedEventArgs e)
    {
        if (Procs.SelectedItem is not ProcessRow row) { Status.Text = "Select a process first."; return; }
        if (SkinDialog.Show($"End \"{row.Name}\"? Unsaved work in it will be lost.", "End task",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        var (_, msg) = PerformanceService.EndTask(row);
        Status.Text = msg;
        LoadProcs();
    }
}
