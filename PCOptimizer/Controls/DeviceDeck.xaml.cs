using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;
namespace PCOptimizer.Controls;
public partial class DeviceDeck : UserControl
{
    public DeviceDeck()
    {
        InitializeComponent();
        Loaded += async (_,_) => {
            Modes.IsEnabled = Lights.IsEnabled = Battery.IsEnabled = false;
            var hz = DisplayRate.Current();
            var rates = DisplayRate.Rates();
            Rates.ItemsSource = rates.Select(r => r + " Hz").ToArray();
            Rates.SelectedIndex = rates.IndexOf(hz);
            Rates.IsEnabled = ApplyHz.IsEnabled = rates.Count > 1;
            var data = await Task.Run(() => (mode:AsusAcpi.Instance?.Get(AsusAcpi.PerformanceMode),light:AsusControl.HasKeyboard,battery:BatteryLimit.Problem(),notice:DeviceTools.Conflict()));
            Modes.IsEnabled = data.mode is >= 0 and <= 2;
            Turbo.IsEnabled = AsusControl.OnCharger;
            Lights.IsEnabled = data.light;
            Battery.IsEnabled = data.battery == null;
            Battery.ToolTip = data.battery;
            ToolTipService.SetShowOnDisabled(Battery,true);
            Hint.Text = (Modes.IsEnabled ? AsusAcpi.ModeName(data.mode!.Value) + "  ·  " : "") + hz + " Hz  ·  " + (AsusControl.OnCharger ? "Plugged in" : "Battery") + "\n" + (data.notice.Length > 0 ? data.notice : "Unavailable controls are dimmed.");
        };
    }
    private static int TagValue(object sender) => int.Parse((string)((Button)sender).Tag);
    private async void Mode(object sender,RoutedEventArgs e)
    {
        if (AsusAcpi.Instance is not {} a) return;
        int n = TagValue(sender);
        if (n == 1 && !AsusControl.OnCharger) { Result.Text = "Connect the charger first."; return; }
        Modes.IsEnabled = false;
        if (!await Task.Run(()=>a.SetMode(n)))
        {
            Modes.IsEnabled=true;
            Result.Text="Firmware did not confirm the mode.";
            return;
        }
        AppSettings.Current.AsusFanMode = n; AppSettings.Current.Save();
        await Task.Run(() => FanSettings.ApplyAsus(a));
        Modes.IsEnabled = true;
        Result.Text = a.Get(AsusAcpi.PerformanceMode) == n ? AsusAcpi.ModeName(n) + " active" : "Mode change unconfirmed.";
        Hint.Text = AsusAcpi.ModeName(a.Get(AsusAcpi.PerformanceMode)) + "  ·  " + DisplayRate.Current() + " Hz";
    }
    private void Light(object sender,RoutedEventArgs e) => Result.Text = DeviceTools.Keyboard(TagValue(sender));
    private void Rate(object sender,RoutedEventArgs e)
    {
        if (Rates.SelectedItem is not string r || !int.TryParse(r.Split(' ')[0],out int hz)) return;
        if (AppSettings.Current.AsusRefreshAuto && SkinDialog.Show("Switch off automatic refresh rate and apply this rate?","Display",MessageBoxButton.YesNo)!=MessageBoxResult.Yes) return;
        if (!DisplayRate.Set(hz)) { Result.Text = "Windows refused that rate."; return; }
        AppSettings.Current.AsusRefreshAuto = false; AppSettings.Current.Save();
        Result.Text = $"Main display now reports {DisplayRate.Current()} Hz.";
    }
    private async void Limit(object sender,RoutedEventArgs e)
    {
        int n = TagValue(sender);
        Battery.IsEnabled = false;
        var (ok,msg) = await Task.Run(() => BatteryLimit.Set(n));
        if (ok) { AppSettings.Current.BatteryChargeLimit = n == 100 ? 0 : n; AppSettings.Current.Save(); }
        Battery.IsEnabled = true; Result.Text = msg;
    }
}
