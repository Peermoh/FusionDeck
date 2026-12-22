using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>List look of the startup page: column titles, filters, and the "selected item" side cards.</summary>
public partial class StartupView
{
    // ---------- column titles ----------

    private void BuildColumnTitles()
    {
        Columns(AppCols, new[] { 44.0, -1, 190, 56 }, ("App", 0, 2), ("Starts from", 2, 1), ("On", 3, 1));
        Columns(SvcCols, new[] { -2.0, -3, 104, 168, 64 }, ("Service", 0, 1), ("What it does", 1, 1), ("Starts", 2, 1), ("Advice", 3, 1), ("On", 4, 1));
        // the switch column has room for a lock in front of the switch
        if (SvcCols.Children[^1] is FrameworkElement on) on.Margin = new Thickness(16, 0, 0, 0);
    }

    /// <summary>Widths: positive = pixels, negative = star share (−2 → 2*).</summary>
    private static void Columns(Grid g, double[] widths, params (string Text, int Col, int Span)[] titles)
    {
        g.ColumnDefinitions.Clear();
        g.Children.Clear();
        foreach (var w in widths)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(-w, GridUnitType.Star) : new GridLength(w) });
        foreach (var (text, col, span) in titles)
        {
            var t = ListUi.ColumnTitle(text);
            Grid.SetColumn(t, col);
            Grid.SetColumnSpan(t, span);
            g.Children.Add(t);
        }
    }

    // ---------- startup apps: filter and selection ----------

    private void AppFilter_Changed(object sender, RoutedEventArgs e) { if (_ready) ApplyAppFilter(); }

    private void ApplyAppFilter()
    {
        var q = AppSearch.Text.Trim();
        bool onOnly = AppOn.IsChecked == true, offOnly = AppOff.IsChecked == true;
        var groupOf = new Dictionary<StartupItem, StartupGroup>();
        var rows = new List<StartupItem>();
        foreach (var g in _groups)
        {
            bool groupHit = q.Length > 0 && g.Name.Contains(q, StringComparison.OrdinalIgnoreCase);
            foreach (var i in g.Items)
            {
                if (onOnly && !i.IsEnabled || offOnly && i.IsEnabled) continue;
                if (q.Length > 0 && !groupHit && !i.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !i.Command.Contains(q, StringComparison.OrdinalIgnoreCase) && !i.Location.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                rows.Add(i);
                groupOf[i] = g;
            }
        }
        var keep = Groups.SelectedItem as StartupItem;
        var view = new ListCollectionView(rows);
        // grouped by maker; the group's name is the StartupGroup itself, so its header can show the icon and the maker switch
        view.GroupDescriptions.Add(new PropertyGroupDescription(null, new GroupOf(groupOf)));
        Groups.ItemsSource = view;
        if (keep != null && rows.Contains(keep)) Groups.SelectedItem = keep;
        UpdateAppCount(rows.Count);
    }

    private void UpdateAppCount(int? shown = null)
    {
        int all = _groups.Sum(g => g.Items.Count), on = _groups.Sum(g => g.Items.Count(i => i.IsEnabled));
        shown ??= (Groups.ItemsSource as ListCollectionView)?.Count ?? all;
        AppCount.Text = all == 0 ? "" : $"{all} apps · {on} on" + (shown != all ? $" · {shown} shown" : "");
    }

    private sealed class GroupOf(Dictionary<StartupItem, StartupGroup> map) : IValueConverter
    {
        public object? Convert(object value, Type t, object p, CultureInfo c) => value is StartupItem i && map.TryGetValue(i, out var g) ? g : null;
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
    }

    private void AppSelection_Changed(object sender, SelectionChangedEventArgs e) => ShowAppDetails(Groups.SelectedItem as StartupItem);

    private void ShowAppDetails(StartupItem? item)
    {
        AppDetails.Children.Clear();
        if (item == null)
        {
            AppDetails.Children.Add(Heading("\uE946", "Selected app"));
            AppDetails.Children.Add(Note("Pick an app in the list to see where it starts from, its full command line and its maker."));
            AppDetails.Children.Add(Note("Turning an app off never uninstalls it – it just doesn't open by itself any more."));
            return;
        }
        var maker = _groups.FirstOrDefault(g => g.Items.Contains(item))?.Name;
        AppDetails.Children.Add(Heading("\uE946", item.Name));
        AppDetails.Children.Add(ListUi.InfoRow("Status", item.IsEnabled ? "On – starts with Windows" : "Off", item.IsEnabled ? ListUi.Tone.Good : ListUi.Tone.Neutral));
        if (!string.IsNullOrEmpty(maker)) AppDetails.Children.Add(ListUi.InfoRow("Maker", maker));
        AppDetails.Children.Add(ListUi.InfoRow("Starts from", item.Location));
        if (item.IsTask) AppDetails.Children.Add(ListUi.InfoRow("Scheduled task", item.TaskName));
        string? exe = null;
        try { exe = StartupGrouping.ExePath(item.Command); } catch { }
        var file = ListUi.InfoRow("File", ShortPath(exe ?? PathPart(item.Command)));
        file.ToolTip = exe ?? item.Command;
        AppDetails.Children.Add(file);
        var cmd = Note(item.Command);
        cmd.FontSize = 11.5;
        cmd.Margin = new Thickness(0, 6, 0, 10);
        AppDetails.Children.Add(cmd);

        var buttons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var toggle = new Button { Content = item.IsEnabled ? "Turn off" : "Turn on", Margin = new Thickness(0, 0, 6, 6) };
        toggle.Click += (_, _) => SetApp(item, !item.IsEnabled);
        if (item.IsEnabled) toggle.ToolTip = "Stop it from starting with Windows (asks first)";
        buttons.Children.Add(toggle);
        if (exe != null)
        {
            var folder = new Button { Content = "Show in folder", Margin = new Thickness(0, 0, 6, 6), ToolTip = exe };
            folder.Click += (_, _) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{exe}\"") { UseShellExecute = true }); }
                catch (Exception ex) { Status.Text = ex.Message; }
            };
            buttons.Children.Add(folder);
        }
        AppDetails.Children.Add(buttons);
    }

    // ---------- services: selection, safety card, advice ----------

    private void SvcSelection_Changed(object sender, SelectionChangedEventArgs e) => ShowSvcDetails(SvcList.SelectedItem as ServiceRow);

    private void ShowSvcSafety()
    {
        SvcSafety.Children.Clear();
        SvcSafety.Children.Add(Heading("\uE83D", "Safety"));
        SvcSafety.Children.Add(Bullet("Windows' own services are locked: they're shown for information only."));
        SvcSafety.Children.Add(Bullet("Every change asks first. Reset (top of this page) puts back the original start type."));
        SvcSafety.Children.Add(Bullet("Switching a service off sets it to Manual: it still starts when an app or Windows needs it. Disable is in the details card."));
    }

    private void ShowSvcDetails(ServiceRow? r)
    {
        SvcDetails.Children.Clear();
        if (r == null)
        {
            SvcDetails.Children.Add(Heading("\uE946", "Details"));
            SvcDetails.Children.Add(Note("Pick a service in the list to see what it does, who made it and what you can change."));
            return;
        }
        SvcDetails.Children.Add(Heading("\uE946", r.DisplayName));
        SvcDetails.Children.Add(ListUi.InfoRow("Name", r.Name));
        SvcDetails.Children.Add(ListUi.InfoRow("Status", r.State, r.IsRunning ? ListUi.Tone.Good : ListUi.Tone.Neutral));
        SvcDetails.Children.Add(ListUi.InfoRow("Starts", r.StartMode));
        SvcDetails.Children.Add(ListUi.InfoRow("Maker", r.IsMicrosoft ? "Windows" : r.Company.Length > 0 ? r.Company : "unknown"));
        SvcDetails.Children.Add(ListUi.InfoRow("Group", r.Category));
        if (ChangedByMe().Contains(r.Name)) SvcDetails.Children.Add(ListUi.InfoRow("Changed by you", "Reset puts it back", ListUi.Tone.Accent));
        if (r.Exe.Length > 0)
        {
            var prog = ListUi.InfoRow("Program", ShortPath(r.Exe));
            prog.ToolTip = r.Exe;
            SvcDetails.Children.Add(prog);
        }
        if (r.Description.Length > 0)
        {
            var d = Note(r.Description);
            d.Margin = new Thickness(0, 8, 0, 10);
            SvcDetails.Children.Add(d);
        }

        if (!r.CanChange)
        {
            var locked = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            locked.Children.Add(Glyph("\uE72E", "SubTextBrush"));
            var t = Note("Windows' own service – locked here. Changing these is how PCs get broken; Open Services is there if you really need it.");
            t.Width = 220;
            locked.Children.Add(t);
            SvcDetails.Children.Add(locked);
            return;
        }
        var acts = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        bool auto = StartsWithWindows(r);
        acts.Children.Add(Act(r, "Manual", "demand", "Start only when an app or Windows needs it", r.StartMode != "Manual"));
        acts.Children.Add(Act(r, "Disable", "disabled", "Never start", r.StartMode != "Disabled"));
        acts.Children.Add(Act(r, "Automatic", "auto", "Start with Windows (the usual setting)", !auto));
        var run = new Button { Content = r.IsRunning ? "Stop" : "Start", DataContext = r, Margin = new Thickness(0, 0, 6, 6) };
        if (r.IsRunning) run.Click += SvcStop_Click; else run.Click += SvcStart_Click;
        acts.Children.Add(run);
        SvcDetails.Children.Add(acts);
    }

    private Button Act(ServiceRow r, string text, string mode, string tip, bool enabled)
    {
        var b = new Button { Content = text, Tag = mode, DataContext = r, ToolTip = tip, IsEnabled = enabled, Margin = new Thickness(0, 0, 6, 6) };
        ToolTipService.SetShowOnDisabled(b, true);
        b.Click += SvcMode_Click;
        return b;
    }

    /// <summary>Names of the services whose start type was changed here (and not yet put back).</summary>
    internal static HashSet<string> ChangedByMe() =>
        new(AppSettings.Current.ServicesChangedByUs.Select(x => x.Split('|')[0]), StringComparer.OrdinalIgnoreCase);

    internal static bool StartsWithWindows(ServiceRow r) => r.StartMode.StartsWith("Automatic", StringComparison.Ordinal);

    // ---------- small builders ----------

    private static StackPanel Heading(string glyph, string text)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var g = Glyph(glyph, "AccentLightBrush");
        g.FontSize = 15;
        p.Children.Add(g);
        var t = new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxWidth = 220, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        p.Children.Add(t);
        return p;
    }

    private static TextBlock Glyph(string glyph, string brush)
    {
        var t = new TextBlock { Text = glyph, FontSize = 13, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    private static TextBlock Note(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 4) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        return t;
    }

    private static Grid Bullet(string text)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(Glyph("\uE946", "WarnBrush"));
        var t = Note(text);
        t.Margin = new Thickness(0);
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        return g;
    }

    /// <summary>The program part of a command line, without checking the disk ("C:\x\a.exe" --tray → C:\x\a.exe).</summary>
    internal static string PathPart(string command)
    {
        var c = Environment.ExpandEnvironmentVariables(command ?? "").Trim();
        if (c.StartsWith('"')) { int e = c.IndexOf('"', 1); return e > 0 ? c[1..e] : c.Trim('"'); }
        int x = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return x > 0 ? c[..(x + 4)] : c;
    }

    /// <summary>Long paths shortened in the middle: C:\Program Files\…\Maker\app.exe (full path goes in a tooltip).</summary>
    internal static string ShortPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var parts = path.Split('\\');
        if (parts.Length <= 4) return path;
        return $"{parts[0]}\\{parts[1]}\\…\\{parts[^2]}\\{parts[^1]}";
    }
}

// ---------- converters used by the row templates (cheap: one small element per visible row) ----------

/// <summary>App name → round letter badge.</summary>
public sealed class LetterIconConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => ListUi.Letter(value as string ?? "", 30);
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Where a startup entry comes from (registry, Startup folder, scheduled task) → pill.</summary>
public sealed class WherePillConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var s = value as string ?? "";
        return ListUi.Pill(s, s.StartsWith("Scheduled", StringComparison.OrdinalIgnoreCase) ? ListUi.Tone.Accent : ListUi.Tone.Neutral, 11.5);
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Full command line → shortened program path.</summary>
public sealed class ShortCommandConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => StartupView.ShortPath(StartupView.PathPart(value as string ?? ""));
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Start type → switch state (on = starts with Windows).</summary>
public sealed class StartsWithWindowsConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is string s && s.StartsWith("Automatic", StringComparison.Ordinal);
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>IsMicrosoft → lock shown (Hidden, not Collapsed, so the switches stay lined up).</summary>
public sealed class LockedVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is true ? Visibility.Visible : Visibility.Hidden;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>
/// [row, StartMode, State] → advice pill. Only says what the app really knows: whose service it is, whether it can be
/// changed here, its start type, and whether you changed it.
/// </summary>
public sealed class AdvicePillConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type t, object p, CultureInfo c)
    {
        if (values.Length == 0 || values[0] is not ServiceRow r) return DependencyProperty.UnsetValue;
        var (text, tone) =
            r.IsMicrosoft ? ("Windows – locked", ListUi.Tone.Neutral)
            : StartupView.ChangedByMe().Contains(r.Name) ? ("Changed by you", ListUi.Tone.Accent)
            : r.StartMode == "Disabled" ? ("Disabled – never starts", ListUi.Tone.Warn)
            : r.StartMode == "Manual" ? ("Manual – starts when needed", ListUi.Tone.Neutral)
            : ("Other maker – can change", ListUi.Tone.Good);
        var pill = ListUi.Pill(text, tone, 11.5);
        if (pill.Child is TextBlock tb) { tb.TextWrapping = TextWrapping.NoWrap; tb.TextTrimming = TextTrimming.CharacterEllipsis; }
        pill.ToolTip = text;
        return pill;
    }
    public object[] ConvertBack(object value, Type[] t, object p, CultureInfo c) => throw new NotSupportedException();
}
