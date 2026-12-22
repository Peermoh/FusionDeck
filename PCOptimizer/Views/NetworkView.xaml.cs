using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class NetworkView : UserControl
{
    private void FormatOutput(object sender,System.Windows.Controls.TextChangedEventArgs e)
    {
        if(NetResults==null)return;
        var lines=((System.Windows.Controls.TextBox)sender).Text.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        NetResults.Content=ToolkitView.ReportTable(["Step","Result"],[15,85],
            lines.Take(12).Select((line,i)=>new[]{(i+1).ToString(),line}),"Run a test, repair or benchmark to see results.");
    }
    public NetworkView()
    {
        InitializeComponent();
        DnsList.ItemsSource = NetworkService.Providers.Select(p => new DnsResult { Provider = p }).ToList();
        FormatOutput(Output,null!);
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

    private async void ResetDns_Click(object s, RoutedEventArgs e)
    {
        if (Confirm("Set DNS back to automatic (from your router) on all active network adapters?"))
            await Run(NetworkService.ResetDnsToAutomaticAsync);
    }

    private async void Ping_Click(object s, RoutedEventArgs e)
    {
        var target = PingTarget.Text.Trim();
        if (target.Length == 0) return;
        PingBtn.IsEnabled = false;
        PingResult.Text = $"Pinging {target} 20 times…";
        QualityMetrics.Content=null;
        try{
            var st=await NetworkService.PingTestAsync(target);
            bool noReply=st.LossPercent>=100;
            PingResult.Text=noReply?"No replies. The target may block ping. Try another host.":st.LossPercent>0?"Some probes were lost. Repeat with a different target.":"All 20 probes returned.";
            QualityMetrics.Content=ToolkitView.ReportTable(["Metric","Reading"],[1,1],new[]{
                new[]{"Average latency",noReply?"Unavailable":$"{st.AvgMs:0.0} ms"},
                new[]{"Range",noReply?"Unavailable":$"{st.MinMs:0} to {st.MaxMs:0} ms"},
                new[]{"Jitter",noReply?"Unavailable":$"{st.JitterMs:0.0} ms"},
                new[]{"Packet loss",$"{st.LossPercent:0}%"}});
        }catch(Exception ex){PingResult.Text="Test failed. "+ex.Message;}
        finally{PingBtn.IsEnabled=true;}

    }

    private static bool Confirm(string text) =>
        SkinDialog.Show(text, "Network", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
}
