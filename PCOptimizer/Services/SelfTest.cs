using System.IO;
using System.Management;
using System.Security.Principal;
using System.Text;

namespace PCOptimizer.Services;

public enum CheckState { Pass, Warn, Fail, Info }

public record CheckResult(CheckState State, string Name, string Detail)
{
    public string Icon => State switch { CheckState.Pass => "✔", CheckState.Warn => "⚠", CheckState.Fail => "✘", _ => "ℹ" };
    public string Color => State switch { CheckState.Pass => "#22C55E", CheckState.Warn => "#F59E0B", CheckState.Fail => "#EF4444", _ => "#94A3B8" };
}

/// <summary>Read-only checks of every feature against the real PC. Changes nothing. The report
/// leaves out the email address and secrets, and shortens the user-profile path.</summary>
public static class SelfTest
{
    public static async Task<List<CheckResult>> RunAsync(IProgress<CheckResult>? progress = null)
    {
        var results = new List<CheckResult>();
        async Task Check(string name, Func<Task<CheckResult>> run)
        {
            CheckResult r;
            try { r = await run(); }
            catch (Exception ex) { r = new CheckResult(CheckState.Fail, name, "Error: " + ex.Message); }
            r = r with { Name = name, Detail = Redact(r.Detail) };
            results.Add(r);
            progress?.Report(r);
        }
        CheckResult R(CheckState s, string d) => new(s, "", d);
        var S = AppSettings.Current;

        await Check("Windows", () => Task.FromResult(R(CheckState.Info, $"{SystemMonitor.OsName()} (build {Environment.OSVersion.Version.Build}), {(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")}")));
        await Check("Running as administrator", () => Task.FromResult(
            new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)
                ? R(CheckState.Pass, "Yes") : R(CheckState.Fail, "No – cleaning, firewall, fans and power plans need admin. Restart PC Optimizer and accept the admin prompt.")));
        await Check("Device", () => Task.Run(() => { var (m, mo) = DeviceInfo.Current.Value; return R(CheckState.Info, $"{m} {mo} · CPU: {SystemMonitor.CpuName()}"); }));

        // ---- performance ----
        await Check("Modern Standby", () => Task.FromResult(PerformanceService.IsModernStandby()
            ? R(CheckState.Info, "Yes – Windows limits power plans to Balanced; use power mode + fan mode instead")
            : R(CheckState.Info, "No – classic power plans available")));
        await Check("Power plans", async () =>
        {
            var plans = await PerformanceService.GetPowerPlansAsync();
            return plans.Count == 0 ? R(CheckState.Fail, "powercfg returned no plans")
                : R(CheckState.Pass, string.Join(", ", plans.Select(p => p.Display)));
        });
        await Check("Windows power mode", () => Task.FromResult(PerformanceService.GetPowerMode() is { } m
            ? R(CheckState.Pass, "Readable – current: " + m) : R(CheckState.Warn, "Not supported on this Windows")));
        await Check("System Restore", () => Task.Run(() =>
        {
            var pts = PerformanceService.GetRestorePoints();
            return pts.Count > 0 ? R(CheckState.Pass, $"{pts.Count} restore point(s), newest {pts[0].Created:g}")
                : R(CheckState.Warn, "No restore points – System Protection may be off for C:");
        }));

        // ---- thermals ----
        await Check("Temperature", () => Task.Run(() => TemperatureService.ReadCelsius() is { } t
            ? R(CheckState.Pass, $"{t:0} °C") : R(CheckState.Warn, "No sensor readable (gadget will show '--')")));
        await Check("Fan control", () => Task.Run(() =>
        {
            if (AsusAcpi.Instance is { } a)
            {
                int mode = a.Get(AsusAcpi.PerformanceMode);
                var cpu = a.FanRpm(AsusAcpi.CpuFan); var gpu = a.FanRpm(AsusAcpi.GpuFan);
                var curve = a.ReadCurve(AsusAcpi.CpuFanCurve, Math.Max(0, mode));
                return R(curve != null ? CheckState.Pass : CheckState.Warn,
                    $"ASUS ACPI OK · mode {(mode >= 0 ? AsusAcpi.ModeName(mode) : "unreadable")} (raw {mode}) · CPU temp {a.CpuTempC()?.ToString() ?? "n/a"} °C · GPU temp {a.GpuTempC()?.ToString() ?? "n/a"} · fans {cpu?.ToString() ?? "n/a"}/{gpu?.ToString() ?? "n/a"} rpm · " +
                    (curve != null ? "BIOS curve readable: " + string.Join(",", curve) : "BIOS curve NOT readable (curve editing unsupported)"));
            }
            if (DeviceInfo.IsAsus) return R(CheckState.Warn, "ASUS laptop but the ATKACPI driver isn't reachable – install/repair 'ASUS System Control Interface' (from ASUS support or Windows Update)");
            if (DeviceInfo.IsDell) return DellThermal.CctkPath is { } p
                ? R(CheckState.Pass, "Dell Command | Configure found") : R(CheckState.Warn, "Dell Command | Configure (cctk.exe) not installed");
            return R(CheckState.Info, "No supported fan control on this model");
        }));
        if (DeviceInfo.IsAsus)
        {
            await Check("Fan control method", () => Task.FromResult(R(CheckState.Info,
                FanSettings.MethodName(FanSettings.Method) + (DirectFan.Running ? " – running: " + DirectFan.LiveText : "") +
                (FanSettings.BiosIgnoresCurves ? " · this model is reported to ignore BIOS curves" : ""))));
            await Check("Direct fan control", () => Task.Run(() =>
            {
                string result = DirectFan.Running ? "Running" : DirectFan.Detect(); // Detect is read-only
                return R(DirectFan.Available || DirectFan.Running ? CheckState.Pass : CheckState.Warn,
                    result + (DirectFan.DllPath != null ? $" · library: {DirectFan.DllPath}" : ""));
            }));
            await Check("ASUS System Control Interface driver", () => Task.Run(() =>
            {
                var v = DirectFan.SciDriverVersion();
                if (v == null) return R(CheckState.Warn, "Not found – ASUS fan features need it (ASUS support site → Driver & Tools)");
                var saved = AsusDriverHelper.LatestBackup(v) is { } b ? $" · saved copy of driver {b.version} (Undo in the driver helper)" : "";
                return DirectFan.SciTooNew(v)
                    ? R(CheckState.Warn, $"Version {v} – versions from 3.1.41 on are reported to hide the fans from direct fan control; 3.1.38.0 is reported to work (Fans & Thermals → Install older ASUS driver)" + saved)
                    : R(CheckState.Pass, $"Version {v} (3.1.41.0 is reported to break direct fan control; 3.1.38.0 works)" + saved);
            }));
        }
        await Check("NVIDIA GPU temperature", () => Task.Run(() =>
            NvidiaGpu.SmiPath == null ? R(CheckState.Info, "nvidia-smi not found (no NVIDIA GPU, or driver not installed)")
            : AsusAcpi.Instance?.GpuTempC() is int g ? R(CheckState.Pass, $"{g} °C via ASUS sensor (GPU awake)")
            : R(CheckState.Info, "GPU asleep (normal on Optimus laptops). Not woken by the self-test – use Read now on Fans & Thermals")));
        await Check("Overheat guard", () => Task.FromResult(R(CheckState.Info, S.ThermalGuardEnabled ? $"On, threshold {S.ThermalThreshold} °C" : "Off")));

        // ---- network / firewall ----
        await Check("Windows Firewall", async () => await FirewallService.IsFirewallOnAsync()
            ? R(CheckState.Pass, "On") : R(CheckState.Fail, "Off – App Firewall blocks need Windows Firewall to be on"));
        await Check("App Firewall", () => Task.FromResult(R(S.NetworkGuardEnabled ? CheckState.Pass : CheckState.Info,
            $"{(S.NetworkGuardEnabled ? "Watching" : "Off")} · hold new apps {(S.HoldNewApps ? "on" : "off")} (no answer in {S.AskTimeoutSeconds}s → {S.NoAnswerAction}) · {S.NetApps.Count} apps known · {S.NetApps.Count(a => !a.Allowed)} blocked · {ConnectionLog.Entries.Count} log entries")));

        // ---- background / tray ----
        await Check("Startup watch", () => Task.FromResult(R(CheckState.Info,
            AppSettings.Current.WatchStartup ? $"On – {AppSettings.Current.KnownStartup.Count} startup entries known; new ones are reported in the tray" : "Off (Startup Apps → tick \"Tell me when an app adds itself\")")));
        await Check("Privacy switches", () => Task.Run(() =>
        {
            var t = PrivacyService.BuildTweaks();
            return R(CheckState.Info, $"{t.Count(x => x.IsOn)} of {t.Count} on" + (t.Any(x => x.IsOn) ? ": " + string.Join(", ", t.Where(x => x.IsOn).Select(x => x.Name)) : ""));
        }));
        await Check("Keep ASUS driver", () => Task.Run(() =>
        {
            if (!DeviceInfo.IsAsus) return R(CheckState.Info, "Not an ASUS PC");
            var ids = DriverLock.LockedIds();
            var v = DirectFan.SciDriverVersion();
            if (ids.Count == 0) return R(CheckState.Info, $"Off (driver {v ?? "not installed"}) – Fans & Thermals → Keep this ASUS driver");
            return S.DriverLockVersion.Length > 0 && v != null && v != S.DriverLockVersion
                ? R(CheckState.Warn, $"On, but the driver changed from {S.DriverLockVersion} to {v}")
                : R(CheckState.Pass, $"On – keeping {v} ({string.Join(", ", ids)})");
        }));
        await Check("Battery health", () => Task.Run(() =>
        {
            var b = BatteryHealth.Read();
            if (!b.Present) return R(CheckState.Info, "No battery");
            if (b.HealthPercent is not { } h) return R(CheckState.Info, "Battery found, but it doesn't report its capacity");
            return R(h >= 60 ? CheckState.Pass : CheckState.Warn, b.Summary);
        }));
        await Check("Tor", () => Task.Run(() =>
        {
            if (S.NetBackup != null && TorService.State == TorState.Off)
                return R(CheckState.Warn, "Proxy/DNS changes from an earlier Tor session are still saved – open Tor & VPN → Reset to put them back");
            var eng = TorService.TorExe() == null ? "not downloaded" : TorService.EngineText();
            var state = TorService.State == TorState.On ? $"ON ({(TorService.Mode == "pc" ? "whole PC" : "browsers & apps")}, SOCKS 127.0.0.1:{TorService.SocksPort})" : "off";
            return R(CheckState.Info, $"{eng} · whole-PC parts {(TorService.TunReady ? "ready" : "not downloaded")} · {state} · bridges: {S.TorBridges}");
        }));
        await Check("WireGuard", async () =>
        {
            if (WireGuardService.Exe == null) return R(CheckState.Info, "Not installed (Tor & VPN → WireGuard VPN → Install)");
            var t = await WireGuardService.TunnelsAsync();
            return R(CheckState.Info, $"Installed · {t.Count} tunnel(s) imported" + (t.Any(x => x.Running) ? " · connected: " + string.Join(", ", t.Where(x => x.Running).Select(x => x.Name)) : ""));
        });
        await Check("Start with Windows", async () =>
        {
            bool on = await AutoStart.IsEnabledAsync();
            return on == S.AutoStart ? R(CheckState.Pass, on ? "Scheduled task present" : "Off (as set)")
                : R(CheckState.Warn, $"Setting says {(S.AutoStart ? "on" : "off")} but the scheduled task is {(on ? "present" : "missing")} – toggle it in Settings");
        });
        await Check("Hotkeys", () => Task.FromResult(App.Instance.HotkeyProblems is { Length: > 0 } p
            ? R(CheckState.Warn, p.Replace("\n", "; "))
            : R(CheckState.Pass, $"Gadget {S.HotkeyGadget}, open {S.HotkeyOpen}, vault {S.HotkeyVault}, click-through {S.HotkeyClickThrough}")));
        await Check("Gadget", () => Task.FromResult(R(CheckState.Info, $"{(App.Instance.GadgetVisible ? "Showing" : "Hidden")}, click-through {(S.GadgetClickThrough ? "on" : "off")}")));

        // ---- vault / email ----
        await Check("Vault", () => Task.Run(() =>
        {
            if (!VaultService.Exists) return R(CheckState.Info, "Not set up");
            if (VaultService.KeyMissing) return R(CheckState.Fail, "vault.key is missing – unlock the vault (it's put back from this PC's copy) or restore it from a backup");
            var p = VaultService.Location;
            long size = VaultService.IsFolderVault
                ? Directory.EnumerateFiles(p, "*" + VaultStore.Ext).Sum(f => new FileInfo(f).Length)
                : new FileInfo(p).Length;
            var fmt = VaultService.IsFolderVault ? $"{Directory.EnumerateFiles(p, "*" + VaultStore.Ext).Count()} encrypted files" : "older single-file format – upgraded at next unlock";
            return VaultService.IsOnSystemDrive(p)
                ? R(CheckState.Warn, $"{p} ({Helpers.Format.Bytes(size)}, {fmt}) – on C:, a Windows reinstall could erase it; use Move vault, and keep a backup")
                : R(CheckState.Pass, $"{p} ({Helpers.Format.Bytes(size)}, {fmt})");
        }));
        await Check("Vault backups", () => Task.FromResult(VaultBackup.Health() is var h && !VaultService.Exists
            ? R(CheckState.Info, "No vault")
            : h.ok ? R(CheckState.Pass, h.text) : R(CheckState.Warn, h.text)));
        await Check("Recovery email", () => Task.FromResult(
            string.IsNullOrWhiteSpace(S.RegisteredEmail) ? R(CheckState.Warn, "No registered email – forgotten-hotkey/recovery emails can't be sent")
            : !EmailService.IsConfigured ? R(CheckState.Warn, "Email set but nothing can send it – Settings → Sign in with Google (or SMTP)")
            : R(CheckState.Pass, "Configured, sent " + EmailService.Route.Replace(S.Google.Email, "(account not shown)"))));

        // ---- housekeeping ----
        await Check("Settings folder", () => Task.Run(() =>
        {
            Directory.CreateDirectory(AppSettings.Folder);
            var probe = Path.Combine(AppSettings.Folder, ".selftest");
            File.WriteAllText(probe, "ok"); File.Delete(probe);
            return R(CheckState.Pass, "Writable: " + AppSettings.Folder);
        }));
        await Check("WMI", () => Task.Run(() =>
        {
            using var s = new ManagementObjectSearcher("SELECT Caption FROM Win32_OperatingSystem");
            return s.Get().Count > 0 ? R(CheckState.Pass, "Working") : R(CheckState.Fail, "No data");
        }));
        return results;
    }

    public static string Report(IEnumerable<CheckResult> results)
    {
        var ver = typeof(SelfTest).Assembly.GetName().Version;
        var sb = new StringBuilder();
        sb.AppendLine($"PC Optimizer {ver?.ToString(3)} self-test – {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine(new string('-', 60));
        foreach (var r in results) sb.AppendLine($"[{r.State.ToString().ToUpperInvariant(),-4}] {r.Name}: {r.Detail}");
        int fail = results.Count(r => r.State == CheckState.Fail), warn = results.Count(r => r.State == CheckState.Warn);
        sb.AppendLine(new string('-', 60));
        sb.AppendLine($"{fail} failed, {warn} warnings. No changes were made to this PC by the self-test.");
        return sb.ToString();
    }

    private static string Redact(string s)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3) s = s.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        var email = AppSettings.Current.RegisteredEmail;
        if (!string.IsNullOrWhiteSpace(email)) s = s.Replace(email, "<email>", StringComparison.OrdinalIgnoreCase);
        return s;
    }
}
