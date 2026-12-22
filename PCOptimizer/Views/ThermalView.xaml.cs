using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class ThermalView : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private AsusAcpi? Asus => AsusAcpi.Instance;
    private AppSettings S => AppSettings.Current;
    private bool _loading = true;

    public ThermalView()
    {
        InitializeComponent(); SetupLook(); SetupTune(); ReadUv();UpdateMode();BuildModeCards();
        var (maker, model) = DeviceInfo.Current.Value;
        ModelText.Text = $"Detected: {DeviceInfo.Friendly}";
        Editor.Changed += ShowValues;
        Editor.EditingChanged += () => { EditGpu.IsChecked = Editor.EditGpu; EditCpu.IsChecked = !Editor.EditGpu; };

        if (Asus != null)
        {
            AsusPanel.Visibility = Visibility.Visible;
            SelectMethod(FanSettings.Method);
            Editor.Cpu = S.AsusCpuCurve.Length == 16 ? S.AsusCpuCurve : FanCurve.Default(false);
            Editor.Gpu = S.AsusGpuCurve.Length == 16 ? S.AsusGpuCurve : FanCurve.Default(true);
            ShowValues();
        }
        else if (DeviceInfo.IsAsus)
            ShowNoControl("This ASUS laptop's control interface wasn't found. Install \"ASUS System Control Interface\" from asus.com/support → your model → Driver & Tools (Armoury Crate itself is not needed), then restart FusionDeck.");
        else if (DeviceInfo.IsDell)
        {
            DellPanel.Visibility = Visibility.Visible;
            DellMode.ItemsSource = DellThermal.Modes;
            DellMode.SelectedItem = S.DellThermalMode;
            bool has = DellThermal.CctkPath != null;
            DellControls.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            DellMissing.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        }
        else
            ShowNoControl("Fan control isn't available for this laptop model: its maker doesn't offer a supported way for apps to set fan speed. Temperatures are still shown when Windows reports them.");

        bool canGuard = Asus != null || (DeviceInfo.IsDell && DellThermal.CctkPath != null);
        GuardPanel.Visibility = canGuard ? Visibility.Visible : Visibility.Collapsed;
        GuardOn.IsChecked = S.ThermalGuardEnabled;
        Threshold.Value = Math.Clamp(S.ThermalThreshold, 60, 95);
        ThresholdText.Text = $"{Threshold.Value:0} °C";
        _loading = false;
        UpdateGuardPill();
        SetupTarget();

        DisplayTimer.Bind(this, _timer);
        _timer.Tick += async (_, _) => await PCOptimizer.Helpers.SafeTick.Run("Cooling", async () => { RefreshArmoury(); RefreshTarget(); await Tick(); });
        Loaded += async (_, _) =>
        {
            RefreshArmoury();
            await Tick();
            if (Asus != null) await DetectDirect();
            try { var (head, list) = await Task.Run(FanSupport.Check); SupportHead.Text = head; SupportList.ItemsSource = list; }
            catch (Exception ex) { SupportHead.Text = "Couldn't check: " + ex.Message; }
            await LoadLimits();
            if (DeviceInfo.IsDell && DellThermal.CctkPath != null && await DellThermal.GetModeAsync() is { } m)
            { DellMode.SelectedItem = DellThermal.Modes.FirstOrDefault(x => x.Equals(m, StringComparison.OrdinalIgnoreCase)); Status.Text = $"Current Dell thermal mode: {m}"; }
        };
        Unloaded += (_, _) => _timer.Stop();
        Unloaded += (_, _) => _stressCts?.Cancel(); // never leave a stress test running on a page you can't see
        StressDur.ItemsSource = new[] { "1 minute", "3 minutes", "5 minutes", "10 minutes" };
        StressDur.SelectedIndex = 1;
    }

    private void ShowNoControl(string text) { NoControlPanel.Visibility = Visibility.Visible; NoControlText.Text = text; }

    private void Set(int[] cpu, int[] gpu) { Editor.Cpu = cpu; Editor.Gpu = gpu; ShowValues(); }

    private void ShowValues()
    {
        static string Row(string name, int[] c) => name + string.Join("  ", Enumerable.Range(0, 8).Select(i => $"{c[i],3}°→{c[8 + i],3}%"));
        CurveValues.Text = Row("CPU ", Editor.Cpu) + "\n" + Row("GPU ", Editor.Gpu);
        RenderPoints();
    }

    private void EditFan_Changed(object sender, RoutedEventArgs e)
    {
        if (Editor == null) return;
        bool gpu = EditGpu.IsChecked == true;
        if (Editor.EditGpu != gpu) Editor.EditGpu = gpu;
    }

    private void CopyCurve_Click(object sender, RoutedEventArgs e)
    {
        Editor.Gpu = Editor.Cpu; ShowValues();
        Status.Text = "GPU curve set to match the CPU curve (not applied yet).";
    }

    private async Task Tick()
    {
        GuardState.Text = ThermalGuard.Active || S.ThermalGuardEnabled ? ThermalGuard.Describe : "Off";
        UpdateGuardPill();
        if (Asus is { } a)
        {
            var r = await Task.Run(() => (a.CpuTempC(), a.GpuTempC(), a.FanRpm(AsusAcpi.CpuFan), a.FanRpm(AsusAcpi.GpuFan), a.ProbePreset()));
            CpuT.Text = r.Item1 is { } c ? $"{c} °C" : "–";
            CpuTherm.Set(r.Item1);
            CpuTNote.Text = r.Item1 is not { } cn ? "No reading from this PC" : cn >= 90 ? "Very hot" : cn >= 80 ? "Hot – working hard" : cn >= 60 ? "Warm" : "Cool";
            CpuTNote.SetResourceReference(TextBlock.ForegroundProperty, r.Item1 is null ? "WarnBrush" : ToneKey(r.Item1));
            Editor.LiveTemp = r.Item1;
            string FanValue(int? rpm)=>rpm switch{null=>"unavailable",0=>"0 RPM reported",_=>$"{rpm:N0} RPM"};
            LimitFans.Text=$"CPU fan  {FanValue(r.Item3)}    ·    GPU fan  {FanValue(r.Item4)}    ·    {DateTime.Now:T}"+
                (r.Item3==0||r.Item4==0?"\nFans may stop at low load. If temperatures rise and the fan stays off, stop heavy work and run MyASUS fan diagnostics.":"");
            await ShowGpu(r.Item2);
            CpuF.Text = r.Item3 is { } cf ? $"{cf:N0}" : "–";
            GpuF.Text = r.Item4 is { } gf ? $"{gf:N0}" : "–";
            FanNote(CpuFNote, r.Item3);
            FanNote(GpuFNote, r.Item4);
            // drawn fans that turn with the real speed
            CpuFan.SetRpm(r.Item3);
            GpuFan.SetRpm(r.Item4);
            ModeCpu.Text=FanValue(r.Item3);
            ModeGpu.Text=FanValue(r.Item4);
            // laptops with a single fan report no GPU fan: don't show an empty or repeated reading
            ((FrameworkElement)ModeGpu.Parent).Visibility=r.Item4==null?Visibility.Collapsed:Visibility.Visible;
            ModeOwner.Text=DirectFan.Running?"Fan speed: FusionDeck direct control":S.AsusCustomCurves?"Fan speed: your custom curve":"Fan speed: automatic, follows the fan mode";
            bool known=S.AsusFanMode is >=0 and <=2;
            ModeText.Text=r.Item5.Mode>=0?AsusAcpi.ModeName(r.Item5.Mode)
                :known?AsusAcpi.ModeName(S.AsusFanMode)+" (set by FusionDeck)":"Not set yet – pick one below";
            ModeAdvice.Text=OtherFanApp()+FanStopNote(r.Item1,r.Item3,r.Item4,r.Item5.Mode>=0?r.Item5.Mode:S.AsusFanMode)+
                (r.Item5.Mode<0&&!known?r.Item5.Reason+" Press Silent, Balanced or Turbo once – it's applied straight away, highlighted here and re-applied at every start. (Changing it with Fn + F5 or Armoury Crate afterwards isn't seen; press it here again.) ":"")+
                (!AsusControl.OnCharger?"Connect AC power for Turbo. ":"")+SelfCost();
            MarkMode(r.Item5.Mode>=0?r.Item5.Mode:S.AsusFanMode);
            if (DirectFan.Running) ActiveText.Text = "Active: " + DirectFan.LiveText;
            else if (_method == "direct" && StopDirectBtn.Visibility == Visibility.Visible) UpdateMethodUi(); // it stopped itself
        }
        else
        {
            var t = await Task.Run(TemperatureService.ReadCelsius);
            CpuT.Text = t is { } c ? $"{c:0} °C" : "n/a";
            CpuTherm.Set(t);
            CpuF.Text = GpuF.Text = "n/a";LimitFans.Text="Fan telemetry unavailable on this device.";
            CpuFNote.Text = GpuFNote.Text = "Fan speed isn't reported on this PC";
            CpuTNote.Text = t is { } tn ? (tn >= 90 ? "Very hot" : tn >= 80 ? "Hot – working hard" : tn >= 60 ? "Warm" : "Cool") : "No reading from this PC";
            CpuTNote.SetResourceReference(TextBlock.ForegroundProperty, t is { } tk ? ToneKey((int)Math.Round(tk)) : "WarnBrush");
            await ShowGpu(null);
        }
    }

    // ---------- GPU temperature ----------

    private DateTime _lastSmi = DateTime.MinValue;

    /// <summary>ASUS sensor first (doesn't wake the GPU). If it reads nothing the NVIDIA GPU is asleep;
    /// then only ask nvidia-smi (which wakes it) when "keep reading" is on.</summary>
    private async Task ShowGpu(int? acpi)
    {
        GpuAlways.IsChecked = S.GpuTempAlwaysOn;
        bool hasSmi = NvidiaGpu.SmiPath != null;
        GpuReadBtn.Visibility = GpuAlways.Visibility = hasSmi ? Visibility.Visible : Visibility.Collapsed;
        if (acpi is { } g) { GpuT.Text = $"{g} °C"; GpuNote.Text = "GPU awake"; GpuChipV.Set(g); return; }
        if (S.GpuTempAlwaysOn && hasSmi)
        {
            if (DateTime.Now - _lastSmi < TimeSpan.FromSeconds(5)) return; // don't run nvidia-smi more than every 5 s
            _lastSmi = DateTime.Now;
            if (await NvidiaGpu.ReadAsync() is { } n) { GpuT.Text = $"{n.temp} °C"; GpuNote.Text = n.name; GpuChipV.Set(n.temp); return; }
        }
        GpuT.Text = "Asleep";
        GpuChipV.Set(null);
        GpuNote.Text = hasSmi ? "Switched off to save power – press Read now or Why?" : "Switched off to save power (or no NVIDIA GPU)";
    }

    private async void GpuRead_Click(object sender, RoutedEventArgs e)
    {
        GpuReadBtn.IsEnabled = false;
        GpuNote.Text = "Waking the GPU to read it…";
        var n = await NvidiaGpu.ReadAsync();
        GpuT.Text = n is { } x ? $"{x.temp} °C" : "n/a";
        if (n is { } nx) GpuChipV.Set(nx.temp);
        GpuNote.Text = n is { } y ? $"{y.name} – read just now; it goes back to sleep by itself" : "NVIDIA's tool didn't return a temperature";
        GpuReadBtn.IsEnabled = true;
    }

    private void GpuAlways_Click(object sender, RoutedEventArgs e)
    {
        S.GpuTempAlwaysOn = GpuAlways.IsChecked == true; S.Save();
        if (S.GpuTempAlwaysOn) Status.Text = "GPU temperature will be read every few seconds. This keeps the NVIDIA GPU awake, so the battery drains faster – turn it off when on battery.";
    }

    private void GpuWhy_Click(object sender, RoutedEventArgs e) => SkinDialog.Show(Window.GetWindow(this),
        "Your laptop has two graphics chips: the one built into the AMD processor (used for Windows, browsing, video) and the NVIDIA GeForce GPU (used for games and 3D apps).\n\n" +
        "To save battery and heat, Windows switches the NVIDIA GPU completely OFF whenever nothing needs it (NVIDIA Optimus). While it's off it has no temperature to report – " +
        "that's why it shows \"Asleep\". It's normal and healthy.\n\n" +
        "•  When a game or 3D app starts, the GPU wakes up and its temperature appears here automatically.\n" +
        "•  \"Read now\" wakes it for a moment to read it once.\n" +
        "•  \"Keep reading\" reads it every few seconds, which keeps it awake – more battery use and a little more heat, so it's off by default.",
        "Why is the GPU temperature asleep?", MessageBoxButton.OK, MessageBoxImage.Information);

    // ---------- ASUS ----------

    /// <summary>Fills the button of the active fan mode (reported by the firmware, else the last one FusionDeck set).</summary>
    private void MarkMode(int mode)
    {
        foreach (var b in ModeButtons.Children.OfType<Button>())
        {
            bool on = b.Tag is string t && t == mode.ToString();
            if (b.Content is Border frame && frame.Tag is Border badge)
            {
                if (on) { frame.SetResourceReference(Border.BorderBrushProperty, "GoodBrush"); frame.BorderThickness = new Thickness(2); frame.SetResourceReference(Border.BackgroundProperty, "SelectedBrush"); }
                else { frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush"); frame.BorderThickness = new Thickness(1); frame.SetResourceReference(Border.BackgroundProperty, "CardBrush"); }
                badge.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                if (on) PaintBadge(badge);
            }
            else if (on) b.SetResourceReference(StyleProperty, "Primary");
            else b.ClearValue(StyleProperty);
        }
    }

    static ControlTemplate? plainTemplate;
    /// <summary>Silent / Balanced / Turbo as three cards (approved layout): glass picture, what the mode does, and a badge on the active one.</summary>
    private void BuildModeCards()
    {
        plainTemplate ??= (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'><ContentPresenter/></ControlTemplate>");
        var words = new Dictionary<string, (string Name, string Picture, string About, string Pill)>
        {
            ["2"] = ("Silent", "moon", "Quietest. CPU power lowered so it stays cool on light work.", "Battery saver"),
            ["0"] = ("Balanced", "gauge", "The laptop decides. Good for browsing, office and video.", "Everyday"),
            ["1"] = ("Turbo", "bolt", "Fan spins faster and earlier. Best for games and long heavy work.", "Needs charger"),
        };
        var font = new System.Windows.Media.FontFamily("Segoe MDL2 Assets");
        // the page's header band already says "Fan mode"
        if (ModeButtons.Parent is Panel holder && holder.Children.OfType<TextBlock>().FirstOrDefault(t => t.Text == "Fan mode") is { } dup) dup.Visibility = Visibility.Collapsed;
        foreach (var b in ModeButtons.Children.OfType<Button>().ToList())
        {
            if (b.Tag is not string tag || !words.TryGetValue(tag, out var w)) continue;
            var stack = new StackPanel();
            var top = new DockPanel();
            // solid light accent with black or white text chosen by contrast (white on the light accent was unreadable)
            var badgeText = new TextBlock { Text = "\u2713 Active", FontWeight = FontWeights.SemiBold, FontSize = 12.5 };
            var badge = new Border { Child = badgeText, CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 3, 10, 3), VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
            PaintBadge(badge);
            DockPanel.SetDock(badge, Dock.Right); top.Children.Add(badge);
            top.Children.Add(new Image { Width = 64, Height = 64, Margin = new Thickness(-6, -6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Source = PCOptimizer.Helpers.GlassArt.Tile(w.Picture, null, "", font) });
            stack.Children.Add(top);
            var name = new TextBlock { Text = w.Name, FontSize = 19, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 4) };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            stack.Children.Add(name);
            var about = new TextBlock { Text = w.About, TextWrapping = TextWrapping.Wrap, FontSize = 13.5, MinHeight = 38 };
            about.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
            stack.Children.Add(about);
            var pill = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            pill.SetResourceReference(Border.BackgroundProperty, "InputBrush");
            var pt = new TextBlock { Text = w.Pill, FontSize = 12.5, FontWeight = FontWeights.SemiBold };
            pt.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            pill.Child = pt; stack.Children.Add(pill);
            var frame = new Border { Child = stack, Padding = new Thickness(18, 16, 18, 16), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Tag = badge };
            frame.SetResourceReference(Border.BackgroundProperty, "CardBrush");
            frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            PCOptimizer.Helpers.Icon.SetGlyph(b, "");
            b.Content = frame; b.Template = plainTemplate; b.Margin = new Thickness(0, 0, 12, 12); b.Cursor = System.Windows.Input.Cursors.Hand;
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.VerticalContentAlignment = VerticalAlignment.Stretch;
            System.Windows.Automation.AutomationProperties.SetName(b, w.Name + " fan mode");
            b.ToolTip = w.About;
            b.MouseEnter += (_, _) => frame.Opacity = .92; b.MouseLeave += (_, _) => frame.Opacity = 1;
        }
        MarkMode(S.AsusFanMode);
    }

    /// <summary>Another fan tool changes the same ASUS settings; whichever wrote last wins, so readings here can look "wrong".</summary>
    static string OtherFanApp()
    {
        string? name=null;
        try
        {
            if(System.Diagnostics.Process.GetProcessesByName("GHelper").Length>0)name="G-Helper";
            else if(System.Diagnostics.Process.GetProcessesByName("ArmouryCrate").Length>0)name="Armoury Crate";
        }catch{}
        return name==null?"":$"⚠ {name} is running too. It sets its own fan curves, power mode, CPU boost and power limits and re-applies them when its window opens " +
            "(that's why the fans jump to its speed, e.g. 3,200 RPM, while FusionDeck's buttons use the BIOS's own curves and ramp up slowly). Use one app for fans and modes and quit the other. ";
    }
    static (DateTime At,TimeSpan Cpu)? selfLast;
    /// <summary>FusionDeck's own CPU use since the last reading, so you can see the app isn't what's heating the laptop.</summary>
    static string SelfCost()
    {
        try
        {
            using var me=System.Diagnostics.Process.GetCurrentProcess();
            var now=(DateTime.UtcNow,me.TotalProcessorTime);
            var last=selfLast;selfLast=now;
            if(last is not {} l||(now.UtcNow-l.At).TotalSeconds<1)return "";
            double pct=(now.TotalProcessorTime-l.Cpu).TotalSeconds/(now.UtcNow-l.At).TotalSeconds/Environment.ProcessorCount*100;
            return $"FusionDeck itself: {pct:0.0} % CPU right now.";
        }catch{return "";}
    }
    bool fansWereSpinning;
    /// <summary>Explains 0 RPM with the temperature, and keeps a short log of every stop while the CPU was warm.</summary>
    string FanStopNote(int? cpu,int? cpuFan,int? gpuFan,int mode)
    {
        bool stopped=cpuFan==0&&gpuFan is null or 0;
        if(stopped&&fansWereSpinning&&cpu is int c0&&c0>=50)
            Reports.Append("FanStops",$"{DateTime.Now:yyyy-MM-dd HH:mm:ss}   {c0} °C   {AsusAcpi.ModeName(mode)}",60);
        if(cpuFan>0||gpuFan>0)fansWereSpinning=true;else if(stopped)fansWereSpinning=false;
        var log=Reports.Read("FanStops");
        int today=log.Count(l=>l.StartsWith(DateTime.Now.ToString("yyyy-MM-dd")));
        string history=today>0?$"Stopped while warm {today}× today (latest {log[0][11..]}). ":"";
        if(!stopped||cpu is not int c)return history;
        if(c>=80)return $"⚠ Fans report 0 RPM at {c} °C. Press Balanced (this reloads the firmware's fan curve). If you can't hear them within a minute, stop heavy work and run MyASUS › Fan diagnostics. "+history;
        return $"Fans are resting at {c} °C – that's the firmware's fan-stop, not a fault. ASUS stops the fans at light load to stay silent and lets the CPU sit around 50–65 °C (safe; the limit is 105 °C). They start again when it warms past the firmware's threshold. "+
            (mode==AsusAcpi.ModeSilent?"Silent mode keeps them off the longest – Balanced starts them sooner. ":"")+
            "To keep them spinning, use Fan control method › Direct control with a curve that starts at about 25 % from 50 °C. "+history;
    }

    private async void RetryFans(object sender,RoutedEventArgs e){
        await Tick();
        Status.Text="Fan readings refreshed at "+DateTime.Now.ToString("T");
    }
    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (Asus is not { } a || sender is not Button { Tag: string tag }) return;
        int requested = int.Parse(tag);
        if (SkinDialog.Show(Window.GetWindow(this), $"Switch the fan mode to {AsusAcpi.ModeName(requested)}?\n\nFusionDeck sets it now and puts it back after sleep and restarts.",
                "Fan mode", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!a.SetMode(requested))
        {
            Status.Text = requested==AsusAcpi.ModeTurbo && !AsusControl.OnCharger?"Turbo needs AC power.":
                "Preset change unconfirmed. Recheck the firmware reading before trying again.";
            MarkMode(S.AsusFanMode);ModeText.Text="Not changed – the laptop didn't accept it";
            return;
        }
        S.AsusFanMode = requested;
        S.Save();
        MarkMode(requested);
        (FindName("ToolPageHeading") as PCOptimizer.Controls.PageHeader)?.RefreshChip();
        FanSettings.ApplyAsus(a); // mode + (if on) custom curves, which the BIOS resets on mode change
        Status.Text = $"Fan mode set to {AsusAcpi.ModeName(S.AsusFanMode)}." + (a.ModeReadBack ? "" : " The firmware accepted it; this laptop can't report the active preset back, so FusionDeck shows your choice.") + (S.AsusCustomCurves ? " Custom curves re-applied." : "");
    }

    private async void ApplyCurves_Click(object sender, RoutedEventArgs e)
    {
        if (Asus is not { } a) return;
        var (cpu, c1) = FanCurve.MakeSafe(Editor.Cpu);
        var (gpu, c2) = FanCurve.MakeSafe(Editor.Gpu);
        Set(cpu, gpu);
        var changes = c1.Select(x => "CPU " + x).Concat(c2.Select(x => "GPU " + x)).ToList();
        if (changes.Count > 0 &&
            SkinDialog.Show("Some points were adjusted to keep the laptop safe:\n\n" + string.Join("\n", changes.Take(16)) + "\n\nApply the adjusted curves?",
                "Fan curves", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;
        S.AsusCpuCurve = cpu; S.AsusGpuCurve = gpu;
        if (S.AsusFanMode < 0) S.AsusFanMode = Math.Max(0, a.Get(AsusAcpi.PerformanceMode));
        if (FanSettings.Method == "direct")
        {
            S.AsusCustomCurves = false; S.Save();
            bool ok = await Task.Run(() => DirectFan.Start(cpu, gpu));
            Status.Text = ok ? "Direct control running – FusionDeck now sets the fan speed every second from your curve."
                             : "Direct control couldn't start: " + DirectFan.Problem;
        }
        else
        {
            S.AsusCustomCurves = true; S.Save();
            await Task.Run(() => FanSettings.ApplyAsus(a));
            Status.Text = "Curve sent to the BIOS. Watch the fan rpm above under load – if nothing changes, this laptop's BIOS ignores custom curves: use Modes only or Direct control.";
        }
        UpdateMethodUi();
    }

    // ---------- fan control method ----------

    private string _method = "modes";

    private void SelectMethod(string m)
    {
        _method = m;
        (m == "bios" ? MBios : m == "direct" ? MDirect : MModes).IsChecked = true;
        UpdateMethodUi();
    }

    private void UpdateMethodUi()
    {
        var m = FanSettings.Method;
        CurvePanel.Visibility = m == "modes" ? Visibility.Collapsed : Visibility.Visible;
        StopDirectBtn.Visibility = DirectFan.Running ? Visibility.Visible : Visibility.Collapsed;
        ApplyBtn.Content = m == "direct" ? (DirectFan.Running ? "Check & apply new curve" : "Check & start direct control") : "Check & apply";
        string active = m switch
        {
            "direct" => DirectFan.Running ? "Active: Direct control – FusionDeck sets the fan speed every second" : "Direct control selected but not running – press Check & start",
            "bios" => S.AsusCustomCurves ? "Active: your curve, stored in the BIOS" : "Active: the BIOS's own curve (press Check & apply to send yours)",
            _ => "Active: fan modes only – the BIOS runs the fans in the mode you pick above",
        };
        ActiveText.Text = active;
        MethodNote.Text = m switch
        {
            "bios" when FanSettings.BiosIgnoresCurves => "⚠ On this model the BIOS is reported to ignore custom curves – they may have no effect. Direct control is the alternative.",
            "bios" => "The curve is written to the BIOS, which then runs the fans by it (re-sent at every start and mode change).",
            "direct" => "Experimental. Fans go back to automatic (BIOS) if FusionDeck closes, crashes, the PC sleeps, or the temperature can't be read. Don't run another utility fan control at the same time.",
            _ => FanSettings.BiosIgnoresCurves ? "The curve editor is hidden: this laptop's BIOS ignores custom curves. Use Silent / Balanced / Turbo, and the overheat switch below." : "The curve editor is hidden. Pick BIOS fan curve or Direct control to use your own curve.",
        };
    }

    private async Task DetectDirect()
    {
        DirectInfo.Text = "Checking whether direct control works on this laptop (read-only)…";
        var result = await Task.Run(DirectFan.Detect);
        bool ok = DirectFan.Available || DirectFan.Running;
        var sci = await Task.Run(DirectFan.SciDriverVersion);
        _sciVersion = sci;
        SetDirectAvailable(ok); // said in words on the card, not by fading (fading made it hard to read)
        DirectInfo.Text = "Direct control: " + result +
            (sci != null ? $" · ASUS System Control Interface driver {sci}" + (DirectFan.SciTooNew(sci) ? " ⚠ versions from 3.1.41 on are reported to break direct control (3.1.38.0 works)" : "") : "");
        if (!ok && FanSettings.Method == "direct") { S.AsusFanMethod = "modes"; S.Save(); SelectMethod("modes"); }
        DriverHelperBtn.Visibility = DirectFan.SciTooNew(sci) || AsusDriverHelper.LatestBackup(sci) != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateKeepDriver(sci);
    }

    private void UpdateKeepDriver(string? sci)
    {
        bool on = DriverLock.IsOn;
        KeepDriver.Visibility = KeepDriverNote.Visibility = sci != null ? Visibility.Visible : Visibility.Collapsed;
        KeepDriver.IsChecked = on;
        KeepDriverNote.Text = on
            ? $"On – driver {sci} is kept. Windows Update can't replace it (the guided installer above still can)."
            : DirectFan.SciTooNew(sci) ? "Install the older driver first, then tick this so Windows doesn't update it again."
            : $"Driver {sci} works with direct control. Tick this so Windows Update can't swap it for 3.1.41+, which breaks it.";
    }

    private async void KeepDriver_Click(object sender, RoutedEventArgs e)
    {
        bool want = KeepDriver.IsChecked == true;
        if (want && DirectFan.SciTooNew(_sciVersion) &&
            SkinDialog.Show(Window.GetWindow(this), $"Your current ASUS driver ({_sciVersion}) is the one that blocks direct fan control. Keep it anyway?",
                "Keep ASUS driver", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        { KeepDriver.IsChecked = false; return; }
        KeepDriver.IsEnabled = false;
        KeepDriverNote.Text = want ? "Turning on (also checking Windows Update – up to a minute)…" : "Turning off…";
        string msg;
        try { msg = want ? await DriverLock.TurnOnAsync() : await DriverLock.TurnOffAsync(); }
        catch (Exception ex) { msg = "Couldn't change it: " + ex.Message; }
        KeepDriver.IsEnabled = true;
        UpdateKeepDriver(_sciVersion);
        Status.Text = msg;
    }

    private void OpenDriverHelper() => new Windows.DriverHelperWindow { Owner = Window.GetWindow(this) }.ShowDialog();

    private void DriverHelper_Click(object sender, RoutedEventArgs e) => OpenDriverHelper();

    private string? _sciVersion;

    /// <summary>Plain-language reason direct control can't be used here, shown when its button is clicked.</summary>
    private void ExplainDirectUnavailable()
    {
        var v = _sciVersion;
        bool noFans = DirectFan.Problem?.Contains("no fans") == true;
        bool noDll = DirectFan.DllPath == null;
        string why = noDll
            ? "ASUS's fan library (AsusWinIO64.dll) isn't installed. It comes with MyASUS / the \"ASUS System Control Interface\" driver."
            : noFans
                ? "ASUS's fan library is installed, but it reports NO fans on this laptop, so FusionDeck can't control them."
                : "ASUS's fan library didn't pass the safety check:\n" + DirectFan.Problem;
        string driver = v == null ? "" :
            $"\n\nYour ASUS System Control Interface driver: {v}\n" +
            "This method is reported to work only with older versions of that driver (around 3.1.38.0). " +
            "Newer versions (3.1.41.0 and later) hide the fans from it – G-Helper's manual fan control stops working the same way.";
        string fix = noDll
            ? "\n\nTo enable it: install MyASUS from the Microsoft Store (or the System Control Interface driver from ASUS support), then restart FusionDeck."
            : "\n\nWhat you can do:\n" +
              "•  Keep using \"Modes only\" (Silent / Balanced / Turbo) with the overheat switch below – this is safe and works on your laptop.\n" +
              "•  Or, advanced: install the older driver (3.1.38.0) with the guided helper – you download it from Microsoft or ASUS, " +
              "FusionDeck checks it, makes a restore point and a copy of your current driver, then installs it. " +
              "Windows Update may later reinstall the newer driver, and direct control would stop again (FusionDeck then falls back to automatic fans).";
        bool offer = !noDll && DirectFan.SciTooNew(v);
        if (offer)
        {
            if (SkinDialog.Show(Window.GetWindow(this), why + driver + fix + "\n\nOpen the guided driver helper now?", "Why direct control isn't available",
                    MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No) == MessageBoxResult.Yes) OpenDriverHelper();
        }
        else SkinDialog.Show(Window.GetWindow(this), why + driver + fix, "Why direct control isn't available", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void Method_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string m } || m == _method || Asus is not { } a) return;
        if (m == "direct" && !DirectFan.Available && !DirectFan.Running)
        {
            SelectMethod(_method); // put the selection back
            ExplainDirectUnavailable();
            return;
        }
        if (m == "direct" && SkinDialog.Show(
                "Direct control (experimental)\n\n" +
                "FusionDeck will set the fan speed itself every second from your curve, using ASUS's own fan library (the one MyASUS uses for its fan test).\n\n" +
                "Safety:\n•  speeds can't go below the curve's safety minimums, 100 % from 95 °C\n" +
                "•  fans go back to automatic (BIOS) when FusionDeck closes or crashes, the PC sleeps, or the temperature can't be read\n" +
                "•  close other fan controllers first – they would fight over the fans\n\nUse direct control?",
                "Fan control method", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        { SelectMethod(_method); return; }
        if (m != "direct" && SkinDialog.Show(Window.GetWindow(this),
                "Switch the fan control method to \"" + FanSettings.MethodName(m) + "\"?\n\n" +
                (_method == "direct" ? "Direct control stops and the fans go back to the BIOS.\n" : "") +
                (m != "bios" ? "Your BIOS fan curve is switched off and the fan mode is set again, so the BIOS's own curves apply.\n" : "You can then edit the curve and press Check & apply.\n"),
                "Fan control method", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        { SelectMethod(_method); return; }

        if (_method == "direct") await Task.Run(() => DirectFan.Stop("switched to " + FanSettings.MethodName(m)));
        _method = m;
        S.AsusFanMethod = m;
        if (m != "bios") S.AsusCustomCurves = false;
        S.Save();
        if (m == "modes") await Task.Run(() => a.SetMode(Math.Max(0, S.AsusFanMode >= 0 ? S.AsusFanMode : a.Get(AsusAcpi.PerformanceMode)))); // re-setting the mode restores the BIOS curve
        ActivityLog.Add("Fans", "Fan control method → " + FanSettings.MethodName(m));
        Status.Text = m switch
        {
            "direct" => "Direct control selected – adjust the curve, then press Check & start direct control.",
            "bios" => "BIOS fan curve selected – adjust the curve, then press Check & apply.",
            _ => "Fan modes only – the BIOS runs the fans in the chosen mode.",
        };
        UpdateMethodUi();
    }

    private async void StopDirect_Click(object sender, RoutedEventArgs e)
    {
        await Task.Run(() => DirectFan.Stop("stopped by you"));
        S.AsusFanMethod = "modes"; S.Save();
        SelectMethod("modes");
        Status.Text = "Direct control stopped – fans are back on automatic (BIOS).";
    }

    private void LoadBios_Click(object sender, RoutedEventArgs e)
    {
        if (Asus is not { } a) return;
        int mode = Math.Max(0, a.Get(AsusAcpi.PerformanceMode));
        var cpu = a.ReadCurve(AsusAcpi.CpuFanCurve, mode);
        var gpu = a.ReadCurve(AsusAcpi.GpuFanCurve, mode);
        if (cpu == null || gpu == null) { Status.Text = "This laptop's BIOS didn't return its fan curves – custom curves may not be supported on this model."; return; }
        Set(cpu, gpu);
        Status.Text = $"Loaded the BIOS curves for {AsusAcpi.ModeName(mode)} – edit them, then press Check & apply.";
    }

    private void Defaults_Click(object sender, RoutedEventArgs e)
    {
        Set(FanCurve.Default(false), FanCurve.Default(true));
        Status.Text = "Safe default curves loaded (not applied yet).";
    }

    // ---------- Dell ----------

    private async void DellApply_Click(object sender, RoutedEventArgs e)
    {
        if (DellMode.SelectedItem is not string mode) return;
        Status.Text = "Applying…";
        var (ok, msg) = await DellThermal.SetModeAsync(mode, BiosPw.Password);
        BiosPw.Clear();
        if (ok) { S.DellThermalMode = mode; S.Save(); }
        Status.Text = msg;
    }

    // ---------- threshold ----------

    private void Guard_Changed(object sender, RoutedEventArgs e)
    {
        bool on = GuardOn.IsChecked == true;
        if (!on && S.ThermalGuardEnabled && !_loading &&
            SkinDialog.Show(Window.GetWindow(this), "Turn off the temperature guard?\n\nWithout it only the CPU's own limit (about 95–105 °C) applies. Keeping it on is recommended.",
                "Temperature guard", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        { GuardOn.IsChecked = true; return; }
        S.ThermalGuardEnabled = on; S.Save(); RefreshTarget();
        (FindName("ToolPageHeading") as PCOptimizer.Controls.PageHeader)?.RefreshChip();
        Status.Text = S.ThermalGuardEnabled ? $"Guard trigger set to {S.ThermalThreshold} °C." : "Temperature guard off.";
        UpdateGuardPill();
    }

    private void Threshold_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ThresholdText == null) return;
        ThresholdText.Text = $"{Threshold.Value:0} °C";
        if (_loading) return;
        S.ThermalThreshold = (int)Threshold.Value; S.Save(); RefreshTarget(); UpdateGuardPill();
    }

    internal static string Profiles(string json){
        using var data=System.Text.Json.JsonDocument.Parse(json);
        return string.Join("   /   ",data.RootElement.EnumerateObject()
          .Where(p=>System.Text.RegularExpressions.Regex.IsMatch(p.Name,@"^cpu_uv_\d+$")&&p.Value.ValueKind==System.Text.Json.JsonValueKind.Number)
          .Select(p=>$"Profile {p.Name[7..]} offset {p.Value}"));
    }
    void ReadUv(){
        UpdateCurve();
        var cpu=SystemMonitor.CpuName();
        try{
            var path=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"GHelper","config.json");
            var values=Profiles(System.IO.File.ReadAllText(path));
            UvProfiles.Text=cpu+"\n"+(values.Length==0?"No saved CPU offsets found.":values);
        }catch{UvProfiles.Text=cpu+"\nSaved profile data unavailable.";}
    }
    void RefreshUv(object sender,RoutedEventArgs e)=>ReadUv();
    (int Minutes,bool Gradual,double Temperature,double Speed,double Load)? baseline;
    void ClearUv(object sender,RoutedEventArgs e){
        if(_stressCts!=null||CurveTrial.Pending||!ConfirmCurve("Clear both comparisons and their baselines?"))return;
        curveBaseline=null;UvLive.Text="";UvComparison.Content=null;UpdateCurve();baseline=null;CompareUv.Text="Waiting for a baseline test.";}
    internal void CompareTest(int minutes,List<StressSample> samples,bool gradual=true){
        if(samples.Count==0||samples[^1].Second<minutes*60-2||samples.Any(s=>s.TempC==null||s.TempC>=StressTest.SafetyStopC)){
            CompareUv.Text="Incomplete test or missing thermal data. Baseline unchanged.";return;
        }
        var temp=samples.Max(s=>s.TempC!.Value);
        var speed=samples.Average(s=>s.Mhz);
        var load=samples.Average(s=>s.Load);
        if(baseline is not {} b){
            baseline=(minutes,gradual,temp,speed,load);
            CompareUv.Text=$"Baseline · {minutes} min · peak {temp:0.0} °C · average {speed:0} MHz · load {load:0}%";return;
        }
        if(gradual!=b.Gradual){CompareUv.Text="Use the same load profile as the baseline or clear it first.";return;}
        if(minutes!=b.Minutes){CompareUv.Text=$"Repeat with the baseline duration of {b.Minutes} min.";return;}
        CompareUv.Text=$"Peak {temp:0.0} °C ({temp-b.Temperature:+0.0;-0.0;0.0} °C) · average {speed:0} MHz ({speed-b.Speed:+0;-0;0} MHz) · load {load:0}% vs {b.Load:0}%";
    }
    // ---------- CPU stress test ----------

    private CancellationTokenSource? _stressCts;
    private readonly List<StressSample> _stress = new();

    private async void Stress_Click(object sender, RoutedEventArgs e)
    {
        if (_stressCts != null) { _stressCts.Cancel(); return; }
        if(CurveTrial.Pending||curveBusy)return;
        int minutes = StressDur.SelectedIndex switch { 0 => 1, 2 => 5, 3 => 10, _ => 3 };
        bool gradual=StressMode.SelectedIndex==0;
        if (SkinDialog.Show(Window.GetWindow(this),
                $"Run the CPU stress test for {minutes} minute(s)?\n\n"+
                (gradual?"Workload rises from 20% to 100% over 40 seconds.":"Full workload starts immediately.")+
                 $"\nHeat and fan noise may increase. The test stops at {StressTest.StopLimit(false):0} °C or on missing sensor data. You can stop at any time.",
                "CPU stress test", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _stressCts = new CancellationTokenSource();
        _stress.Clear();
        StressLive.Text="Checking sensors...";
        DrawStress();
        UpdateCurve();
        StressBtn.Content = "Stop";
        StressMode.IsEnabled = StressDur.IsEnabled = false;
        StressVerdict.Text = ""; StressDetails.Text = ""; ClearStressTiles();
        var progress = new Progress<StressSample>(smp =>
        {
            _stress.Add(smp);
            ShowStressSample(smp);
            StressLive.Text = $"Target {StressTest.Target(smp.Second,gradual)}%  /  {smp.Second / 60}:{smp.Second % 60:00} · load {smp.Load:0} % · {smp.Mhz / 1000:0.00} GHz · limit {smp.PerfLimit:0} %" +
                              (smp.TempC is { } t ? $" · {t:0} °C" : "") +
                              (ThermalGuard.Level > 0 ? $" · guard: {ThermalGuard.Describe}" : "");
            DrawStress();
        });
        try
        {
            var r = await StressTest.RunAsync(TimeSpan.FromMinutes(minutes), progress, _stressCts.Token,gradual);
            if(r.Completed)CompareTest(minutes,r.Samples,gradual);
            ReadUv();
            StressVerdict.Text = r.Verdict;
            StressDetails.Text = r.Details;
            ActivityLog.Add("Stress test", r.Verdict);
            RememberStress(r);
        }
        catch (Exception ex) { StressVerdict.Text = "❌ " + ex.Message; }
        if(_stress.Count==0)StressLive.Text="";
        _stressCts?.Dispose();
        _stressCts = null;
        UpdateCurve();
        StressBtn.Content = "Start stress test";
        StressMode.IsEnabled = StressDur.IsEnabled = true;
        ShowLastStress();
    }

    private void StressChart_SizeChanged(object sender, SizeChangedEventArgs e) => DrawStress();

    private void DrawStress()
    {
        double w = StressChart.ActualWidth, h = StressChart.ActualHeight;
        ClockLine.Points.Clear(); TempLine.Points.Clear();
        if (_stress.Count < 2 || w <= 0 || h <= 0) return;
        int total = Math.Max(_stress[^1].Second, (StressDur.SelectedIndex switch { 0 => 1, 2 => 5, 3 => 10, _ => 3 }) * 60);
        double maxMhz = Math.Max(1, _stress.Max(x => x.Mhz)) * 1.1;
        foreach (var p in _stress)
        {
            double x = w * p.Second / total;
            ClockLine.Points.Add(new Point(x, h - h * p.Mhz / maxMhz));
            if (p.TempC is { } t) TempLine.Points.Add(new Point(x, h - h * Math.Clamp((t - 30) / 70, 0, 1)));
        }
    }

    // ------------------------------------------------------------------ CPU & GPU speed limits

    private static ComboBoxItem Item(string text, int tag) => new() { Content = text, Tag = tag };
    private static int TagOf(ComboBox c) => c.SelectedItem is ComboBoxItem { Tag: int t } ? t : 0;
    private void PreviewCpu(object sender,RoutedEventArgs e)
    {
        if(sender is not Button { Tag:string key } || CpuMax.Items.Count==0 || CpuBoost.Items.Count==0)return;
        int target=0;
        if(key=="cool"){
            target=CpuMax.Items.OfType<ComboBoxItem>().Select(i=>i.Tag).OfType<int>()
                .Where(n=>n is >0 and <=2500).DefaultIfEmpty(0).Max();
            if(target==0){PreviewNote.Text="No supported speed at or below 2.5 GHz. Choose a speed manually.";return;}
        }
        Select(CpuMax,target);
        Select(CpuBoost,key=="fast"?0:1);
        PreviewNote.Text="Preview only. Select Apply to review the change.";
        MarkLimitState();
    }

    private static void Select(ComboBox c, int tag)
    {
        c.SelectedItem = c.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is int t && t == tag) ?? c.Items.OfType<ComboBoxItem>().FirstOrDefault();
    }

    private async Task LoadLimits()
    {
        int? baseMhz = await Task.Run(() => CpuLimits.BaseMhz.Value);
        CpuMax.Items.Clear();
        CpuMax.Items.Add(Item("No limit – full speed (default)", 0));
        int? top = CpuLimits.TopMhz;
        foreach (var mhz in CpuLimits.SpeedChoicesMhz)
        {
            if (top is int t && mhz >= t) continue; // the CPU can't run this fast, so the limit would do nothing
            string use = mhz switch
            {
                <= 1500 => "coolest, apps feel slow",
                <= 2000 => "very cool, a bit slow",
                <= 2500 => "cool, good for battery",
                <= 3000 => "cool & quiet, fine for everyday use",
                _ => "trims the hottest peaks",
            };
            bool needsTurbo = baseMhz is { } b && mhz > b + 50;
            CpuMax.Items.Add(Item($"{mhz / 1000.0:0.0} GHz – {use}" + (needsTurbo ? " (needs turbo on)" : ""), mhz));
        }
        if (S.CpuMaxMhz > 0 && !CpuLimits.SpeedChoicesMhz.Contains(S.CpuMaxMhz))
            CpuMax.Items.Add(Item($"{S.CpuMaxMhz / 1000.0:0.0} GHz", S.CpuMaxMhz));
        CpuBoost.Items.Clear();
        CpuBoost.Items.Add(Item("On – fastest, hottest", 0));
        CpuBoost.Items.Add(Item("Off", 1));

        var now = await CpuLimits.CurrentAsync();
        Select(CpuMax, now.maxMhz);
        if (CpuMax.SelectedItem is ComboBoxItem { Tag: int sel } && sel != now.maxMhz && now.maxMhz > 0)
        { CpuMax.Items.Add(Item($"{now.maxMhz / 1000.0:0.0} GHz", now.maxMhz)); Select(CpuMax, now.maxMhz); }
        Select(CpuBoost, now.boostOn == false ? 1 : 0);
        string topText = top is int tm ? $"This CPU: base {(baseMhz ?? 0) / 1000.0:0.0} GHz, up to {tm / 1000.0:0.0} GHz with turbo on. Speeds it can't reach aren't listed."
            : $"This CPU: base {(baseMhz ?? 0) / 1000.0:0.0} GHz. Its top turbo speed isn't known yet – press Check speed with turbo on and faster choices it can't reach will be hidden.";
        bool turboOff = now.boostOn == false;
        CpuTop.Text = (turboOff ? $"⚠ Turbo is off, so the CPU stays near {(baseMhz ?? 0) / 1000.0:0.0} GHz – a limit above that does nothing. Turn turbo on for full speed.\n" : "") + topText;
        CpuTop.SetResourceReference(TextBlock.ForegroundProperty, turboOff ? "WarnBrush" : "SubTextBrush");
        ShowTurboWarning(turboOff);
        appliedCpuMax = now.maxMhz; appliedBoostOff = now.boostOn == false;
        StateAssist.IsChecked=S.CpuStateAssist;
        StateAssist.IsEnabled=baseMhz>0;
        CpuLimitNow.Text=now.summary;
        SetLimitPill(now.maxMhz, now.boostOn);
        bool asusTemp = await Task.Run(() => GpuLimits.AsusTempSupported), asusBoost = await Task.Run(() => GpuLimits.AsusBoostSupported);
        GpuTemp.Items.Clear(); GpuTemp.Items.Add(Item("Laptop default", 0));
        foreach (var t in GpuLimits.TempChoices) GpuTemp.Items.Add(Item($"{t} °C", t));
        GpuBoost.Items.Clear(); GpuBoost.Items.Add(Item("Laptop default", 0));
        foreach (var w in GpuLimits.BoostChoices) GpuBoost.Items.Add(Item($"{w} W", w));
        Select(GpuTemp, S.GpuTempTarget); Select(GpuBoost, S.GpuDynamicBoost);
        GpuTemp.IsEnabled = asusTemp; GpuBoost.IsEnabled = asusBoost;
        AsusGpuRow.Visibility = asusTemp || asusBoost ? Visibility.Visible : Visibility.Collapsed;

        GpuClock.Items.Clear(); GpuClock.Items.Add(Item("No limit", 0));
        foreach (var c in GpuLimits.ClockChoices) GpuClock.Items.Add(Item($"{c} MHz", c));
        Select(GpuClock, S.GpuMaxClock);
        NvClockRow.Visibility = GpuLimits.NvidiaPresent ? Visibility.Visible : Visibility.Collapsed;

        bool anyGpu = asusTemp || asusBoost || GpuLimits.NvidiaPresent;
        GpuApplyBtn.IsEnabled = anyGpu;
        GpuLimitNow.Text = !anyGpu
            ? "No GPU controls on this PC: the temperature target and dynamic boost need an ASUS laptop with NVIDIA graphics, and the clock limit needs the NVIDIA driver."
            : "Saved: temperature target " + (S.GpuTempTarget > 0 ? $"{S.GpuTempTarget} °C" : "laptop default") +
              ", dynamic boost " + (S.GpuDynamicBoost > 0 ? $"{S.GpuDynamicBoost} W" : "laptop default") +
              ", top clock " + (S.GpuMaxClock > 0 ? $"{S.GpuMaxClock} MHz" : "no limit") + "." +
              (asusTemp ? "" : " (Temperature target: this laptop's firmware doesn't offer it.)");
        gpuHasTemp = asusTemp; gpuHasBoost = asusBoost; gpuHasClock = GpuLimits.NvidiaPresent;
        limitsRead = true;
        ShowGpuState();
        MarkLimitState();
    }

    private async void CheckClock_Click(object sender,RoutedEventArgs e){
        ClockCheck.IsEnabled=CpuApplyBtn.IsEnabled=false;
        try{
            ClockResult.Text="Reading Windows counters...";
            var now=await CpuLimits.CurrentAsync();
            CpuLimitNow.Text=now.summary;
            ClockResult.Text=await CpuLimits.Sample(now.maxMhz);
        }finally{ClockCheck.IsEnabled=CpuApplyBtn.IsEnabled=true;}
    }
    private async void CpuApply_Click(object sender, RoutedEventArgs e)
    {
        int mhz = TagOf(CpuMax);
        bool boostOff = TagOf(CpuBoost) == 1;
        int? baseMhz = CpuLimits.BaseMhz.Value;
        bool assist=StateAssist.IsChecked==true;
        int? limit=assist?CpuLimits.StateLimit(mhz,baseMhz):null;
        string warn = boostOff && baseMhz is { } b && mhz > b + 50
            ? $"\n\nNote: with turbo off the CPU can't go above its base speed ({b / 1000.0:0.0} GHz), so the {mhz / 1000.0:0.0} GHz limit won't be reached." : "";
        if (SkinDialog.Show(Window.GetWindow(this),
                "Change the CPU speed settings of the current Windows power plan?\n\n" +
                $"• Max CPU speed: {(mhz > 0 ? $"{mhz / 1000.0:0.0} GHz" : "no limit")}\n• Turbo boost: {(boostOff ? "off" : "on")}\n\n" +
                "This applies plugged in and on battery. Undo restores the saved plan values." + warn+
                (limit.HasValue?$"\n\nAlso cap maximum processor state at {limit}% or the original maximum if lower. Lower the minimum if necessary. This can slow applications and does not guarantee an exact frequency.":S.CpuStateAssist?"\n\nRestore the previous processor state range.":""),
                "CPU speed limit", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        ClockCheck.IsEnabled=CpuApplyBtn.IsEnabled = false;
        try
        {
            var (ok, msg) = await CpuLimits.ApplyAsync(mhz, boostOff,assist);
            Status.Text = msg;
            ClockResult.Text=ok?"Checking the clock...":"Settings unverified.";
            await LoadLimits();
            if(ok)ClockResult.Text=await CpuLimits.Sample(mhz);
        }
        finally { ClockCheck.IsEnabled=CpuApplyBtn.IsEnabled = true; }
    }

    private async void GpuApply_Click(object sender, RoutedEventArgs e)
    {
        int temp = GpuTemp.IsEnabled ? TagOf(GpuTemp) : S.GpuTempTarget;
        int boost = GpuBoost.IsEnabled ? TagOf(GpuBoost) : S.GpuDynamicBoost;
        int clock = NvClockRow.Visibility == Visibility.Visible ? TagOf(GpuClock) : S.GpuMaxClock;
        if (temp == S.GpuTempTarget && boost == S.GpuDynamicBoost && clock == S.GpuMaxClock) { Status.Text = "The GPU limits are already set like that."; return; }
        var lines = new List<string>();
        if (AsusGpuRow.Visibility == Visibility.Visible)
        {
            lines.Add("• Temperature target: " + (temp > 0 ? $"{temp} °C" : "laptop default"));
            lines.Add("• Dynamic boost: " + (boost > 0 ? $"{boost} W" : "laptop default"));
        }
        if (NvClockRow.Visibility == Visibility.Visible)
            lines.Add("• Max GPU clock: " + (clock > 0 ? $"{clock} MHz" : "no limit") + (clock != S.GpuMaxClock ? " (wakes the NVIDIA GPU once)" : ""));
        if (SkinDialog.Show(Window.GetWindow(this), "Change the GPU limits?\n\n" + string.Join("\n", lines) +
                "\n\nFusionDeck applies them again after a restart and after every fan-mode change. \"Restore GPU defaults\" puts the laptop's defaults back.",
                "GPU limits", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        GpuApplyBtn.IsEnabled = false;
        try
        {
            var (_, msg) = await GpuLimits.ApplyAsync(temp, boost, clock);
            Status.Text = msg;
            await LoadLimits();
        }
        finally { GpuApplyBtn.IsEnabled = true; }
    }

    private async void LimitsUndo_Click(object sender, RoutedEventArgs e)
    {
        bool cpu=sender==CpuUndoBtn;
        string prompt=cpu?"Restore the saved CPU speed, turbo and processor states on the original plan? GPU settings stay unchanged.":"Restore GPU clock, temperature target and dynamic boost to device defaults? CPU clock limits stay unchanged.";
        if(SkinDialog.Show(Window.GetWindow(this),prompt,cpu?"Restore CPU":"Restore GPU",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        CpuUndoBtn.IsEnabled=LimitsUndoBtn.IsEnabled=CpuApplyBtn.IsEnabled=GpuApplyBtn.IsEnabled=ClockCheck.IsEnabled=false;
        try {
            Status.Text=cpu?await CpuLimits.UndoAsync():await GpuLimits.UndoAsync();
            if(cpu)ClockResult.Text="";
            await LoadLimits();
        }finally{CpuUndoBtn.IsEnabled=LimitsUndoBtn.IsEnabled=CpuApplyBtn.IsEnabled=GpuApplyBtn.IsEnabled=ClockCheck.IsEnabled=true;}
    }
}
