using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class StartupView : UserControl
{
    private List<ServiceRow> _services = new();
    private List<StartupGroup> _groups = new();
    private bool _ready;

    public StartupView()
    {
        InitializeComponent();
        WatchBox.IsChecked = AppSettings.Current.WatchStartup;
        SvcGroup.ItemsSource = new[] { "All groups" }.Concat(AutoServices.Categories).ToList();
        SvcGroup.SelectedIndex = 0;
        BuildColumnTitles();
        ShowAppDetails(null);
        ShowSvcSafety();
        ShowSvcDetails(null);
        _ready = true;
        _ = Load();
    }

    private async Task Load()
    {
        Status.Text = "Reading startup entries…";
        var (items, groups) = await Task.Run(() => { var it = StartupManager.GetItems(); return (it, StartupGrouping.Build(it)); });
        _groups = groups;
        ApplyAppFilter();
        ShowAppDetails(null);
        int tasks = items.Count(i => i.IsTask);
        Status.Text = $"{items.Count} startup entries, {items.Count(i => i.IsEnabled)} enabled" + (tasks > 0 ? $" ({tasks} scheduled task(s) that run at sign-in or boot)." : ".");
    }

    private void Tab_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        PApps.Visibility = TApps.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PServices.Visibility = TServices.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (TServices.IsChecked == true && _services.Count == 0) _ = LoadServices();
        else if (TApps.IsChecked == true) _ = Load();
        else ShowServiceStatus();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await Load();

    private void Watch_Changed(object sender, RoutedEventArgs e)
    {
        var on = WatchBox.IsChecked == true;
        if (AppSettings.Current.WatchStartup == on) return;
        AppSettings.Current.WatchStartup = on;
        if (on) StartupWatch.Relearn(); // start from what's there now
        AppSettings.Current.Save();
        Status.Text = on ? "You'll get a tray message when a program adds itself to startup (checked every minute). Nothing is blocked automatically."
                         : "Startup watch is off.";
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: StartupItem item } box) return;
        bool want = box.IsChecked == true;
        // the switch shows the real state until the change has been made
        box.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, (bool?)(item.IsEnabled));
        Groups.SelectedItem = item;
        SetApp(item, want);
        box.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, (bool?)(item.IsEnabled));
    }

    /// <summary>Turns one startup entry on or off. Every change asks first. Returns false when nothing was changed.</summary>
    private bool SetApp(StartupItem item, bool want)
    {
        if (item.IsEnabled == want) return false;
        if (!want && SkinDialog.Show(Window.GetWindow(this),
                $"Stop \"{item.Name}\" from starting with Windows?\n\n{item.Command}\n\n" +
                (item.IsTask ? "Its scheduled task is switched off in Task Scheduler (not deleted)." : "Nothing is deleted – you can tick it again any time."),
                "Startup apps", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
        if (want && SkinDialog.Show(Window.GetWindow(this),
                $"Start \"{item.Name}\" with Windows again?\n\n{item.Command}",
                "Startup apps", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
        bool ok = true;
        try
        {
            StartupManager.SetEnabled(item, want);
            StartupWatch.Relearn();
            Status.Text = $"\"{item.Name}\" {(item.IsEnabled ? "enabled" : "disabled")}. Takes effect at next sign-in.";
        }
        catch (Exception ex)
        {
            ok = false;
            Status.Text = $"Could not change \"{item.Name}\": {ex.Message}";
        }
        _groups.FirstOrDefault(g => g.Items.Contains(item))?.Refresh();
        UpdateAppCount();
        if (ReferenceEquals(Groups.SelectedItem, item)) ShowAppDetails(item);
        return ok;
    }

    /// <summary>One switch for every entry of a maker: asks first, then changes each entry.</summary>
    private void GroupToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: StartupGroup g } box) return;
        bool want = g.AllState != true; // mixed or off → turn all on; all on → turn all off
        box.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, (bool?)(g.AllState));
        var change = g.Items.Where(i => i.IsEnabled != want).ToList();
        if (change.Count == 0) return;
        if (SkinDialog.Show(Window.GetWindow(this),
                $"{(want ? "Start" : "Stop")} these {change.Count} {g.Name} entr{(change.Count == 1 ? "y" : "ies")} {(want ? "with" : "from starting with")} Windows?\n\n• " +
                string.Join("\n• ", change.Select(i => i.Name)) + "\n\nNothing is deleted – you can switch them back any time.",
                "Startup apps", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var failed = new List<string>();
        foreach (var item in change)
        {
            try { StartupManager.SetEnabled(item, want); }
            catch (Exception ex) { failed.Add($"{item.Name}: {ex.Message}"); }
        }
        StartupWatch.Relearn();
        g.Refresh();
        box.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, (bool?)(g.AllState));
        Status.Text = failed.Count == 0 ? $"{g.Name}: {change.Count} entr{(change.Count == 1 ? "y" : "ies")} {(want ? "enabled" : "disabled")}. Takes effect at next sign-in."
                                        : $"{g.Name}: {failed.Count} couldn't be changed – " + string.Join("; ", failed);
        UpdateAppCount();
        if (Groups.SelectedItem is StartupItem sel && g.Items.Contains(sel)) ShowAppDetails(sel);
    }

    // ---------- services ----------

    private async Task LoadServices()
    {
        SvcRefresh.IsEnabled = false;
        Status.Text = "Reading services…";
        try { _services = await Task.Run(AutoServices.List); }
        catch (Exception ex) { Status.Text = "Couldn't read services: " + ex.Message; SvcRefresh.IsEnabled = true; return; }
        SvcRefresh.IsEnabled = true;
        ApplyFilter();
        ShowServiceStatus();
    }

    private void ShowServiceStatus()
    {
        int auto = _services.Count(s => s.StartMode.StartsWith("Automatic"));
        Status.Text = $"{auto} services start automatically, {_services.Count(s => s.IsRunning)} running now · {_services.Count(s => !s.IsMicrosoft)} from other makers (these can be changed) · " +
                      $"{_services.Select(s => s.Category).Distinct().Count()} groups.";
    }

    private async void SvcRefresh_Click(object sender, RoutedEventArgs e) => await LoadServices();

    private void SvcFilter_Changed(object sender, RoutedEventArgs e) { if (_ready) ApplyFilter(); }

    private void ApplyFilter()
    {
        var q = SvcSearch.Text.Trim();
        var group = SvcGroup.SelectedIndex > 0 ? SvcGroup.SelectedItem as string : null;
        var changed = ChangedByMe();
        var keep = SvcList.SelectedItem as ServiceRow;
        var rows = _services.Where(s =>
            (group == null || s.Category == group) &&
            (SvcRunning.IsChecked != true || s.IsRunning) &&
            (SvcOthers.IsChecked != true || !s.IsMicrosoft) &&
            (SvcChanged.IsChecked != true || changed.Contains(s.Name)) &&
            (q.Length == 0 || s.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) || s.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                           || s.Company.Contains(q, StringComparison.OrdinalIgnoreCase) || s.Description.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
        var view = new ListCollectionView(rows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ServiceRow.Category)));
        SvcList.ItemsSource = view;
        if (keep != null && rows.Contains(keep)) SvcList.SelectedItem = keep;
        else ShowSvcDetails(null);
        SvcCount.Text = _services.Count == 0 ? "" : rows.Count == _services.Count ? $"{rows.Count} services" : $"{rows.Count} of {_services.Count} shown";
    }

    private void ServicesMsc_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("services.msc") { UseShellExecute = true }); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private async void SvcMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string mode, DataContext: ServiceRow r }) return;
        await SetServiceMode(r, mode);
    }

    /// <summary>The row switch: on = Automatic, off = Manual. Asks first; a "No" leaves the switch showing the real setting.</summary>
    private async void SvcSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: ServiceRow r } box) return;
        bool want = box.IsChecked == true;
        box.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, (bool?)StartsWithWindows(r));
        SvcList.SelectedItem = r;
        if (!r.CanChange || want == StartsWithWindows(r)) return;
        box.SetCurrentValue(IsEnabledProperty, false);
        try { await SetServiceMode(r, want ? "auto" : "demand"); }
        finally
        {
            box.SetCurrentValue(IsEnabledProperty, r.CanChange);
            box.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, (bool?)StartsWithWindows(r));
        }
    }

    /// <summary>Asks, then sets the start type. Returns true when it was changed.</summary>
    private async Task<bool> SetServiceMode(ServiceRow r, string mode)
    {
        if (!r.CanChange) return false;
        string label = mode switch { "demand" => "Manual (starts only when something needs it)", "disabled" => "Disabled (never starts)", _ => "Automatic (starts with Windows)" };
        if (SkinDialog.Show(Window.GetWindow(this),
                $"Set \"{r.DisplayName}\" to {label}?\n\nMaker: {(r.Company.Length > 0 ? r.Company : "unknown")}\nProgram: {r.Exe}\n\n" +
                (mode == "disabled" ? "The program that uses it may stop working properly (for example its tray app, updates or hardware controls). " : "") +
                "Takes effect at the next restart. Reset (top of this page) puts back the original setting.",
                "Services", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
        var err = await AutoServices.SetStartAsync(r, mode);
        Status.Text = err == null ? $"\"{r.DisplayName}\" is now {r.StartMode}." : $"Couldn't change \"{r.DisplayName}\": {err}";
        if (ReferenceEquals(SvcList.SelectedItem, r)) ShowSvcDetails(r);
        return err == null;
    }

    private async void SvcStop_Click(object sender, RoutedEventArgs e) => await StartStop(sender, false);
    private async void SvcStart_Click(object sender, RoutedEventArgs e) => await StartStop(sender, true);

    private async Task StartStop(object sender, bool start)
    {
        if (sender is not Button { DataContext: ServiceRow r } b) return;
        if (!r.CanChange) return;
        if (!start && SkinDialog.Show(Window.GetWindow(this), $"Stop \"{r.DisplayName}\" now?\n\nIt starts again at the next restart unless you also set it to Manual or Disabled.",
                "Services", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        b.IsEnabled = false;
        Status.Text = (start ? "Starting " : "Stopping ") + r.DisplayName + "…";
        var err = await AutoServices.RunAsync(r, start);
        b.IsEnabled = true;
        Status.Text = err == null ? $"\"{r.DisplayName}\" is {r.State.ToLowerInvariant()}." : $"Couldn't {(start ? "start" : "stop")} \"{r.DisplayName}\": {err}";
        if (ReferenceEquals(SvcList.SelectedItem, r)) ShowSvcDetails(r);
    }
}
