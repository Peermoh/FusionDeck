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

    private async Task LoadAsync()
    {
        _loading = true;
        var (maker, model) = DeviceInfo.Current.Value;
        ModelText.Text = $"{maker} {model} – controls this laptop's firmware doesn't offer are greyed out and marked \"Not supported on this model\".";
        var a = AsusAcpi.Instance;
        NotAsus.Visibility = DeviceInfo.IsAsus && a == null ? Visibility.Visible : Visibility.Collapsed;

        // read everything off the UI thread (each is a firmware call)
        var st = await Task.Run(() => new
        {
            ChargeProblem = BatteryLimit.Problem(), Conflict = DeviceTools.Conflict(), Mode = a?.Get(AsusAcpi.PerformanceMode) ?? -1,
            HasEco = AsusControl.HasEco, HasMux = AsusControl.HasMux, Gpu = AsusControl.CurrentGpuMode(),
            Ppt = AsusControl.HasPowerLimits,
            Od = AsusControl.HasOverdrive, OdOn = AsusControl.HasOverdrive && AsusControl.Overdrive,
            Kbd = AsusControl.HasKeyboard, KbdLevel = AsusControl.HasKeyboard ? AsusControl.KeyboardLevel : 0,
            Boot = AsusControl.HasBootSound, BootOn = AsusControl.HasBootSound && AsusControl.BootSoundOn,
        });

        bool available=st.Mode is >= 0 and <= 2;
        ModeCard.IsEnabled=available;
        ModeCard.Opacity=available ? 1 : 0.7;
        Detection.Text=!DeviceInfo.IsAsus ? "Windows display controls available. ASUS modes require an ASUS device." :
            a==null ? "ASUS interface unavailable. Reopen PC Optimizer after installing the driver." :
            available ? "Firmware reports "+AsusAcpi.ModeName(st.Mode) :
            "ASUS interface detected. Firmware did not report a recognized performance mode. Try Fn + F5, then recheck.";
        ModeTurbo.IsEnabled = AsusControl.OnCharger;
        ModeTurbo.ToolTip = ModeTurbo.IsEnabled ? null : "Connect the charger for Turbo.";
        ToolTipService.SetShowOnDisabled(ModeTurbo, true);
        Conflict.Text = st.Conflict;
        Conflict.Visibility = st.Conflict.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Support(Charge, st.ChargeProblem == null);
        ChargeSet.IsEnabled = Charge.IsEnabled;
        if (st.ChargeProblem != null) Charge.ToolTip = st.ChargeProblem;
        IdleBox.SelectedIndex = Math.Max(0, Array.IndexOf(DeviceTools.Timeouts, S.KeyboardIdleSeconds));
        int mode = st.Mode;
        ModeSilent.IsChecked = mode == AsusAcpi.ModeSilent; ModeBalanced.IsChecked = mode == AsusAcpi.ModeBalanced; ModeTurbo.IsChecked = mode == AsusAcpi.ModeTurbo;

        Support(GpuCard, st.HasEco);
        Support(GpuUlt, st.HasMux);
        GpuEco.IsChecked = !S.AsusGpuAuto && st.Gpu == AsusControl.GpuMode.Eco;
        GpuStd.IsChecked = !S.AsusGpuAuto && st.Gpu == AsusControl.GpuMode.Standard;
        GpuUlt.IsChecked = st.Gpu == AsusControl.GpuMode.Ultimate;
        GpuOpt.IsChecked = S.AsusGpuAuto && st.Gpu != AsusControl.GpuMode.Ultimate;
        GpuText.Text = $"Now: {st.Gpu}" + (S.AsusGpuAuto ? " (Optimized – switches by itself on battery / charger)" : "") +
                       (st.HasMux ? "" : ". This laptop has no MUX switch, so Ultimate isn't offered.");

        Support(PptCard, st.Ppt);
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

        Charge.Items.Clear();
        foreach (var p in new[] { 100, 90, 80, 70, 60 }) Charge.Items.Add(new ComboBoxItem { Content = p == 100 ? "No limit (100 %)" : $"{p} %", Tag = p });
        int lim = S.BatteryChargeLimit > 0 ? S.BatteryChargeLimit : 100;
        Charge.SelectedItem = Charge.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == lim) ?? Charge.Items[0];
        Support(Boot, st.Boot);
        Boot.IsChecked = st.BootOn;
        _loading = false;
    }

    /// <summary>Shows a control either way; one the firmware doesn't offer is greyed out with a "Not supported on this model" tag.</summary>
    private static void Support(FrameworkElement el, bool ok)
    {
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
                var t = new TextBlock { Text = "Not supported on this model", FontSize = 11, FontWeight = FontWeights.SemiBold };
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
        Status.Text = a.Get(AsusAcpi.PerformanceMode) == S.AsusFanMode ? $"Performance mode: {AsusAcpi.ModeName(S.AsusFanMode)}." : "Firmware did not confirm the mode change.";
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

    private async void Charge_Click(object sender, RoutedEventArgs e)
    {
        if (Charge.SelectedItem is not ComboBoxItem { Tag: int pct }) return;
        var (ok, msg) = await Task.Run(() => BatteryLimit.Set(pct));
        if (ok) { S.BatteryChargeLimit = pct >= 100 ? 0 : pct; S.Save(); }
        Status.Text = msg;
    }

    private void Boot_Click(object sender, RoutedEventArgs e) { AsusControl.SetBootSound(Boot.IsChecked == true); Status.Text = "Boot sound " + (Boot.IsChecked == true ? "on." : "off."); }
}
