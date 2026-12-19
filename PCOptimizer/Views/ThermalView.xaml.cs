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
        InitializeComponent(); ReadUv();UpdateMode();
        var (maker, model) = DeviceInfo.Current.Value;
        ModelText.Text = $"Detected: {(maker.Length > 0 ? maker : "unknown maker")} {model}";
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
        GuardOn.Content = "Keep the CPU below this temperature (fans to maximum, then slow the CPU down step by step)";
        GuardOn.IsChecked = S.ThermalGuardEnabled;
        Threshold.Value = Math.Clamp(S.ThermalThreshold, 60, 95);
        ThresholdText.Text = $"{Threshold.Value:0} °C";
        _loading = false;

        _timer.Tick += async (_, _) => await Tick();
        Loaded += async (_, _) =>
        {
            _timer.Start(); await Tick();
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
        GuardState.Text = !S.ThermalGuardEnabled ? "" : ThermalGuard.Level > 0 ? "● Working now: " + ThermalGuard.Describe : "● Watching – not limiting";
        if (Asus is { } a)
        {
            var r = await Task.Run(() => (a.CpuTempC(), a.GpuTempC(), a.FanRpm(AsusAcpi.CpuFan), a.FanRpm(AsusAcpi.GpuFan), a.Get(AsusAcpi.PerformanceMode)));
            CpuT.Text = r.Item1 is { } c ? $"{c} °C" : "–";
            CpuTherm.Set(r.Item1);
            CpuTNote.Text = r.Item1 is not { } cn ? "" : cn >= 90 ? "Very hot" : cn >= 80 ? "Hot – working hard" : cn >= 60 ? "Warm" : "Cool";
            Editor.LiveTemp = r.Item1;
            string FanValue(int? rpm)=>rpm switch{null=>"unavailable",0=>"0 RPM reported",_=>$"{rpm:N0} RPM"};
            LimitFans.Text=$"CPU fan  {FanValue(r.Item3)}    ·    GPU fan  {FanValue(r.Item4)}    ·    {DateTime.Now:T}"+
                (r.Item3==0||r.Item4==0?"\nFans may stop at low load. If temperatures rise and the fan stays off, stop heavy work and run MyASUS fan diagnostics.":"");
            await ShowGpu(r.Item2);
            CpuF.Text = r.Item3 is { } cf ? (cf == 0 ? "0" : $"{cf}") : "–";
            GpuF.Text = r.Item4 is { } gf ? (gf == 0 ? "0" : $"{gf}") : "–";
            // drawn fans that turn with the real speed
            CpuFan.SetRpm(r.Item3);
            GpuFan.SetRpm(r.Item4);
            ModeText.Text = r.Item5 >= 0 ? $"Current: {AsusAcpi.ModeName(r.Item5)}" + (r.Item5 > 2 ? " – not Silent/Balanced/Turbo; probably set by another utility. Press a mode to pick one." : "") : "";
            if (DirectFan.Running) ActiveText.Text = "Active: " + DirectFan.LiveText;
            else if (_method == "direct" && StopDirectBtn.Visibility == Visibility.Visible) UpdateMethodUi(); // it stopped itself
        }
        else
        {
            var t = await Task.Run(TemperatureService.ReadCelsius);
            CpuT.Text = t is { } c ? $"{c:0} °C" : "n/a";
            CpuTherm.Set(t);
            CpuF.Text = GpuF.Text = "n/a";LimitFans.Text="Fan telemetry unavailable on this device.";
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

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (Asus is not { } a || sender is not Button { Tag: string tag }) return;
        int requested = int.Parse(tag);
        if (!a.SetMode(requested))
        {
            Status.Text = "Firmware could not confirm this mode. Check Device Control and charger status.";
            return;
        }
        S.AsusFanMode = requested;
        S.Save();
        FanSettings.ApplyAsus(a); // mode + (if on) custom curves, which the BIOS resets on mode change
        Status.Text = $"Fan mode set to {AsusAcpi.ModeName(S.AsusFanMode)}." + (S.AsusCustomCurves ? " Custom curves re-applied." : "");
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
            "bios" when FanSettings.BiosIgnoresCurves => "⚠ On this model (FA506Q…) the BIOS is reported to ignore custom curves – they may have no effect. Direct control is the alternative.",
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
        MDirect.Content = ok ? "Direct control (experimental)" : "Direct control (unavailable – click for why)";
        MDirect.FontStyle = ok ? FontStyles.Normal : FontStyles.Italic; // dimmed by style, not by fading (fading made it hard to read)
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
        S.ThermalGuardEnabled = GuardOn.IsChecked == true; S.Save();
        Status.Text = S.ThermalGuardEnabled ? $"Watching: above {S.ThermalThreshold} °C the fans go to maximum cooling." : "Temperature threshold off.";
    }

    private void Threshold_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ThresholdText == null) return;
        ThresholdText.Text = $"{Threshold.Value:0} °C";
        if (_loading) return;
        S.ThermalThreshold = (int)Threshold.Value; S.Save();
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
        curveBaseline=null;UvLive.Text=UvComparison.Text="";UpdateCurve();baseline=null;CompareUv.Text="Waiting for a baseline test.";}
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
                "\nHeat and fan noise may increase. The test stops at 98 °C or on missing sensor data. You can stop at any time.",
                "CPU stress test", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _stressCts = new CancellationTokenSource();
        _stress.Clear();
        StressLive.Text="Checking sensors...";
        DrawStress();
        UpdateCurve();
        StressBtn.Content = "Stop";
        StressMode.IsEnabled = StressDur.IsEnabled = false;
        StressVerdict.Text = ""; StressDetails.Text = "";
        var progress = new Progress<StressSample>(smp =>
        {
            _stress.Add(smp);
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
        }
        catch (Exception ex) { StressVerdict.Text = "❌ " + ex.Message; }
        if(_stress.Count==0)StressLive.Text="";
        _stressCts?.Dispose();
        _stressCts = null;
        UpdateCurve();
        StressBtn.Content = "Start stress test";
        StressMode.IsEnabled = StressDur.IsEnabled = true;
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
    private static void Select(ComboBox c, int tag)
    {
        c.SelectedItem = c.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is int t && t == tag) ?? c.Items.OfType<ComboBoxItem>().FirstOrDefault();
    }

    private async Task LoadLimits()
    {
        int? baseMhz = await Task.Run(() => CpuLimits.BaseMhz.Value);
        CpuMax.Items.Clear();
        CpuMax.Items.Add(Item("No limit – full speed (default)", 0));
        foreach (var mhz in CpuLimits.SpeedChoicesMhz)
        {
            string use = mhz switch
            {
                <= 2000 => "coolest, apps feel slow",
                <= 2500 => "very cool, for battery",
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
        StateAssist.IsChecked=S.CpuStateAssist;
        StateAssist.IsEnabled=baseMhz>0;
        CpuLimitNow.Text=now.summary;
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
