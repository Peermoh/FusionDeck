using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>
/// The file list inside an open junk category: tick single files, click a row or press Space to include it,
/// sort by name / folder / size / changed, right-click for the folder. The choice lives on each
/// <see cref="ScanEntry"/>, so it is kept while the virtualised list recycles its rows.
/// </summary>
public partial class CleanerView
{
    private static readonly Dictionary<string, string> FileHeadTitles = new() { ["name"] = "FILE", ["folder"] = "FOLDER", ["size"] = "SIZE", ["changed"] = "CHANGED" };
    private string _fileKey = "size";
    private bool _fileDesc = true;
    // the order each file list is in (weak: a new scan brings new lists, the old ones may go)
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<List<ScanEntry>, string> _sortedAs = new();
    private ListBoxItem? _fileDownOn;

    // ---- choosing files -----------------------------------------------------------------------------------

    /// <summary>The category tick: all chosen → none; none or some → all.</summary>
    private void CategoryTick_Click(object sender, RoutedEventArgs e)
    {
        if (JunkReport.Busy || sender is not FrameworkElement { DataContext: JunkCategory c }) return;
        c.IsSelected = c.Tick != true;
        UpdateSelection();
    }

    private void CatAll_Click(object sender, RoutedEventArgs e) => SetCategory(sender, true);
    private void CatNone_Click(object sender, RoutedEventArgs e) => SetCategory(sender, false);
    private void SetCategory(object sender, bool on)
    {
        if (!JunkReport.Busy && sender is FrameworkElement { DataContext: JunkCategory c }) { c.IsSelected = on; UpdateSelection(); }
    }

    /// <summary>The file's own tick box (the binding already stored the choice).</summary>
    private void FileTick_Click(object sender, RoutedEventArgs e) => UpdateSelection();

    private void FileRow_Down(object sender, MouseButtonEventArgs e) => _fileDownOn = RowOf(sender as ListBox, e.OriginalSource as DependencyObject);

    /// <summary>A click anywhere on a file row (not on its tick box or the scroll bar) includes or leaves out that file.</summary>
    private void FileRow_Up(object sender, MouseButtonEventArgs e)
    {
        var item = RowOf(sender as ListBox, e.OriginalSource as DependencyObject);
        var down = _fileDownOn; _fileDownOn = null;
        if (JunkReport.Busy || item == null || !ReferenceEquals(item, down) || item.DataContext is not ScanEntry entry || entry.Owner == null) return;
        for (var d = e.OriginalSource as DependencyObject; d != null && d != item; d = UpOf(d))
            if (d is ButtonBase or ScrollBar or Thumb) return;
        entry.IsChosen = !entry.IsChosen;
        UpdateSelection();
    }

    /// <summary>Space on a focused file row includes or leaves out that file.</summary>
    private void FileRow_Key(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.None) return;
        if (!JunkReport.Busy && e.OriginalSource is ListBoxItem { DataContext: ScanEntry { Owner: not null } entry })
        {
            entry.IsChosen = !entry.IsChosen;
            UpdateSelection();
            e.Handled = true;
        }
    }

    private static ListBoxItem? RowOf(ListBox? list, DependencyObject? from)
    {
        for (var d = from; d != null && d != list; d = UpOf(d))
            if (d is ListBoxItem item) return ItemsControl.ItemsControlFromItemContainer(item) == list ? item : null;
        return null;
    }

    private static DependencyObject? UpOf(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    // ---- right-click ----------------------------------------------------------------------------------------

    private static ScanEntry? EntryOf(object sender) => (sender as FrameworkElement)?.DataContext as ScanEntry;

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry) return;
        try
        {
            if (System.IO.File.Exists(entry.Path))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{entry.Path}\"") { UseShellExecute = true });
            else if (System.IO.Path.GetDirectoryName(entry.Path) is { } dir && System.IO.Directory.Exists(dir))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            else Status.Text = "That file and its folder are gone already. Scan again to refresh the list.";
        }
        catch (Exception ex) { Status.Text = "Could not open the folder. " + ex.Message; }
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry) return;
        try { Clipboard.SetText(entry.Path); Status.Text = "Path copied."; } catch { Status.Text = "Could not copy the path – the clipboard is busy."; }
    }

    /// <summary>Leaves out every other file of the category and chooses this one.</summary>
    private void OnlyThis_Click(object sender, RoutedEventArgs e)
    {
        if (JunkReport.Busy || EntryOf(sender) is not { Owner: { } c } entry) return;
        c.IsSelected = false;
        entry.IsChosen = true;
        UpdateSelection();
    }

    // ---- sorting the files ----------------------------------------------------------------------------------

    private void FileSort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key } b) return;
        if (key == _fileKey) _fileDesc = !_fileDesc;
        else { _fileKey = key; _fileDesc = key is "size" or "changed"; }
        if (b.DataContext is JunkCategory c) SortFiles(c);
        if (b.Parent is Panel heads) PaintFileHeads(heads);
    }

    private void FileHeads_Loaded(object sender, RoutedEventArgs e) { if (sender is Panel p) PaintFileHeads(p); }
    private void FileHeads_Visible(object sender, DependencyPropertyChangedEventArgs e) { if (sender is Panel p && p.IsVisible) PaintFileHeads(p); }

    /// <summary>▲ / ▼ on the active file column, like the category headers.</summary>
    private void PaintFileHeads(Panel heads)
    {
        foreach (var h in heads.Children.OfType<Button>())
        {
            if (h.Tag is not string key || !FileHeadTitles.TryGetValue(key, out var title)) continue;
            bool on = key == _fileKey;
            h.Content = title + (on ? (_fileDesc ? "  ▼" : "  ▲") : "");
            h.SetResourceReference(Control.ForegroundProperty, on ? "AccentLightBrush" : "SubTextBrush");
            System.Windows.Automation.AutomationProperties.SetName(h, $"Sort files by {title.ToLowerInvariant()}" + (on ? (_fileDesc ? ", descending" : ", ascending") : ""));
            h.ToolTip = on ? "Click to reverse the order" : "Click to sort the files by this column";
        }
    }

    /// <summary>Puts the open category's files in the chosen order (in place; the list view is refreshed).</summary>
    private void SortFiles(JunkCategory c)
    {
        if (c.Preview is not { Count: > 1 } files) return;
        var sig = _fileKey + (_fileDesc ? "-" : "+");
        if (_sortedAs.TryGetValue(files, out var was) ? was == sig : sig == "size-") return; // a fresh scan is already largest first
        Comparison<ScanEntry> cmp = _fileKey switch
        {
            "name" => (a, b) => Then(string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase), string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase)),
            "folder" => (a, b) => Then(string.Compare(a.Folder, b.Folder, StringComparison.CurrentCultureIgnoreCase), b.Bytes.CompareTo(a.Bytes)),
            "changed" => (a, b) => a.Modified.CompareTo(b.Modified),
            _ => (a, b) => a.Bytes.CompareTo(b.Bytes),
        };
        files.Sort(_fileDesc ? (a, b) => cmp(b, a) : cmp);
        _sortedAs.AddOrUpdate(files, sig);
        CollectionViewSource.GetDefaultView(files)?.Refresh();
    }

    private static int Then(int first, int second) => first != 0 ? first : second;

    // ---- confirmation and results ---------------------------------------------------------------------------

    /// <summary>The question asked before cleaning: what goes, per category, and that it is permanent.</summary>
    private static string ConfirmText(List<JunkCategory> selected, long size)
    {
        long files = selected.Sum(c => (long)c.ChosenCount);
        var sb = new System.Text.StringBuilder($"Delete {Format.Bytes(size)} ({files:N0} files) from {selected.Count} {(selected.Count == 1 ? "category" : "categories")}?\n\n");
        foreach (var c in selected)
        {
            if (c.IsRecycleBin) { sb.AppendLine($"• Recycle Bin – empty it completely ({Format.Bytes(c.SizeBytes)})"); continue; }
            if (!c.IsPartial) { sb.AppendLine($"• {c.Name} – all {c.ChosenCount:N0} files ({Format.Bytes(c.ChosenBytes)})"); continue; }
            sb.AppendLine($"• {c.Name} – only {c.ChosenCount:N0} of {c.Preview!.Count:N0} files ({Format.Bytes(c.ChosenBytes)})");
            var chosen = c.Preview.Where(x => x.IsChosen).Take(6).ToList();
            foreach (var x in chosen) sb.AppendLine($"      {x.Title} · {x.Folder} · {x.Size}");
            if (c.ChosenCount > chosen.Count) sb.AppendLine($"      and {c.ChosenCount - chosen.Count:N0} more");
        }
        sb.Append("\nFiles are deleted permanently, not moved to the Recycle Bin. Files that are in use, changed since the scan or no longer inside the category's folders are left in place.");
        sb.Append("\n\nTip: close your browsers first so their caches can be fully cleared.");
        if (selected.Any(c => c.IsRecycleBin)) sb.Append("\n\nThis permanently empties the entire Recycle Bin, including new items since the scan.");
        return sb.ToString();
    }

    /// <summary>"10 in use, 2 changed since the scan".</summary>
    private static string SkipSummary(IReadOnlyList<string> notes) =>
        notes.Count == 0 ? "in use or changed" :
        string.Join(", ", notes.Select(n => n[(n.LastIndexOf('|') + 1)..]).GroupBy(r => r).OrderByDescending(g => g.Count()).Take(3).Select(g => $"{g.Count():N0} {g.Key}"));

    private void Skipped_Click(object sender, RoutedEventArgs e)
    {
        if (_skipped.Count == 0) return;
        var sb = new System.Text.StringBuilder($"{_skipped.Count:N0} files were left in place:\n");
        foreach (var g in _skipped.Select(n => (Path: n[..n.LastIndexOf('|')], Why: n[(n.LastIndexOf('|') + 1)..])).GroupBy(x => x.Why).OrderByDescending(g => g.Count()))
        {
            sb.Append($"\n{g.Key} ({g.Count():N0})\n");
            foreach (var x in g.Take(8)) sb.Append("   ").Append(x.Path).Append('\n');
            if (g.Count() > 8) sb.Append($"   and {g.Count() - 8:N0} more\n");
        }
        sb.Append("\nFiles in use are usually freed once their app is closed. Scan again to see what is left.");
        SkinDialog.Show(Window.GetWindow(this), sb.ToString(), "Files left in place");
    }
}

/// <summary>Text → a small <see cref="ListUi.Pill"/> (file type, "312 of 2,077 chosen"). ConverterParameter "accent" for the accent colour.</summary>
public sealed class JunkPill : IValueConverter
{
    public static readonly JunkPill Instance = new();
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string { Length: > 0 } s ? ListUi.Pill(s, parameter as string == "accent" ? ListUi.Tone.Accent : ListUi.Tone.Neutral, 11) : null;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
