using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class PrivacyView : UserControl
{
    private List<JunkCategory> _cats = PrivacyService.BuildCategories();
    private readonly ObservableCollection<string> _shred = new();
    private volatile bool _summaryQueued;
    private readonly List<PrivacyTweak> _tweaks = PrivacyService.BuildTweaks();

    public PrivacyView()
    {
        InitializeComponent();
        EList.ItemsSource = _cats;
        SList.ItemsSource = _tweaks;
        ShredList.ItemsSource = _shred;
        _shred.CollectionChanged += (_, _) => { ShredBtn.IsEnabled = _shred.Count > 0; ShowSummary(); };
        // sizes are set by the scan on a background thread: update the pills on the UI thread, once per burst
        foreach (var c in _cats) c.PropertyChanged += (_, _) =>
        {
            if (_summaryQueued) return;
            _summaryQueued = true;
            Dispatcher.BeginInvoke(() => { _summaryQueued = false; ShowSummary(); }, System.Windows.Threading.DispatcherPriority.Background);
        };
        BuildHeads();
        NewPassword();
        ShowSummary();
        Status.Text = "Press Scan to see what can be erased. Nothing is erased until you press Erase selected and confirm.";
    }

    private void Tab_Changed(object sender, RoutedEventArgs e)
    {
        if (PEraser == null) return;
        PEraser.Visibility = TEraser.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PSwitches.Visibility = TSwitches.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PShred.Visibility = TShred.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PPass.Visibility = TPass.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = "";
        ShowSummary();
    }

    // ---------- eraser ----------

    private async void EScan_Click(object sender, RoutedEventArgs e)
    {
        EScanBtn.IsEnabled = EClearBtn.IsEnabled = false;
        Status.Text = "Scanning (only looking)…";
        await Task.Run(() => { foreach (var c in _cats) JunkCleaner.Scan(c); });
        var total = _cats.Sum(c => c.SizeBytes);
        Status.Text = $"Found {Format.Bytes(total)} of history, cookies and recent-file lists. Tick what you want erased.";
        EScanBtn.IsEnabled = EClearBtn.IsEnabled = true;
    }

    private async void EClear_Click(object sender, RoutedEventArgs e)
    {
        var chosen = _cats.Where(c => c.IsSelected).ToList();
        if (chosen.Count == 0) { Status.Text = "Tick at least one item first."; return; }
        var open = chosen.SelectMany(JunkCleaner.RunningBlockers).Distinct().ToList();
        if (open.Count > 0)
        {
            SkinDialog.Show(Window.GetWindow(this), $"Please close {string.Join(", ", open)} first (check the tray too) – a running browser keeps its history and cookies open.",
                "Close the browser", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (SkinDialog.Show(Window.GetWindow(this), "Erase:\n\n• " + string.Join("\n• ", chosen.Select(c => c.Name)) +
                "\n\nThis can't be undone. Cookies being erased means you'll be signed out of those websites.",
                "Privacy eraser", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        EScanBtn.IsEnabled = EClearBtn.IsEnabled = false;
        Status.Text = "Erasing…";
        var results = await Task.Run(() => chosen.Select(JunkCleaner.Clean).ToList());
        int files = results.Sum(r => r.FilesDeleted), skipped = results.Sum(r => r.FilesSkipped);
        ActivityLog.Add("Privacy", $"Erased {string.Join(", ", chosen.Select(c => c.Name))} ({files} files)");
        Status.Text = $"Done – erased {files} file(s)." + (skipped > 0 ? $" {skipped} were in use and skipped." : "");
        EScanBtn.IsEnabled = EClearBtn.IsEnabled = true;
    }

    // ---------- switches ----------

    private void Switch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: PrivacyTweak t } box) return;
        bool want = box.IsChecked == true;
        if (SkinDialog.Show(Window.GetWindow(this), $"{(want ? "Turn on" : "Turn off")}: \"{t.Name}\"?\n\nThis changes a Windows setting. You can switch it back here any time.",
                "Privacy switches", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) { box.IsChecked = t.IsOn; return; }
        Status.Text = PrivacyService.Set(t, want);
        box.IsChecked = t.IsOn;
        ShowSummary();
    }

    // ---------- shredder ----------

    private void ShredAdd_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "Choose files to shred", Multiselect = true };
        if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        foreach (var f in d.FileNames)
        {
            if (PrivacyService.IsProtected(f)) { Status.Text = "Windows and program folders can't be shredded: " + f; continue; }
            if (!_shred.Contains(f)) _shred.Add(f);
        }
    }

    private void ShredClear_Click(object sender, RoutedEventArgs e) => _shred.Clear();

    private async void Shred_Click(object sender, RoutedEventArgs e)
    {
        var files = _shred.Where(f => !f.StartsWith("⚠")).ToList();
        if (files.Count == 0) { Status.Text = "Add files first."; return; }
        if (SkinDialog.Show(Window.GetWindow(this), $"Permanently shred {files.Count} file(s)?\n\nThey will NOT go to the Recycle Bin and can't be recovered.",
                "File shredder", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        ShredBtn.IsEnabled = false;
        Status.Text = "Shredding…";
        var results = await Task.Run(() => files.Select(PrivacyService.Shred).ToList());
        _shred.Clear();
        foreach (var r in results.Where(r => !r.StartsWith("Shredded"))) _shred.Add("⚠ " + r);
        int ok = results.Count(r => r.StartsWith("Shredded"));
        Status.Text = $"Shredded {ok} of {files.Count} file(s)." + (ok < files.Count ? " The ones left are listed with the reason." : "");
        // a clear "it's done" message, with anything that couldn't be shredded
        var failed = results.Where(r => !r.StartsWith("Shredded")).ToList();
        var done = ok == files.Count
            ? $"Shredded {ok} of {files.Count} file(s).\n\nThey were overwritten and deleted – they can't be recovered."
            : $"Shredded {ok} of {files.Count} file(s).\n\nThese couldn't be shredded and are still there:\n• " + string.Join("\n• ", failed.Take(15)) +
              (failed.Count > 15 ? $"\n…and {failed.Count - 15} more (listed on the page)." : "");
        SkinDialog.Show(Window.GetWindow(this), done, "File shredder", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ---------- passwords ----------

    private void NewPassword()
    {
        if (PassBox == null || PLen == null || PLenText == null || PSym == null) return;
        PLenText.Text = ((int)PLen.Value).ToString();
        PassBox.Text = PrivacyService.GeneratePassword((int)PLen.Value, PUp.IsChecked == true, PLow.IsChecked == true, PDig.IsChecked == true, PSym.IsChecked == true);
        ShowPassFacts();
    }

    private void PassOpt_Changed(object sender, RoutedEventArgs e) => NewPassword();
    private void PassNew_Click(object sender, RoutedEventArgs e) => NewPassword();

    private void PassCopy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(PassBox.Text); Status.Text = "Copied. Paste it into the site, then copy something else so it doesn't stay on the clipboard."; }
        catch (Exception ex) { Status.Text = "Couldn't copy: " + ex.Message; }
    }
}
