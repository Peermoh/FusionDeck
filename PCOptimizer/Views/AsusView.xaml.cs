using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class AsusView : UserControl
{
    private static AppSettings S => AppSettings.Current;
    private bool _loading = true;

    public AsusView()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadAsync();
    }

    private async void Recheck(object sender,RoutedEventArgs e)
    {
        if (!_loading) await LoadAsync();
    }

    private async void ServicesChanged(object? sender,EventArgs e)
    {
        if (!_loading) await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        var (maker, model) = DeviceInfo.Current.Value;
        ModelText.Text = DeviceInfo.Friendly;
        var a = AsusAcpi.Instance;
        NotAsus.Visibility = DeviceInfo.IsAsus && a == null ? Visibility.Visible : Visibility.Collapsed;

        // read everything off the UI thread (each is a firmware call)
        var st = await Task.Run(() => new
        {
            Conflict = DeviceTools.Conflict(), Preset = a?.ProbePreset() ?? (Mode:-1,Reason:"Control interface unavailable."),
            HasEco = AsusControl.HasEco, HasMux = AsusControl.HasMux, Gpu = AsusControl.CurrentGpuMode(),
            Ppt = AsusControl.HasPowerLimits,
            Od = AsusControl.HasOverdrive, OdOn = AsusControl.HasOverdrive && AsusControl.Overdrive,
            Kbd = AsusControl.HasKeyboard, KbdLevel = AsusControl.HasKeyboard ? AsusControl.KeyboardLevel : 0,
            Boot = AsusControl.HasBootSound, BootOn = AsusControl.HasBootSound && AsusControl.BootSoundOn,
        });

        // Some BIOSes (e.g. FA506QM) accept a mode but never report which one is on: then the one FusionDeck set is shown.
        bool reported=st.Preset.Mode is >= 0 and <= 2;
        bool silentBios=!reported&&a!=null&&st.Preset.Reason.StartsWith("This laptop's BIOS doesn't report",StringComparison.Ordinal);
        int shownMode=reported?st.Preset.Mode:silentBios&&S.AsusFanMode is >=0 and <=2?S.AsusFanMode:-1;
        bool available=reported||silentBios;
        ProfileOptions.IsEnabled=available;
        if (!DeviceInfo.IsAsus) ShowStatus("i","AccentLightBrush","Windows display controls available","ASUS modes need an ASUS laptop.");
        else if (a == null) ShowStatus("!","WarnBrush","ASUS control driver not reachable","Install ‘ASUS System Control Interface’, then reopen FusionDeck.");
        else if (reported) ShowStatus("✓","GoodBrush","Connected · "+AsusAcpi.ModeName(st.Preset.Mode)+" mode","");
        else if (silentBios) ShowStatus("✓","GoodBrush","Connected · fan mode "+AsusAcpi.ModeLabel(shownMode,true),
            shownMode<0?"Pick Silent, Balanced or Turbo below – FusionDeck sets it and re-applies it at every start.":"");
        else ShowStatus("!","WarnBrush","ASUS connected · fan mode not available",st.Preset.Reason+" Try Fn + F5, then Recheck device. If this persists, check ASUS System Control Interface in Device Manager.");
        if(DeviceInfo.IsAsus){
            string Flag(bool ok)=>ok?"Detected":"Not reported";
            CapabilityReport.Content=ToolkitView.ReportTable(["Control","Detection","What to check"],[26,25,49],new[]{
                new[]{"Fan mode",available?AsusAcpi.ModeLabel(shownMode,!reported):"Not available",!available?"Check fan RPM in Cooling > Live Sensors":AsusControl.OnCharger?"AC connected":"Connect AC for Turbo"},
                new[]{"CPU power limits",Flag(st.Ppt),st.Ppt?"Available in Performance":"Check the model and BIOS support"},
                new[]{"Keyboard brightness",Flag(st.Kbd),st.Kbd?"Use Keyboard Light":"Check ASUS hotkey support"},
                new[]{"Other controls",string.IsNullOrWhiteSpace(st.Conflict)?"No conflict reported":st.Conflict,"Use one tuning utility at a time"}
            });
        }
        QuietCard.Visibility = DeviceInfo.IsAsus && a != null ? Visibility.Visible : Visibility.Collapsed;
        ModeTurbo.IsEnabled = AsusControl.OnCharger;
        ModeTurbo.ToolTip = ModeTurbo.IsEnabled ? null : "Connect the charger for Turbo.";
        ToolTipService.SetShowOnDisabled(ModeTurbo, true);
        Conflict.Text = st.Conflict;
        Conflict.Visibility = st.Conflict.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        IdleBox.SelectedIndex = Math.Max(0, Array.IndexOf(DeviceTools.Timeouts, S.KeyboardIdleSeconds));
        int mode = shownMode;
        ModeSilent.IsChecked = mode == AsusAcpi.ModeSilent; ModeBalanced.IsChecked = mode == AsusAcpi.ModeBalanced; ModeTurbo.IsChecked = mode == AsusAcpi.ModeTurbo;

        Support(GpuCard, st.HasEco);
        Support(GpuUlt, st.HasMux);
        GpuEco.IsChecked = !S.AsusGpuAuto && st.Gpu == AsusControl.GpuMode.Eco;
        GpuStd.IsChecked = !S.AsusGpuAuto && st.Gpu == AsusControl.GpuMode.Standard;
        GpuUlt.IsChecked = st.Gpu == AsusControl.GpuMode.Ultimate;
        GpuOpt.IsChecked = S.AsusGpuAuto && st.Gpu != AsusControl.GpuMode.Ultimate;
        GpuText.Text = $"Now: {st.Gpu}" + (S.AsusGpuAuto ? " (Optimized – switches by itself on battery / charger)" : "") +
                       (st.HasMux ? "" : ". This laptop has no MUX switch, so Ultimate isn't offered.");

        PptCard.Visibility=Visibility.Visible;
        PowerUnavailable.Visibility=st.Ppt?Visibility.Collapsed:Visibility.Visible;
        PptCustom.Visibility=PptSliders.Visibility=st.Ppt?Visibility.Visible:Visibility.Collapsed;
        PptCustom.IsChecked = S.AsusSpl > 0;
        PptSliders.IsEnabled = S.AsusSpl > 0;
        Spl.Value = S.AsusSpl > 0 ? S.AsusSpl : 45; Sppt.Value = S.AsusSppt > 0 ? S.AsusSppt : 54; Fppt.Value = S.AsusFppt > 0 ? S.AsusFppt : 65;
        ShowPpt();

        MonitorBox.Items.Clear();
        int index = 0;
        foreach (var screen in System.Windows.Forms.Screen.AllScreens.OrderByDescending(m => m.Primary))
            MonitorBox.Items.Add(new ComboBoxItem { Content = $"Display {++index}" + (screen.Primary ? " (main)" : ""), Tag = screen });
        MonitorBox.SelectedIndex = 0;
        Support(Overdrive, st.Od);
        Overdrive.IsChecked = st.OdOn;

        Support(KbdCard, st.Kbd);
        foreach (var rb in new[] { Kbd0, Kbd1, Kbd2, Kbd3 }) rb.IsChecked = (string)rb.Tag == st.KbdLevel.ToString();

        Support(Boot, st.Boot);
        BootCard.Visibility = Boot.Visibility;
        Boot.IsChecked = st.BootOn;
        _loading = false;
    }

    /// <summary>Shows a control either way; one the firmware doesn't offer is greyed out with a "Not supported on this model" tag.</summary>
    private void ShowStatus(string icon, string brush, string text, string hint)
    {
        StatusIcon.Text = icon;
        Detection.Text = text;
        DetectionHint.Text = hint;
        DetectionHint.Visibility = hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusIcon.SetResourceReference(TextBlock.ForegroundProperty, brush);
        StatusCard.SetResourceReference(Border.BorderBrushProperty, brush);
        StatusCard.Background = TryFindResource(brush) is System.Windows.Media.SolidColorBrush c
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x20, c.Color.R, c.Color.G, c.Color.B)) : null;
    }

    private async void Quiet_Click(object sender, RoutedEventArgs e)
    {
        if (AsusAcpi.Instance is not { } a) return;
        if (!Ask("One-click quiet", "Make the laptop quiet?\n\n• Switch to Silent mode\n• Stop running ASUS services that can override fans and modes (Armoury Crate, fan control, lighting, helpers). ASUS Optimization keeps running so Fn keys work.\n\nServices start again after a restart, or press Undo.")) return;
        QuietOn.IsEnabled = false;
        try
        {
            string services = await AsusServices.StopForQuietAsync();
            bool ok = await Task.Run(() => a.SetMode(AsusAcpi.ModeSilent));
            if (ok) { S.AsusFanMode = AsusAcpi.ModeSilent; S.Save(); await Task.Run(() => FanSettings.ApplyAsus(a)); }
            Status.Text = (ok ? "Silent mode on. " : "Firmware did not confirm Silent mode. ") + services;
            ActivityLog.Add("One-click quiet", Status.Text);
        }
        finally { QuietOn.IsEnabled = true; await LoadAsync(); }
    }

    private async void QuietUndo_Click(object sender, RoutedEventArgs e)
    {
        if (AsusAcpi.Instance is not { } a) return;
        QuietOff.IsEnabled = false;
        try
        {
            string services = await AsusServices.StartAgainAsync();
            bool ok = await Task.Run(() => a.SetMode(AsusAcpi.ModeBalanced));
            if (ok) { S.AsusFanMode = AsusAcpi.ModeBalanced; S.Save(); await Task.Run(() => FanSettings.ApplyAsus(a)); }
            Status.Text = (ok ? "Balanced mode on. " : "Firmware did not confirm Balanced mode. ") + services;
        }
        finally { QuietOff.IsEnabled = true; await LoadAsync(); }
    }

    private static void Support(FrameworkElement el, bool ok)
    {
        if (!ok && S.HideUnsupported) { el.Visibility = Visibility.Collapsed; return; }
        el.Visibility = Visibility.Visible;
        el.IsEnabled = ok;
        el.Opacity = ok ? 1 : 0.55;
        ToolTipService.SetShowOnDisabled(el, true);
        el.ToolTip = ok ? null : "Not supported on this model – the laptop's firmware doesn't offer this control.";
        if (el is Border { Child: Panel p })
        {
            var tag = p.Children.OfType<Border>().FirstOrDefault(b => (b.Tag as string) == "unsupported");
            if (tag == null && !ok)
            {
                var t = new TextBlock { Text = "Not supported on this model", FontSize = 12, FontWeight = FontWeights.SemiBold };
                t.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
                tag = new Border { Tag = "unsupported", Child = t, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(8) };
                tag.SetResourceReference(Border.BackgroundProperty, "WarnBgBrush");
                p.Children.Insert(0, tag);
            }
            if (tag != null) tag.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        }
        else if (el is ContentControl c && c.Content is string txt)
        {
            const string mark = "  (not supported on this model)";
            c.Content = ok ? txt.Replace(mark, "") : (txt.Contains(mark) ? txt : txt + mark);
        }
    }

    private bool Ask(string title, string text) =>
        SkinDialog.Show(Window.GetWindow(this), text, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private async void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (AsusAcpi.Instance is not { } a || sender is not RadioButton { Tag: string tag }) return;
        if (tag == "1" && !AsusControl.OnCharger) { Status.Text = "Connect the charger for Turbo."; await LoadAsync(); return; }
        int requested=int.Parse(tag);
        if (!await Task.Run(()=>a.SetMode(requested)))
        {
            Status.Text="Firmware did not confirm the requested mode.";
            await LoadAsync();
            return;
        }
        S.AsusFanMode=requested; S.Save();
        await Task.Run(() => FanSettings.ApplyAsus(a)); // mode, then curves / GPU values / power limits again
        await LoadAsync();
        Status.Text = $"Performance mode: {AsusAcpi.ModeName(S.AsusFanMode)}." + (a.ModeReadBack ? "" : " The firmware accepted it; this laptop doesn't report the active preset back.");
    }

    private async void Gpu_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag }) return;
        var now = await Task.Run(AsusControl.CurrentGpuMode);
        string text = tag switch
        {
            "eco" => "Switch the NVIDIA GPU off (Eco)?\n\nClose games and apps that use the NVIDIA GPU first – they would be closed or crash. The screen may flicker for a moment.",
            "standard" => now == AsusControl.GpuMode.Ultimate ? "Switch to Standard? Windows must restart to finish." : "Switch to Standard (the NVIDIA GPU wakes up when needed)?",
            "ultimate" => "Switch to Ultimate (screen wired to the NVIDIA GPU)?\n\nWindows must restart to finish. Battery life is shorter in this mode.",
            _ => "Use Optimized?\n\nOn battery the NVIDIA GPU is switched off (Eco) – but only when no game is using it; on the charger it's back to Standard.",
        };
        if (!Ask("GPU mode", text)) { await LoadAsync(); return; }
        S.AsusGpuAuto = tag == "optimized"; S.Save();
        if (tag == "optimized")
        {
            if (now == AsusControl.GpuMode.Ultimate) { var r0 = await Task.Run(() => AsusControl.SetGpuMode(AsusControl.GpuMode.Standard)); Status.Text = r0.message + " Optimized starts after the restart."; }
            else { await AsusControl.ApplyAutoAsync(); Status.Text = "Optimized: Eco on battery, Standard on the charger."; }
        }
        else
        {
            var mode = tag switch { "eco" => AsusControl.GpuMode.Eco, "ultimate" => AsusControl.GpuMode.Ultimate, _ => AsusControl.GpuMode.Standard };
            var (_, restart, msg) = await Task.Run(() => AsusControl.SetGpuMode(mode));
            Status.Text = msg;
            if (restart && Ask("Restart now?", msg + "\n\nRestart Windows now? Save your work first."))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("shutdown", "/r /t 5") { CreateNoWindow = true, UseShellExecute = false });
        }
        await LoadAsync();
    }

    private void ShowPpt()
    {
        SplText.Text = $"{Spl.Value:0} W"; SpptText.Text = $"{Sppt.Value:0} W"; FpptText.Text = $"{Fppt.Value:0} W";
    }

    private void Ppt_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Spl == null || Sppt == null || Fppt == null || SplText == null) return;
        // keep sustained ≤ slow boost ≤ fast boost
        if (sender == Spl) { if (Sppt.Value < Spl.Value) Sppt.Value = Spl.Value; if (Fppt.Value < Spl.Value) Fppt.Value = Spl.Value; }
        else if (sender == Sppt) { if (Spl.Value > Sppt.Value) Spl.Value = Sppt.Value; if (Fppt.Value < Sppt.Value) Fppt.Value = Sppt.Value; }
        else if (sender == Fppt) { if (Sppt.Value > Fppt.Value) Sppt.Value = Fppt.Value; if (Spl.Value > Fppt.Value) Spl.Value = Fppt.Value; }
        ShowPpt();
    }

    private async void PptCustom_Click(object sender, RoutedEventArgs e)
    {
        PptSliders.IsEnabled = PptCustom.IsChecked == true;
        if (PptCustom.IsChecked != true && S.AsusSpl > 0)
        {
            if (!Ask("CPU power limits", "Go back to the fan mode's own power limits?")) { PptCustom.IsChecked = true; PptSliders.IsEnabled = true; return; }
            Status.Text = await Task.Run(() => AsusControl.SetPowerLimits(0, 0, 0));
        }
    }

    private async void PptApply_Click(object sender, RoutedEventArgs e)
    {
        int spl = (int)Spl.Value, sppt = (int)Sppt.Value, fppt = (int)Fppt.Value;
        if (!Ask("CPU power limits", $"Set the CPU power limits?\n\n• Sustained: {spl} W\n• Slow boost: {sppt} W\n• Fast boost: {fppt} W\n\nThey are re-applied after every fan-mode change. Untick \"Use my own power limits\" to go back.")) return;
        Status.Text = await Task.Run(() => AsusControl.SetPowerLimits(spl, sppt, fppt));
    }

    private void PptCool_Click(object sender, RoutedEventArgs e) { Fppt.Value = 55; Sppt.Value = 45; Spl.Value = 35; }

    private void IdleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || IdleBox.SelectedIndex < 0) return;
        S.KeyboardIdleSeconds = DeviceTools.Timeouts[IdleBox.SelectedIndex]; S.Save();
        DeviceTools.ConfigureIdle();
    }
    private string? MonitorName => (MonitorBox.SelectedItem as ComboBoxItem)?.Tag is System.Windows.Forms.Screen m ? m.DeviceName : null;
    private void MonitorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MonitorBox.SelectedItem is not ComboBoxItem { Tag: System.Windows.Forms.Screen m }) return;
        var rates = DisplayRate.Rates(m.DeviceName);
        Rate.Items.Clear();
        foreach (int r in rates) Rate.Items.Add(new ComboBoxItem { Content = $"{r} Hz", Tag = r });
        var hz = DisplayRate.Current(m.DeviceName);
        Rate.SelectedIndex = rates.IndexOf(hz);
        RateSet.IsEnabled = Rate.IsEnabled = rates.Count > 1;
        RateAuto.IsEnabled = m.Primary && Rate.IsEnabled;
        RateAuto.IsChecked = m.Primary && S.AsusRefreshAuto;
        ScreenText.Text = $"{DisplayRate.Resolution(m.DeviceName)}  ·  {hz} Hz" + (rates.Count <= 1 ? "  ·  No other rates reported" : "") + (m.Primary ? "" : "  ·  Automatic switching applies to the main display only");
    }

    private void Rate_Click(object sender, RoutedEventArgs e)
    {
        if (Rate.SelectedItem is not ComboBoxItem { Tag: int hz }) return;
        if (MonitorName == null || !DisplayRate.Set(hz, MonitorName)) { Status.Text = "Windows refused this display mode."; return; }
        if (S.AsusRefreshAuto && RateAuto.IsEnabled) { S.AsusRefreshAuto = false; S.Save(); RateAuto.IsChecked = false; }
        MonitorChanged(this, null!); Status.Text = $"Display now reports {DisplayRate.Current(MonitorName)} Hz.";
        ActivityLog.Add("ASUS", Status.Text);
    }

    private async void RateAuto_Click(object sender, RoutedEventArgs e)
    {
        S.AsusRefreshAuto = RateAuto.IsChecked == true; S.Save();
        if (S.AsusRefreshAuto) await AsusControl.ApplyAutoAsync();
        Status.Text = S.AsusRefreshAuto ? "Refresh rate now follows the charger: highest when plugged in, lowest (60 Hz) on battery." : "Automatic refresh rate is off.";
        await LoadAsync();
    }

    private void Overdrive_Click(object sender, RoutedEventArgs e) { AsusControl.SetOverdrive(Overdrive.IsChecked == true); Status.Text = "Panel overdrive " + (Overdrive.IsChecked == true ? "on." : "off."); }

    private void Kbd_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string t }) { Status.Text = DeviceTools.Keyboard(int.Parse(t)); }
    }

    private void Boot_Click(object sender, RoutedEventArgs e) { AsusControl.SetBootSound(Boot.IsChecked == true); Status.Text = "Boot sound " + (Boot.IsChecked == true ? "on." : "off."); }
}
