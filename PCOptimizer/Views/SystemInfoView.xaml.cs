using System.IO;
using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class SystemInfoView : UserControl
{
    private void OpenUpdates(object sender,System.Windows.RoutedEventArgs e)
    {
        if(PCOptimizer.Services.FeatureIndex.ByTitle("App updates") is {} f)PCOptimizer.Helpers.Jump.To(f);
    }

    private List<InfoSection> _report = new();
    private List<DriverRow> _rows = new();
    private bool _collected;

    public SystemInfoView()
    {
        InitializeComponent();
        PaintIcons();
        StatusTip.Text = "Save the report as a web page to keep or share it. It contains your serial number and network addresses – remove them before posting it publicly. Values can be selected and copied.";
        Loaded += async (_, _) => { if (!_collected) { _collected = true; await Collect(); } };
    }

    private void Tab_Changed(object s, RoutedEventArgs e)
    {
        if (PReport == null) return;
        PReport.Visibility = TReport.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Status.Text="";
        StatusTip.Text = TReport.IsChecked == true ? "Save the report as a web page to keep or share it. It contains your serial number and network addresses – remove them before posting it publicly. Values can be selected and copied." : "";
        HealthOnly.Visibility=HealthAdvice.Visibility=Monthly.Visibility=TBattery.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        ChargeOnly.Visibility=TCharge.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        PBattery.ScrollToTop();
        PBattery.Visibility = TBattery.IsChecked == true || TCharge.IsChecked==true ? Visibility.Visible : Visibility.Collapsed;
        PDrivers.Visibility = TDrivers.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if(TBattery.IsChecked==true)ShowBattery();
        if(TCharge.IsChecked==true)_=ShowLimit();
        if (TDrivers.IsChecked == true) { if (_rows.Count == 0 && _drvCheckedAt == null) Status.Text = "Checks Windows Update, NVIDIA and your PC maker for newer drivers."; ShowDriverEmpty(); }
        else if (TReport.IsChecked == true) Status.Text = _report.Count > 0 ? $"Report collected {DateTime.Now:t}. Values can be selected and copied." : "Reading your hardware – this takes a few seconds…";
    }

    // ---------- report ----------

    private async Task Collect()
    {
        CollectBtn.IsEnabled = false;
        if (TReport.IsChecked == true) Status.Text = "Reading your hardware – this takes a few seconds…";
        try
        {
            _report = await SystemInfoService.CollectAsync(new Progress<string>(m => {if(TReport.IsChecked==true)Status.Text = "Reading: " + m;}));
            BuildCards();
            if(TReport.IsChecked==true)Status.Text = $"Report collected {DateTime.Now:t} – {_report.Sum(x => x.Items.Count)} items.";
        }
        catch (Exception ex) { Status.Text = "Couldn't read everything: " + ex.Message; }
        CollectBtn.IsEnabled = true;
    }

    private async void Collect_Click(object s, RoutedEventArgs e) => await Collect();

    private void Copy_Click(object s, RoutedEventArgs e)
    {
        if (_report.Count == 0) return;
        try { Clipboard.SetText(SystemInfoService.ToText(_report)); Status.Text = "Copied the whole report."; } catch { }
    }

    private void Save(string ext, string filter, Func<List<InfoSection>, string> render)
    {
        if (_report.Count == 0) { Status.Text = "Wait for the report to finish."; return; }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"System report {Environment.MachineName} {DateTime.Now:yyyy-MM-dd}{ext}", Filter = filter,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        File.WriteAllText(dlg.FileName, render(_report));
        Status.Text = "Saved " + dlg.FileName;
        if (ext == ".html") VpnService.Shell(dlg.FileName);
    }

    private void SaveHtml_Click(object s, RoutedEventArgs e) => Save(".html", "Web page (*.html)|*.html", SystemInfoService.ToHtml);
    private void SaveTxt_Click(object s, RoutedEventArgs e) => Save(".txt", "Text (*.txt)|*.txt", SystemInfoService.ToText);

    // ---------- battery ----------

    private async void ShowBattery()
    {
        var b = await Task.Run(BatteryHealth.Read);
        if (!b.Present) { BatBig.Text = "No battery"; BatVerdict.Text = "This PC runs without a battery."; BatRows.ItemsSource = null; BatBar.Value = 0; return; }
        BatBig.Text = b.HealthPercent is { } h ? $"{h:0}% health" : "Health not reported";
        BatBar.Value = b.HealthPercent ?? 0;
        BatVerdict.Text = b.Verdict;
        var verdictKey = b.HealthPercent is null ? "TextBrush" : b.HealthPercent >= 80 ? "GoodBrush" : b.HealthPercent >= 60 ? "WarnBrush" : "BadBrush";
        BatVerdict.SetResourceReference(TextBlock.ForegroundProperty, verdictKey);
        BatVerdictWash.SetResourceReference(Border.BackgroundProperty, b.HealthPercent is null ? "SubTextBrush" : verdictKey);
        BatBar.SetResourceReference(ProgressBar.ForegroundProperty, b.HealthPercent is null ? "AccentBrush" : verdictKey);
        var rows = new List<InfoItem>
        {
            new("Battery", $"{b.Name} {b.Maker}".Trim()),
            new("Type", b.Chemistry),
            new("Capacity when new", b.DesignMWh > 0 ? $"{b.DesignMWh / 1000.0:0.0} Wh" : "not reported"),
            new("Capacity now (full charge)", b.FullMWh > 0 ? $"{b.FullMWh / 1000.0:0.0} Wh" : "not reported"),
            new("Wear", b.WearPercent is { } w ? $"{w:0}% lost" : "–"),
            new("Charge cycles", b.Cycles?.ToString() ?? "not reported by this battery"),
            new("Charge now", b.ChargePercent is { } c ? $"{c:0}% ({b.RemainingMWh / 1000.0:0.0} Wh)" : "–"),
            new("Power", b.OnAc ? (b.ChargeRateMW > 0 ? $"plugged in, charging at {b.ChargeRateMW / 1000.0:0.0} W" : "plugged in") : b.DischargeRateMW > 0 ? $"on battery, using {b.DischargeRateMW / 1000.0:0.0} W" : "on battery"),
        };
        if (b.VoltageV is { } v) rows.Add(new("Voltage", $"{v:0.00} V"));
        if (b.DischargeRateMW > 0 && !b.OnAc) rows.Add(new("Time left at this rate", $"{b.RemainingMWh / (double)b.DischargeRateMW:0.0} h"));
        BatRows.ItemsSource = rows;
        var months=Observations.Load<Reports.Point>("MonthlyCapacity").Concat(Reports.History()).Where(x=>x.Capacity>0)
            .GroupBy(x=>x.At.ToString("yyyy-MM")).OrderBy(x=>x.Key).TakeLast(24).Select(x=>x.MaxBy(p=>p.At)!).ToArray();
        MonthlyChart.Update(months.Select(x=>(double?)(x.Capacity/1000d)),[]);
        MonthlyTable.Content=ToolkitView.ReportTable(["Month","Capacity","Design capacity %"],[34,33,33],
            months.Reverse().Select(x=>new[]{$"{x.At:MMM yyyy}",$"{x.Capacity/1000d:0.00} Wh",$"{x.Health:0.#}%"}));
        if(TBattery.IsChecked!=true)return;
        Status.Text = "Read from the battery's own chip (same numbers as Windows' battery report).";
    }

    private void Battery_Click(object s, RoutedEventArgs e) => ShowBattery();

    private async void BatteryReport_Click(object s, RoutedEventArgs e)
    {
        var file = Path.Combine(AppSettings.Folder, "battery-report.html");
        Status.Text = "Asking Windows for its battery report…";
        if (await BatteryHealth.WindowsReportAsync(file) is { } f) { VpnService.Shell(f); Status.Text = "Opened Windows' battery report (history of capacity and usage)."; }
        else Status.Text = "Windows couldn't make a battery report on this PC.";
    }

    // ---------- drivers ----------

    private async void DrvScan_Click(object s, RoutedEventArgs e)
    {
        if (_drvChecking) return;
        DrvScanBtn.IsEnabled = DrvInstallBtn.IsEnabled = false;
        _rows.Clear();DrvList.ItemsSource=null;DriverSummary.Content=null;
        _drvChecking = true; _drvFailed = null; _drvCheckedAt = null; ShowDriverEmpty();
        var progress = new Progress<string>(m => Status.Text = m);
        List<string> notes;
        try { (_rows, notes) = await DriverCheck.RunAsync(progress); }
        catch (Exception ex) { Status.Text = "Couldn't check drivers: " + ex.Message; DrvScanBtn.IsEnabled = true; _drvChecking = false; _drvCheckedAt = null; _drvFailed = ex.Message; ShowDriverEmpty(); return; }
        _drvChecking = false; _drvNotes = notes; _drvCheckedAt = DateTime.Now;
        ShowRows();
        ShowDriverTiles();
        Status.Text=notes.Count>0?"Incomplete check. "+string.Join(" ",notes):
            _rows.Any(r=>r.NeedsAttention)?"Review available packages and device issues below.":"No newer driver offered by the catalogs checked.";
        DrvScanBtn.IsEnabled = true;
        DrvInstallBtn.IsEnabled = _rows.Any(r => r.CanInstall);
    }

    private void ShowRows()
    {
        var rows = DrvAll.IsChecked == true ? _rows : _rows.Where(r => r.NeedsAttention).ToList();
        var view = new System.Windows.Data.ListCollectionView(rows);
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(DriverRow.Group)));
        DrvList.ItemsSource = view;
        ShowDriverEmpty();
    }

    private void DrvAll_Click(object s, RoutedEventArgs e) => ShowRows();

    private async void DrvInstall_Click(object s, RoutedEventArgs e)
    {
        var picks = _rows.Where(r => r.IsSelected && r.CanInstall).ToList();
        if (picks.Count == 0) { Status.Text = "Tick the drivers to install first."; return; }
        var vendor = picks.Where(p => p.Vendor != null).Select(p => p.Vendor!).ToList();
        var wu = picks.Where(p => p.Vendor == null && p.Wu != null).Select(p => p.Wu!).ToList();
        var warned = picks.Where(p => p.HasNote).ToList();
        bool quiet = InstallMode.SelectedIndex==1;
        var msg = $"Install {picks.Count} package(s) in {(quiet?"silent":"interactive")} mode?\n\n" + string.Join("\n", picks.Select(p => $"• {p.Name}: {p.Offer.TrimStart('⬆', ' ')}")) +
                  (warned.Count > 0 ? "\n\nNotes:\n" + string.Join("\n", warned.Select(w => $"• {w.Name}: {w.Note}")) : "") +
                  "\n\nFusionDeck will request a restore point and check vendor signatures. Graphics installation may blank the screen. Continuing accepts the selected Windows Update package terms.";
        if (SkinDialog.Show(Window.GetWindow(this), msg, "Install drivers", MessageBoxButton.YesNo, warned.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        DrvScanBtn.IsEnabled = DrvInstallBtn.IsEnabled = false;
        Status.Text = "Making a restore point…";
        try {
        var (ok, rp) = await PerformanceService.CreateRestorePointAsync();
        if (!ok && SkinDialog.Show(Window.GetWindow(this), "The restore point couldn't be made:\n" + rp + "\n\nInstall anyway?", "Install drivers", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        { DrvScanBtn.IsEnabled = DrvInstallBtn.IsEnabled = true; Status.Text = "Cancelled."; return; }
        var results = new List<string>();
        bool reboot = false;
        var progress = new Progress<string>(m => Status.Text = m);
        foreach (var d in vendor)
        {
            var (done, rb, text) = await VendorDrivers.InstallAsync(d, progress, quiet:quiet);
            results.Add((done ? "✅ " : "❌ ") + text);
            reboot |= done && rb;
        }
        if (wu.Count > 0)
        {
            Status.Text = "Downloading and installing from Windows Update – this can take several minutes…";
            var r = await DriverUpdateService.InstallAsync(wu,quiet);
            results.Add(r);
            reboot |= r.Contains("Restart", StringComparison.OrdinalIgnoreCase);
        }
        DriverSummary.Content=ToolkitView.ReportTable(["#","Install result"],[1,5],results.Select((result,i)=>new[]{(i+1).ToString(),result}));
        Status.Text=(reboot?"Restart Windows to finish. ":"")+"Check drivers again to refresh the list.";
        DrvScanBtn.IsEnabled = true;
        DrvList.ItemsSource=null; _rows.Clear(); _drvCheckedAt = null; ShowDriverEmpty();
        if (reboot) SkinDialog.Show(Window.GetWindow(this), string.Join("\n", results) + "\n\nRestart Windows to finish installing.", "Install drivers", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    catch(Exception ex){Status.Text="Installation stopped. "+ex.Message;}
        finally{DrvScanBtn.IsEnabled=true;DrvInstallBtn.IsEnabled=_rows.Any(r=>r.CanInstall);}
    }

    private void Link_Click(object s, RoutedEventArgs e) { if (s is Button { Tag: string url }) VpnService.Shell(url); }
    private void DevMgr_Click(object s, RoutedEventArgs e) => VpnService.Shell("devmgmt.msc");

    // ---------- battery charge limit ----------

    private async Task ShowLimit()
    {
        var problem = await Task.Run(BatteryLimit.Problem);
        LimitPanel.Visibility = problem == null ? Visibility.Visible : Visibility.Collapsed;
        if (problem != null) { LimitInfo.Text = problem; return; }
        var saved = AppSettings.Current.BatteryChargeLimit;
        LimitSlider.Value = saved is >= 40 and <= 100 ? saved : 80;
        LimitValue.Text = $"{LimitSlider.Value:0}%";
        LimitState.Text = saved is >= 40 and < 100 ? $"FusionDeck keeps the charge limit at {saved}%."
            : "Not set by FusionDeck – the laptop's own setting (MyASUS, if you set one there) applies.";
    }

    private void LimitSlider_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LimitValue != null) LimitValue.Text = $"{e.NewValue:0}%";
    }

    private void LimitPreset_Click(object s, RoutedEventArgs e)
    {
        if (s is Button { Tag: string t } && int.TryParse(t, out var v)) { LimitSlider.Value = v; LimitApply_Click(s, e); }
    }

    private async void LimitApply_Click(object s, RoutedEventArgs e)
    {
        int pct = (int)LimitSlider.Value;
        var (ok, msg) = await Task.Run(() => BatteryLimit.Set(pct));
        if (ok)
        {
            AppSettings.Current.BatteryChargeLimit = pct >= 100 ? 0 : pct; // 100 = stop managing it
            AppSettings.Current.Save();
            ActivityLog.Add("Battery", $"Charge limit set to {pct}%");
        }
        LimitState.Text = (ok ? "✅ " : "❌ ") + msg + (ok && pct < 100 ? $" FusionDeck will set it again after restarts and sleep. Seeing {pct - 1}–{pct - 3}% instead of exactly {pct}% is normal: the firmware stops at the limit, then lets the battery drift down a little before topping up again, and Windows rounds the reading." : "");
    }
}
