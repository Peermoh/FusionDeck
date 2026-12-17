using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using PCOptimizer.Services;

namespace PCOptimizer.Windows;

/// <summary>Guided install of an older ASUS System Control Interface driver. See <see cref="AsusDriverHelper"/>.</summary>
public partial class DriverHelperWindow : Window
{
    private SciDevice? _device;
    private DriverPackage? _pkg;
    private bool _busy;

    public DriverHelperWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshDevice();
    }

    private void Step(string s) => Dispatcher.Invoke(() => { Log.AppendText($"{DateTime.Now:HH:mm:ss}  {s}\n"); Log.ScrollToEnd(); });

    private async Task RefreshDevice()
    {
        CurrentText.Text = "Looking for the ASUS System Control Interface driver…";
        _device = await Task.Run(AsusDriverHelper.FindDevice);
        if (_device == null)
        {
            CurrentText.Text = "The ASUS System Control Interface device wasn't found on this PC, so there's nothing to change. (Is MyASUS / the ASUS SCI driver installed?)";
            CurrentText.Foreground = (Brush)FindResource("BadBrush");
        }
        else
        {
            bool tooNew = AsusDriverHelper.IsTooNew(_device.Version);
            CurrentText.Text = $"Your driver now: {_device.Version ?? "unknown"} ({_device.InfName})" +
                               (tooNew ? " – this version hides the fans from direct control." : " – this version is older than 3.1.41, so it's not the cause. You probably don't need this helper.");
            CurrentText.Foreground = (Brush)FindResource(tooNew ? "WarnBrush" : "GoodBrush");
        }
        var b = AsusDriverHelper.LatestBackup(_device?.Version);
        UndoBtn.IsEnabled = b != null && _device != null;
        UndoText.Text = b is { } x ? $"Saved copy available: driver {x.version}." : "No saved copy yet – one is made automatically before installing.";
    }

    // ---------- 1 · download ----------

    private static void Open(string url)
    {
        if (!UserLaunch.Url(url)) try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private void Catalog_Click(object s, RoutedEventArgs e) =>
        Open("https://www.catalog.update.microsoft.com/Search.aspx?q=ASUS%20System%20Control%20Interface%203.1.38.0");

    private void Asus_Click(object s, RoutedEventArgs e) => Open("https://www.asus.com/support/download-center/");

    // ---------- 2 · choose + check ----------

    private async void PickFile_Click(object s, RoutedEventArgs e)
    {
        var d = new OpenFileDialog
        {
            Title = "Choose the downloaded ASUS System Control Interface driver",
            Filter = "Driver package (*.cab;*.zip;*.inf)|*.cab;*.zip;*.inf|Installer (*.exe)|*.exe|All files|*.*",
        };
        if (d.ShowDialog(this) == true) await CheckPicked(d.FileName);
    }

    private async void PickFolder_Click(object s, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "Choose the folder with the extracted driver" };
        if (d.ShowDialog(this) == true) await CheckPicked(d.FolderName);
    }

    private async Task CheckPicked(string path)
    {
        if (_busy) return;
        _busy = true;
        _pkg = null;
        InstallBtn.IsEnabled = false;
        CheckText.Foreground = (Brush)FindResource("TextBrush");
        CheckText.Text = "Checking (nothing is changed)…";
        try
        {
            Step("Checking " + path);
            var (inf, msg) = await AsusDriverHelper.LocateInfAsync(path, _device);
            Step(msg);
            if (inf == null) { Bad(msg); return; }
            _pkg = await AsusDriverHelper.CheckAsync(inf, _device);
            var lines = new List<string>
            {
                $"Driver file: {System.IO.Path.GetFileName(_pkg.InfPath)}",
                $"Version: {_pkg.Version ?? "unknown"}",
                $"Signed by: {(_pkg.Signer ?? "–")}{(_pkg.SignatureValid ? "  ✔ valid" : "")}",
                $"For your device: {(_pkg.MatchesDevice ? "yes ✔" : "no")}",
            };
            lines.AddRange(_pkg.Problems.Select(p => "✖ " + p));
            lines.AddRange(_pkg.Warnings.Select(w => "⚠ " + w));
            if (_pkg.CanInstall) lines.Add("✔ Checks passed – you can install it in step 3.");
            CheckText.Text = string.Join("\n", lines);
            CheckText.Foreground = (Brush)FindResource(_pkg.CanInstall ? (_pkg.Warnings.Count > 0 ? "WarnBrush" : "GoodBrush") : "BadBrush");
            InstallBtn.IsEnabled = _pkg.CanInstall;
            Step(_pkg.CanInstall ? "Package passed the checks." : "Package failed: " + string.Join(" / ", _pkg.Problems));
        }
        catch (Exception ex) { Bad("Check failed: " + ex.Message); }
        finally { _busy = false; }

        void Bad(string m) { CheckText.Text = "✖ " + m; CheckText.Foreground = (Brush)FindResource("BadBrush"); }
    }

    // ---------- 3 · install ----------

    private async void Install_Click(object s, RoutedEventArgs e)
    {
        if (_busy || _pkg is not { CanInstall: true } pkg || _device is not { } dev) return;
        var warn = pkg.Warnings.Count > 0 ? "\n\n⚠ " + string.Join("\n⚠ ", pkg.Warnings) : "";
        if (SkinDialog.Show(this,
                $"Replace ASUS System Control Interface driver {dev.Version} with {pkg.Version}?\n\n" +
                "PC Optimizer will:\n" +
                "1. make a System Restore point\n" +
                $"2. save a copy of driver {dev.Version} (for \"Put back my previous driver\")\n" +
                $"3. install {pkg.Version} (forced, because it's older)\n" +
                "4. check the result – a restart will most likely be needed\n\n" +
                "Fn keys, battery charge limit or MyASUS features may behave differently with the older driver." + warn,
                "Install older ASUS driver", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        _busy = true;
        InstallBtn.IsEnabled = false;
        ResultText.Foreground = (Brush)FindResource("TextBrush");
        try
        {
            if (DirectFan.Running) { Step("Handing fans back to automatic first…"); await Task.Run(() => DirectFan.Stop("installing a different ASUS driver")); }

            Step("Making a System Restore point…");
            ResultText.Text = "Making a restore point (can take a minute)…";
            var (rpOk, rpMsg) = await PerformanceService.CreateRestorePointAsync();
            Step(rpOk ? "Restore point made." : "Restore point failed: " + rpMsg.Trim());
            if (!rpOk && SkinDialog.Show(this,
                    "Windows couldn't make a restore point:\n" + rpMsg.Trim() +
                    "\n\nContinue anyway? (Not recommended – a saved copy of your driver is still made, and Device Manager's Roll Back would still work.)",
                    "Restore point failed", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            { Finish("Stopped before changing anything.", "WarnBrush"); return; }

            Step($"Saving a copy of driver {dev.Version}…");
            ResultText.Text = "Saving a copy of your current driver…";
            var (bOk, where) = await AsusDriverHelper.BackupCurrentAsync(dev);
            if (!bOk) { Step("Backup failed: " + where); Finish("Stopped: couldn't save a copy of your current driver, so nothing was installed.\n" + where, "BadBrush"); return; }
            Step("Saved to " + where);

            Step($"Installing {pkg.Version}…");
            ResultText.Text = $"Installing {pkg.Version}…";
            var (ok, reboot, msg) = await DriverLock.WithoutLockAsync(() => Task.Run(() => AsusDriverHelper.ForceInstall(pkg.InfPath, dev)));
            if (!ok) { Step("Install failed: " + msg); Finish("Windows refused the install – your driver was not changed.\n" + msg, "BadBrush"); return; }

            await Task.Delay(1500);
            var now = await Task.Run(AsusDriverHelper.FindDevice);
            Step($"Driver now reported as {now?.Version ?? "unknown"}" + (reboot ? "; Windows asks for a restart." : "."));
            bool changed = now?.Version == pkg.Version;
            Finish((changed ? $"✔ Driver {pkg.Version} installed." : $"Installed – Windows still reports {now?.Version ?? "unknown"} until you restart.") +
                   "\n\nNext: restart the PC, open PC Optimizer → Fans & Thermals, and click \"Direct control\" – it re-checks the fans. " +
                   "(The fan library is already loaded in this run of PC Optimizer, so the fans can't be re-checked properly until a restart.)\n" +
                   "If anything misbehaves: Undo below, Device Manager → Roll Back Driver, or the restore point.", "GoodBrush");
            if (SkinDialog.Show(this, "Driver installed. Restart the PC now? (Save your work first.)", "Restart needed",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo("shutdown", "/r /t 15 /c \"PC Optimizer: restarting to finish the driver change\"") { CreateNoWindow = true, UseShellExecute = false });
        }
        catch (Exception ex) { Step("Error: " + ex.Message); Finish("Something went wrong: " + ex.Message, "BadBrush"); }
        finally { _busy = false; await RefreshDevice(); InstallBtn.IsEnabled = _pkg?.CanInstall == true; }
    }

    private void Finish(string text, string brush)
    {
        ResultText.Text = text;
        ResultText.Foreground = (Brush)FindResource(brush);
    }

    // ---------- undo ----------

    private async void Undo_Click(object s, RoutedEventArgs e)
    {
        if (_busy || _device is not { } dev) return;
        if (AsusDriverHelper.LatestBackup(dev.Version) is not { } b)
        {
            SkinDialog.Show(this, "There's no saved copy of a different driver. Use Device Manager → Roll Back Driver, or System Restore.", "Undo", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (SkinDialog.Show(this, $"Put back driver {b.version} (replacing {dev.Version})?", "Put back my previous driver",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _busy = true;
        try
        {
            if (DirectFan.Running) await Task.Run(() => DirectFan.Stop("putting back the previous ASUS driver"));
            Step($"Putting back driver {b.version}…");
            var (ok, reboot, msg) = await DriverLock.WithoutLockAsync(() => Task.Run(() => AsusDriverHelper.ForceInstall(b.inf, dev)));
            Step(ok ? "Done" + (reboot ? " – restart needed." : ".") : "Failed: " + msg);
            UndoText.Text = ok ? $"✔ Driver {b.version} put back. Restart the PC to finish." : "✖ Couldn't put it back: " + msg + "\nUse Device Manager → Roll Back Driver, or System Restore.";
        }
        finally { _busy = false; await RefreshDevice(); }
    }

    private void DevMgr_Click(object s, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true }); } catch { }
    }

    private void Rstrui_Click(object s, RoutedEventArgs e) => PerformanceService.OpenWindowsSystemRestore();

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
