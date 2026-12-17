using System.Security.Cryptography;
using System.Text;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>
/// Per-app blocking with Windows Defender Firewall rules. Rules live in Windows itself,
/// so a blocked app stays blocked even when PC Optimizer is closed.
/// </summary>
public static class FirewallService
{
    private static string RuleName(string path) =>
        "PCOptimizer Block " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..12];

    public static async Task<bool> BlockAsync(string path)
    {
        await UnblockAsync(path); // no duplicates
        var name = RuleName(path);
        var o = await ProcessRunner.RunAsync("netsh", $"advfirewall firewall add rule name=\"{name}\" dir=out action=block program=\"{path}\" enable=yes profile=any");
        var i = await ProcessRunner.RunAsync("netsh", $"advfirewall firewall add rule name=\"{name}\" dir=in action=block program=\"{path}\" enable=yes profile=any");
        bool ok = o.ExitCode == 0 && i.ExitCode == 0;
        ActivityLog.Add("App Firewall", ok ? $"Blocked {path}" : $"Could not block {path}: {o.Output} {i.Output}");
        return ok;
    }

    public static async Task<bool> UnblockAsync(string path)
    {
        var r = await ProcessRunner.RunAsync("netsh", $"advfirewall firewall delete rule name=\"{RuleName(path)}\"");
        return r.ExitCode == 0;
    }

    // ---------- strict mode: allow rules ----------

    private static string AllowName(string path) =>
        "PCOptimizer Allow " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..12];

    /// <summary>Outgoing allow rule (needed only while strict mode blocks everything else).</summary>
    public static async Task<bool> AllowAsync(string path)
    {
        if (AppSettings.Current.StrictEngine == "wfp") return await Task.Run(() => WfpFirewall.Permit(path));
        await DisallowAsync(path);
        var prog = path.Equals("System", StringComparison.OrdinalIgnoreCase) ? "System" : path;
        var r = await ProcessRunner.RunAsync("netsh", $"advfirewall firewall add rule name=\"{AllowName(path)}\" dir=out action=allow program=\"{prog}\" enable=yes profile=any");
        return r.ExitCode == 0;
    }

    public static async Task DisallowAsync(string path)
    {
        if (AppSettings.Current.StrictEngine == "wfp") { await Task.Run(() => WfpFirewall.Unpermit(path)); return; }
        await ProcessRunner.RunAsync("netsh", $"advfirewall firewall delete rule name=\"{AllowName(path)}\"");
    }

    /// <summary>Removes every allow rule PC Optimizer made (when strict mode is turned off).</summary>
    public static async Task RemoveAllAllowRulesAsync() =>
        await ProcessRunner.RunAsync("powershell", "-NoProfile -NonInteractive -Command \"Get-NetFirewallRule -DisplayName 'PCOptimizer Allow *' -ErrorAction SilentlyContinue | Remove-NetFirewallRule\"", 180_000);

    /// <summary>Outgoing default for all profiles: block (strict) or allow (Windows' normal setting).</summary>
    public static async Task<bool> SetOutboundDefaultAsync(bool block)
    {
        var r = await ProcessRunner.RunAsync("netsh", $"advfirewall set allprofiles firewallpolicy blockinbound,{(block ? "blockoutbound" : "allowoutbound")}");
        return r.ExitCode == 0;
    }

    public static async Task<bool> IsFirewallOnAsync()
    {
        var r = await ProcessRunner.RunAsync("netsh", "advfirewall show currentprofile state");
        return r.Output.Contains("ON", StringComparison.OrdinalIgnoreCase);
    }
}
