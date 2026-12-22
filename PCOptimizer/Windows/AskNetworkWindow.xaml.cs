using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PCOptimizer.Services;

namespace PCOptimizer.Windows;

public partial class AskNetworkWindow : Window
{
    private readonly NetApp _app;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private int _left;
    private bool _done;

    public AskNetworkWindow(NetApp app)
    {
        InitializeComponent();
        _app = app;
        AppName.Text = app.Name;
        AppPath.Text = app.Path + (app.LastDestination.Length > 0 ? "\nTrying to reach: " + app.LastDestination : "");
        if (app.AskReason.Length > 0) { ReasonText.Text = app.AskReason; ReasonText.Visibility = Visibility.Visible; }
        _left = Math.Clamp(AppSettings.Current.AskTimeoutSeconds, 15, 3600);

        bool held = NetworkGuard.IsHeld(app);
        StateBox.Background = (Brush)FindResource(held ? "DangerBgBrush" : "WarnBgBrush");
        StateBox.BorderBrush = (Brush)FindResource(held ? "BadBrush" : "WarnBrush");
        StateText.Text = held
            ? AppSettings.Current.FirewallStrict
                ? $"⛔ {app.Name} is BLOCKED (strict mode blocks every app you haven't allowed). Allow lets it online."
                : $"⛔ {app.Name} is BLOCKED until you answer. It can't reach the internet while this window is open."
            : $"⚠ {app.Name} is ALLOWED while you decide (\"Hold new apps until I answer\" is off in App Firewall).";
        LaterBtn.Content = held ? "Keep blocked for now" : "Decide later";
        UpdateCountdown();

        _timer.Tick += async (_, _) =>
        {
            if (--_left > 0) { UpdateCountdown(); return; }
            _timer.Stop();
            _done = true;
            await NetworkGuard.NoAnswerAsync(_app);
            Close();
        };
        _timer.Start();

        var wa = SystemParameters.WorkArea;
        Loaded += (_, _) => { Left = wa.Right - ActualWidth - 16; Top = wa.Bottom - ActualHeight - 16; };
        // closing with ✕ counts as "decide later"
        Closing += (_, _) => { _timer.Stop(); if (!_done) { _done = true; LaterLog(); } };
    }

    private void UpdateCountdown()
    {
        string t = _left >= 60 ? $"{_left / 60}:{_left % 60:00}" : $"{_left} s";
        bool held = NetworkGuard.IsHeld(_app);
        CountdownText.Text = (held, AppSettings.Current.NoAnswerAction) switch
        {
            (true, "allow") => $"If you don't answer in {t}, it will be ALLOWED this time (your setting) and you'll be asked again next time.",
            (true, _) => $"If you don't answer in {t}, it STAYS BLOCKED until FusionDeck restarts, then you'll be asked again.",
            _ => $"If you don't answer in {t}, it stays allowed and you'll be asked again next time.",
        };
    }

    private async Task Decide(bool allow)
    {
        if (_done) return;
        _done = true; _timer.Stop();
        await NetworkGuard.DecideAsync(_app, allow, Remember.IsChecked == true);
        Close();
    }

    private async void Allow_Click(object s, RoutedEventArgs e) => await Decide(true);
    private async void Block_Click(object s, RoutedEventArgs e) => await Decide(false);
    private void Later_Click(object s, RoutedEventArgs e) => Close();

    /// <summary>For "Capture every screen": the prompt as it looks, for a made-up program. No countdown, and closing it
    /// decides nothing, logs nothing and changes no firewall rule.</summary>
    internal static AskNetworkWindow Preview()
    {
        var w = new AskNetworkWindow(new NetApp { Name = "Example app", Path = @"C:\Program Files\Example\example.exe", LastDestination = "example.com (203.0.113.10)" });
        w._timer.Stop();
        w._done = true;
        return w;
    }

    private void LaterLog() => ConnectionLog.Add(_app, NetworkGuard.IsHeld(_app)
        ? "Decide later – stays blocked until FusionDeck restarts"
        : "Decide later – allowed for now");
}
