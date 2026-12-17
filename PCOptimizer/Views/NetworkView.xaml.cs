using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class NetworkView : UserControl
{
    public NetworkView()
    {
        InitializeComponent();
        DnsList.ItemsSource = NetworkService.Providers.Select(p => new DnsResult { Provider = p }).ToList();
        UpdateCurrentDns();
    }

    private void UpdateCurrentDns()
    {
        var dns = NetworkService.CurrentDnsServers();
        CurrentDns.Text = $"Current DNS servers: {(dns.Length > 0 ? dns : "none")}";
    }

    private async Task Run(Func<Task<string>> action)
    {
        IsEnabled = false;
        Output.Text = "Working…";
        try { Output.Text = await action(); }
        finally { IsEnabled = true; UpdateCurrentDns(); }
    }

    private async void Flush_Click(object s, RoutedEventArgs e) => await Run(NetworkService.FlushDnsAsync);

    private async void Renew_Click(object s, RoutedEventArgs e)
    {
        if (Confirm("Your connection will drop for a few seconds while a new IP address is requested. Continue?"))
            await Run(NetworkService.RenewIpAsync);
    }

    private async void TcpReset_Click(object s, RoutedEventArgs e)
    {
        if (Confirm("Reset the TCP/IP stack to defaults? A restart is recommended afterwards."))
            await Run(NetworkService.ResetTcpIpAsync);
    }

    private async void FullReset_Click(object s, RoutedEventArgs e)
    {
        if (Confirm("Reset Winsock, TCP/IP and DNS cache?\n\nThis fixes most stubborn network problems, but VPN or proxy software may need to be reinstalled, and you MUST restart Windows afterwards."))
            await Run(NetworkService.ResetNetworkStackAsync);
    }

    private async void Bench_Click(object s, RoutedEventArgs e)
    {
        BenchBtn.IsEnabled = false;
        var progress = new Progress<string>(m => Output.Text = m);
        var results = await NetworkService.BenchmarkAsync(progress);
        DnsList.ItemsSource = results;
        DnsList.SelectedIndex = 0;
        Output.Text = $"Fastest: {results[0].Name} ({results[0].Display}). It is pre-selected – press \"Use selected DNS\" to switch.";
        BenchBtn.IsEnabled = true;
    }

    private async void ApplyDns_Click(object s, RoutedEventArgs e)
    {
        if (DnsList.SelectedItem is not DnsResult r) { Output.Text = "Select a DNS provider first."; return; }
        if (Confirm($"Switch all active network adapters to {r.Name} ({r.Servers})?"))
            await Run(() => NetworkService.SetDnsAsync(r.Provider));
    }

    private async void ResetDns_Click(object s, RoutedEventArgs e) => await Run(NetworkService.ResetDnsToAutomaticAsync);

    private async void Ping_Click(object s, RoutedEventArgs e)
    {
        var target = PingTarget.Text.Trim();
        if (target.Length == 0) return;
        PingBtn.IsEnabled = false;
        PingResult.Text = $"Pinging {target} 20 times…";
        var st = await NetworkService.PingTestAsync(target);
        PingResult.Text = st.LossPercent >= 100
            ? $"{target} did not respond (100% loss)."
            : $"Ping {st.AvgMs:0} ms (min {st.MinMs:0}, max {st.MaxMs:0})   ·   Jitter {st.JitterMs:0.0} ms   ·   Loss {st.LossPercent:0}%";
        PingBtn.IsEnabled = true;
    }

    private static bool Confirm(string text) =>
        SkinDialog.Show(text, "Network", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
}
