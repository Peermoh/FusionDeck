using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>Large files / Duplicate files: sorting, row clicks, empty states and the "scan while I'm away" results.</summary>
public partial class ToolsView
{
    /// <summary>File lists that came from an idle background check (so the status line can say so).</summary>
    private readonly HashSet<object> _idleLists = new(ReferenceEqualityComparer.Instance);
    private bool _idleLoading;
    private ListBoxItem? _downRow;

    // ---------- sorting ----------

    private IEnumerable<FoundFile> SortFiles(IEnumerable<FoundFile> list) => _fileSort.Key switch
    {
        "name" => _fileSort.Apply(list, f => f.Name, StringComparer.CurrentCultureIgnoreCase),
        "date" => _fileSort.Apply(list, f => f.Modified),
        "state" => _fileSort.Apply(list, f => f.IsSelected ? 0 : f.IsComponent ? 2 : 1),
        _ => _fileSort.Apply(list, f => f.Size),
    };

    /// <summary>Duplicate sets move as a whole; the copies inside a set keep their order.</summary>
    private IEnumerable<IGrouping<int, FoundFile>> SortSets(IEnumerable<IGrouping<int, FoundFile>> sets) => _fileSort.Key switch
    {
        "name" => _fileSort.Apply(sets, g => g.First().Name, StringComparer.CurrentCultureIgnoreCase),
        "date" => _fileSort.Apply(sets, g => g.Max(f => f.Modified)),
        "state" => _fileSort.Apply(sets, g => g.Any(f => f.IsSelected) ? 0 : g.All(f => f.IsComponent) ? 2 : 1),
        _ => _fileSort.Apply(sets, g => g.First().Size),
    };

    private void FileSort_Click(object sender, RoutedEventArgs e)
    {
        _fileSort.Click(sender, firstDescending: (sender as FrameworkElement)?.Tag as string is "size" or "date");
        UpdateFiles();
    }

    // ---------- a click anywhere on a file row marks it ----------

    private void FileRow_Down(object sender, MouseButtonEventArgs e) => _downRow = sender as ListBoxItem;

    private void FileRow_Up(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: FoundFile f } item || !ReferenceEquals(_downRow, item)) return;
        _downRow = null;
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        // the tick box and the folder button do their own thing
        for (var d = e.OriginalSource as DependencyObject; d != null && d != item; d = Up(d))
            if (d is ButtonBase or ScrollBar or Thumb) return;
        Mark(f, !f.IsSelected);
    }

    private void FileRow_Key(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || sender is not ListBoxItem { DataContext: FoundFile f } || e.OriginalSource is not ListBoxItem) return;
        Mark(f, !f.IsSelected);
        e.Handled = true;
    }

    private static DependencyObject? Up(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    private void ShowCount_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || FindBtn == null) return;
        var cap = ShowCount.SelectedIndex switch { 1 => 1000, 2 => 0, _ => ToolsService.DefaultCap };
        if (cap == ToolsService.LargeFileCap) return;
        Status.Text = cap == 0
            ? "Show all: every file of the chosen size is listed (up to 200,000). Press Scan to apply – with Any size on a whole drive this can take a while."
            : $"Press Scan to list the top {cap:N0} files.";
    }

    // ---------- nothing found ----------

    private void ShowEmpty(bool dup, DiskScans.Job job)
    {
        bool empty = !job.Running && job.Files is { Count: 0 };
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (!empty) return;
        var where = job.Root == DiskScans.Home ? "your user folder" : job.Root == DiskScans.All ? "all fixed drives" : job.Root;
        var min = SizeOf(job.Index);
        var size = min.Bytes == 0 ? (dup ? "files of any size (empty files are skipped)" : "files of any size") : $"files of at least {Format.Bytes(min.Bytes)}";
        int seen = ToolsService.LastScanned(dup);
        EmptyGlyph.Text = dup ? "\uE73E" : "\uE721";
        EmptyTitle.Text = dup ? $"No duplicate files found in {where}" : $"No files found in {where}";
        EmptySub.Text = $"Looked for {size}." + (seen > 0 ? $"  Scanned {seen:N0} files." : "") +
                        (dup ? "  Every file there is one of a kind." : "  Try a smaller \"At least\" size or another folder.");
    }

    // ---------- scan while I'm away ----------

    private void IdleScan_Click(object sender, RoutedEventArgs e)
    {
        bool on = IdleScan.IsChecked == true;
        var where = _root == DiskScans.Home ? "your user folder" : _root;
        if (!Ask(on
                ? $"Check {where} for large files (100 MB and up) and duplicate files (1 MB and up) while you're away?\n\n" +
                  "It only runs when you haven't used the mouse or keyboard for 5 minutes, the PC is plugged in and the processor is calm – " +
                  "at most once every 12 hours, at low priority. It stops the moment you come back.\n\nResults wait on this page for you to review. Nothing is deleted."
                : "Stop checking for large and duplicate files while you're away?", "Scan while I'm away"))
        { IdleScan.IsChecked = !on; return; }
        IdleFileReview.SetEnabled(on, _root);
        ShowIdle();
    }

    private void ShowIdle()
    {
        if (IdleScan == null) return;
        var p = IdleFileReview.Current;
        IdleScan.IsChecked = p.Enabled;
        IdleInfo.Text = p.Enabled
            ? IdleFileReview.Describe() + (p.LastNote.Length > 0 && !IdleFileReview.Running ? "  " + p.LastNote : "")
            : "Checks this folder for large and duplicate files when the PC is idle and plugged in, so results are ready when you open this page.";
        Wash(IdleRow, p.Enabled);
        Wash(AcRow, AppSettings.Current.FileReviewOnAC);
    }

    /// <summary>A switched-on option row: green edge and a faint green wash, so it's obvious it is active.</summary>
    private void Wash(Border row, bool on)
    {
        if (on && TryFindResource("GoodBrush") is SolidColorBrush g)
        {
            row.BorderBrush = new SolidColorBrush(Color.FromArgb(0x90, g.Color.R, g.Color.G, g.Color.B));
            row.Background = new SolidColorBrush(Color.FromArgb(0x16, g.Color.R, g.Color.G, g.Color.B));
        }
        else
        {
            row.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            row.Background = Brushes.Transparent;
        }
    }

    private void IdleChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.InvokeAsync(IdleChanged); return; }
        ShowIdle();
        if (IdleFileReview.Running || PFiles.Visibility != Visibility.Visible) return;
        var job = DiskScans.For(IsDup);
        // fresh idle results replace older idle results, but never a manual scan or files the user has marked
        if (job.Files != null && _idleLists.Contains(job.Files) && !job.Files.Any(f => f.IsSelected)) job.Files = null;
        _ = OfferIdleResults();
    }

    /// <summary>Opening the tab with nothing scanned yet: show what the last idle check found (files that are gone are dropped).</summary>
    private async Task OfferIdleResults()
    {
        bool dup = IsDup;
        var job = DiskScans.For(dup);
        var p = IdleFileReview.Current;
        if (_idleLoading || job.Running || job.Files != null || !p.Enabled || p.LastRunUtc == default) return;
        _idleLoading = true;
        try
        {
            var root = p.Root;
            var files = await Task.Run(() => IdleFileReview.Load(dup, root));
            if (files == null || IsDup != dup || PFiles.Visibility != Visibility.Visible || job.Running || job.Files != null) return;
            syncing = true;
            _root = job.Root = root;
            job.Index = dup ? 0 : 1; // the idle check uses 1 MB for duplicates and 100 MB for large files
            var item = root == DiskScans.Home ? "My user folder" : root;
            if (!DriveChoice.Items.Contains(item)) DriveChoice.Items.Add(item);
            DriveChoice.SelectedItem = item;
            MinSize.SelectedIndex = SizeRow(job.Index);
            RootText.Text = _root;
            syncing = false;
            _idleLists.Add(files);
            ResetResults();
            PresentFiles(files);
            ScanUpdate(dup);
        }
        finally { syncing = false; _idleLoading = false; }
    }
}
