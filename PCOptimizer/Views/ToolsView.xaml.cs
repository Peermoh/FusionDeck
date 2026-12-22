using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

public partial class ToolsView : UserControl
{
    private List<InstalledProgram> _programs = new();
    private List<ProgramRow> _rows = new();
    private List<FoundFile> _files = new();
    private string _root = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
    private bool syncing;
    /// <summary>
    /// "At least" choices in display order. Key is the number DiskScans remembers per tab (0 = 1 MB and 1 = 100 MB are what
    /// its automatic scans use, so those keys keep their old meaning; new choices got new keys).
    /// </summary>
    private static readonly (string Text, long Bytes, int Key)[] Sizes =
    {
        ("Any size", 0, 5), ("At least 1 MB", 1L << 20, 0), ("At least 10 MB", 10L << 20, 6), ("At least 100 MB", 100L << 20, 1),
        ("At least 500 MB", 500L << 20, 2), ("At least 1 GB", 1L << 30, 3), ("At least 5 GB", 5L << 30, 4),
    };
    private static int SizeRow(int key) => Math.Max(0, Array.FindIndex(Sizes, z => z.Key == key));
    private static (string Text, long Bytes, int Key) SizeOf(int key) => Sizes[SizeRow(key)];
    private readonly SortHeads _progSort, _fileSort;
    private static readonly int[] Minutes = { 15, 30, 60, 90, 120, 180, 240, 360, 480 };

    public ToolsView()
    {
        InitializeComponent();
        foreach (var s in Sizes) MinSize.Items.Add(s.Text);
        _progSort = new SortHeads("name", false, HeadProg, HeadPSize, HeadPDate);
        _fileSort = new SortHeads("size", true, HeadFile, HeadFSize, HeadFDate, HeadFState);
        ShowCount.SelectedIndex = ToolsService.LargeFileCap switch { 1000 => 1, <= 0 => 2, _ => 0 };
        IdleFileReview.Start();
        foreach (var m in Minutes) TMinutes.Items.Add(m < 60 ? $"{m} minutes" : m == 60 ? "1 hour" : $"{m / 60.0:0.#} hours");
        RootText.Text = _root;
        ShowTimer();
        Loaded += async (_, _) => {
            DiskScans.Changed+=ScanUpdate;
            IdleFileReview.Changed+=IdleChanged;
            if(PFiles.Visibility==Visibility.Visible)BindScan();
            HeadingFollowsTab();
            if(TUninst.IsChecked==true&&_programs.Count==0)await LoadPrograms();
        };
        Unloaded+=(_,_)=>{DiskScans.Changed-=ScanUpdate;IdleFileReview.Changed-=IdleChanged;};
    }

    private bool IsDup => TDup.IsChecked == true;

    private async void Tab_Changed(object sender, RoutedEventArgs e)
    {
        if (PUninst == null) return;
        PUninst.Visibility = TUninst.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PFiles.Visibility = TLarge.IsChecked == true || IsDup ? Visibility.Visible : Visibility.Collapsed;
        PDrives.Visibility = TDrives.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PTimer.Visibility = TTimer.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PCtx.Visibility = TCtx.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if(IsLoaded)HeadingFollowsTab();
        if(TUninst.IsChecked==true&&_programs.Count==0&&IsLoaded){await LoadPrograms();return;}
        Status.Text = "";
        if (PCtx.Visibility == Visibility.Visible) { ShowShellMenu(); await LoadCtx(); }
        if (PFiles.Visibility == Visibility.Visible)
        {
            FilesHelp.Text = IsDup
                ? "Compare paths in each matching set. Mark only copies you do not need. Keep at least one. App components are protected."
                : "Check the name and folder before marking a file – click anywhere on a row to mark it. App components are protected.";
            BindScan();
        }
        if (TDrives.IsChecked == true && DriveList.Items.Count == 0) await LoadDrives();
        if (TTimer.IsChecked == true) ShowTimer();
    }

    // ---------- uninstaller ----------

    private async Task LoadPrograms()
    {
        Status.Text = "Reading installed programs…";
        ProgSummary.Text = "Reading installed programs…";
        var ticked = _rows.Where(r => r.IsTicked).Select(r => r.Program).ToHashSet();
        _programs = await Task.Run(ToolsService.GetInstalledPrograms);
        _rows = _programs.Select(p => new ProgramRow(p) { IsTicked = ticked.Contains(p) }).ToList();
        if(TUninst.IsChecked==true)ApplyFilter();
    }

    private void ApplyFilter()
    {
        var q = Search.Text.Trim();
        IEnumerable<ProgramRow> list = q.Length == 0 ? _rows : _rows.Where(r => r.Program.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || r.Program.Publisher.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        list = _progSort.Key switch
        {
            "size" => _progSort.Apply(list, r => r.Program.SizeBytes),
            "date" => _progSort.Apply(list, r => r.Installed),
            _ => _progSort.Apply(list, r => r.Program.Name, StringComparer.CurrentCultureIgnoreCase),
        };
        var shown = list.ToList();
        var selected = ProgList.SelectedItem;
        ProgList.ItemsSource = shown;
        if (selected != null && shown.Contains(selected)) ProgList.SelectedItem = selected;
        long known = _programs.Sum(p => Math.Max(0, p.SizeBytes));
        ProgSummary.Text = $"{_programs.Count} programs" + (q.Length > 0 ? $"  ·  {shown.Count} match" : "") + (known > 0 ? $"  ·  {Format.Bytes(known)} where the size is known" : "");
        Status.Text = "Uninstall runs each program's own uninstaller – the same as Settings → Apps. Microsoft Store apps are in Windows Apps settings.";
        UpdateProgChosen();
    }

    /// <summary>Summary of the ticked programs and the state of the Uninstall button.</summary>
    private void UpdateProgChosen()
    {
        var ticked = _rows.Where(r => r.IsTicked).ToList();
        long bytes = ticked.Sum(r => Math.Max(0, r.Program.SizeBytes));
        ProgChosen.Text = ticked.Count > 0
            ? $"{ticked.Count} ticked" + (bytes > 0 ? $"  ·  {Format.Bytes(bytes)}" : "") + "  ·  their uninstallers open one after another"
            : ProgList.SelectedItem is ProgramRow r ? $"Selected: {r.Name}" + (r.Program.SizeBytes > 0 ? $"  ·  {r.SizeText}" : "") : "Click a program for details, or tick several to uninstall in turn.";
        UninstBtn.Content = ticked.Count > 1 ? $"Uninstall {ticked.Count} programs" : ticked.Count == 1 ? $"Uninstall \"{Short(ticked[0].Name)}\"" : "Uninstall selected";
        UninstBtn.IsEnabled = !_uninstalling && (ticked.Count > 0 || ProgList.SelectedItem is ProgramRow);
    }

    private bool _uninstalling;
    private static string Short(string s) => s.Length > 28 ? s[..27] + "…" : s;
    private void ProgTick_Click(object sender, RoutedEventArgs e) => UpdateProgChosen();
    /// <summary>Column title clicked: sort by it, a second click reverses. Size and date start with the biggest / newest.</summary>
    private void ProgSort_Click(object sender, RoutedEventArgs e)
    {
        _progSort.Click(sender, firstDescending: (sender as FrameworkElement)?.Tag as string is "size" or "date");
        if (_programs.Count > 0) ApplyFilter();
    }
    private void ProgList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // a new program was picked: the "where it keeps its files" card belonged to the previous one (leftover lists stay)
        if (LeftoverBtn.Visibility != Visibility.Visible) AppFilesCard.Visibility = Visibility.Collapsed;
        UpdateProgChosen();
    }

    private void Search_Changed(object sender, TextChangedEventArgs e) { if (_programs.Count > 0) ApplyFilter(); }
    private async void UninstRefresh_Click(object sender, RoutedEventArgs e) => await LoadPrograms();

    private async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        var targets = _rows.Where(r => r.IsTicked).Select(r => r.Program).ToList();
        if (targets.Count == 0 && ProgList.SelectedItem is ProgramRow sel) targets.Add(sel.Program);
        if (targets.Count == 0) { Status.Text = "Click a program in the list first."; return; }
        var question = targets.Count == 1
            ? $"Uninstall \"{targets[0].Name}\"?\n\nIts own uninstaller will open – follow its steps."
            : $"Uninstall these {targets.Count} programs?\n\n• " + string.Join("\n• ", targets.Select(p => p.Name)) +
              "\n\nEach program's own uninstaller opens in turn – follow its steps. The next one starts when the previous one closes.";
        int hidden = targets.Count(t => !ProgList.Items.OfType<ProgramRow>().Any(r => ReferenceEquals(r.Program, t)));
        if (hidden > 0) question += $"\n\n({hidden} of these {(hidden == 1 ? "is" : "are")} hidden by the search box.)";
        if (SkinDialog.Show(Window.GetWindow(this), question,
                "Uninstaller", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _uninstalling = true; UpdateProgChosen();
        var notes = new List<string>();
        try
        {
            for (int i = 0; i < targets.Count; i++)
            {
                var p = targets[i];
                Status.Text = $"Waiting for the \"{p.Name}\" uninstaller…" + (targets.Count > 1 ? $" ({i + 1} of {targets.Count})" : "");
                notes.Add(await ToolsService.UninstallAsync(p));
            }
        }
        finally { _uninstalling = false; }
        var keep = string.Join(" ", notes);
        Status.Text = keep;
        await LoadPrograms();
        // look for what the uninstallers left behind
        var still = new List<string>();
        var left = new List<FoundFile>();
        foreach (var p in targets)
        {
            if (await Task.Run(() => ToolsService.StillListed(p))) { still.Add(p.Name); continue; }
            left.AddRange(await Task.Run(() => ToolsService.FindAppFolders(p)));
        }
        foreach (var r in _rows) if (targets.Contains(r.Program)) r.IsTicked = false;
        UpdateProgChosen();
        var tail = still.Count > 0 ? $" Still installed: {string.Join(", ", still.Select(n => $"\"{n}\""))} (the uninstaller may have been cancelled)." : "";
        if (targets.Count == 1)
        {
            if (still.Count > 0) Status.Text = keep + tail;
            else Status.Text = keep + (left.Count == 0 ? " Nothing left behind was found." : $" {left.Count} leftover(s) found – see below.");
            if (still.Count == 0 && left.Count > 0) ShowAppFiles(targets[0], left, leftovers: true);
        }
        else
        {
            Status.Text = keep + tail + (left.Count == 0 ? " Nothing left behind was found." : $" {left.Count} leftover(s) found – see below.");
            if (left.Count > 0) ShowAppFiles($"Left behind by {targets.Count - still.Count} programs", left, leftovers: true);
        }
    }

    // ---------- app files / leftovers ----------

    private List<FoundFile> _appFiles = new();

    private void ShowAppFiles(InstalledProgram p, List<FoundFile> folders, bool leftovers) =>
        ShowAppFiles(leftovers ? $"Left behind by {p.Name}" : $"Where {p.Name} keeps its files", folders, leftovers);

    private void ShowAppFiles(string title, List<FoundFile> folders, bool leftovers)
    {
        _appFiles = folders;
        AppFilesList.ItemsSource = folders;
        AppFilesTitle.Text = title;
        AppFilesHelp.Text = leftovers
            ? "Still there after uninstalling: folders (settings, caches, logs), shortcuts, registry keys, services and scheduled tasks. Nothing is ticked – check each one, then tick what to remove. Folders and shortcuts go to the Recycle Bin; registry keys are saved to a .reg backup first (double-click it to put a key back). Services and tasks are shown only."
            : "Everywhere it was found: install folder, AppData (Roaming/Local/LocalLow), ProgramData, Documents/Saved Games, Temp, Start-menu and desktop shortcuts, registry keys, services and scheduled tasks. Uninstall the program first; removing these while it's installed can break it.";
        LeftoverBtn.Visibility = leftovers ? Visibility.Visible : Visibility.Collapsed;
        AppFilesCard.Visibility = Visibility.Visible;
    }

    private async void AppFiles_Click(object sender, RoutedEventArgs e)
    {
        if (ProgList.SelectedItem is not ProgramRow row) { Status.Text = "Click a program in the list first."; return; }
        var p = row.Program;
        Status.Text = "Looking for its folders…";
        var folders = await Task.Run(() => ToolsService.FindAppFolders(p));
        Status.Text = folders.Count == 0 ? $"Nothing found for \"{p.Name}\" (it may keep its files somewhere unusual)." : "";
        if (folders.Count > 0) ShowAppFiles(p, folders, leftovers: false);
        else AppFilesCard.Visibility = Visibility.Collapsed;
    }

    private void AppFolderOpen_Click(object sender, RoutedEventArgs e)
    {
        if (AppFilesList.SelectedItem is FoundFile f) ToolsService.OpenTrace(f);
        else Status.Text = "Click an entry in the list first.";
    }

    private void AppFilesHide_Click(object sender, RoutedEventArgs e) => AppFilesCard.Visibility = Visibility.Collapsed;

    private async void LeftoverRecycle_Click(object sender, RoutedEventArgs e)
    {
        var chosen = _appFiles.Where(f => f.IsSelected && f.CanRemove).ToList();
        if (chosen.Count == 0) { Status.Text = "Tick the leftovers to remove first."; return; }
        if (SkinDialog.Show(Window.GetWindow(this), "Remove these leftovers?\n\n• " + string.Join("\n• ", chosen.Select(f => f.Path)) +
                "\n\nFolders and shortcuts go to the Recycle Bin. Registry keys are saved to a .reg backup in FusionDeck's Backups folder first.", "Leftovers", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var errors = await Task.Run(() => chosen.Select(f => f.Kind switch
        {
            "Registry" => ToolsService.RemoveRegistryKey(f.Path),
            "Shortcut" => ToolsService.RecycleShortcut(f.Path),
            _ => ToolsService.RecycleFolder(f.Path),
        }).Where(x => x.Length > 0).ToList());
        _appFiles = _appFiles.Where(f => !chosen.Contains(f) || errors.Any(x => x.Contains(f.Path))).ToList();
        AppFilesList.ItemsSource = _appFiles;
        Status.Text = $"Removed {chosen.Count - errors.Count} item(s)." + (errors.Count > 0 ? " Couldn't remove: " + string.Join("; ", errors.Take(2)) : "");
        if (_appFiles.Count == 0) AppFilesCard.Visibility = Visibility.Collapsed;
    }

    private void AppsSettings_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true }); } catch { }
    }

    // ---------- large files / duplicates ----------

    private void AutoScanChanged(object sender,RoutedEventArgs e){
        var settings=AppSettings.Current;
        bool enabled=ScanOnAC.IsChecked==true;
        if(SkinDialog.Show(Window.GetWindow(this),enabled?"Scan your user folder for large files and duplicates once per session while plugged in, including while working? Scans pause on battery. Nothing is deleted.":"Turn off connected-power review? The separate weekly idle setting is unchanged.","File review",MessageBoxButton.YesNo,MessageBoxImage.Question, MessageBoxResult.No)!=MessageBoxResult.Yes){ScanOnAC.IsChecked=settings.FileReviewOnAC;return;}
        settings.FileReviewOnAC=enabled;settings.Save();
        if(enabled)DiskScans.StartWhenConnected();
        else {DiskScans.StopAutomatic();if(settings.AutoFileReview)DiskScans.Startup();}
        BindScan();
    }
    private void BindScan(){
        ScanOnAC.IsChecked=AppSettings.Current.FileReviewOnAC;
        if(IsLoaded)DiskScans.StartWhenConnected();
        var job=DiskScans.For(IsDup);
        syncing=true;
        _root=job.Root;
        DriveChoice.Items.Clear();
        DriveChoice.Items.Add("My user folder");
        DriveChoice.Items.Add(DiskScans.All);
        foreach(var d in DiskScans.Drives())DriveChoice.Items.Add(d);
        if(_root!=DiskScans.Home&&!DriveChoice.Items.Contains(_root))DriveChoice.Items.Add(_root);
        DriveChoice.SelectedItem=_root==DiskScans.Home?"My user folder":_root;
        MinSize.SelectedIndex=SizeRow(job.Index);
        CapBox.Visibility=IsDup?Visibility.Collapsed:Visibility.Visible;
        RootText.Text=_root;
        syncing=false;
        ShowIdle();
        ResetResults();ScanUpdate(IsDup);
        _=OfferIdleResults();
    }
    private void ScanUpdate(bool dup){
        if(PFiles.Visibility!=Visibility.Visible||IsDup!=dup)return;
        if(DiskScans.For(dup).Running && _files.Count!=0)ResetResults();
        var job=DiskScans.For(dup);
        StopBtn.IsEnabled=job.Running;
        DriveChoice.IsEnabled=FindBtn.IsEnabled=MinSize.IsEnabled=ShowCount.IsEnabled=!job.Running;
        if(job.Files!=null&&!ReferenceEquals(job.Files,_files))PresentFiles(job.Files);
        Status.Text=job.Paused
            ? (AppSettings.Current.FileReviewOnAC?"Paused until power is connected.":"Paused. Resumes on AC after 2 minutes idle.")+(job.Status.StartsWith("Looked at")||job.Status.StartsWith("Comparing")?"   /   "+job.Status:"")
            : job.Files!=null&&_idleLists.Contains(job.Files) ? IdleFileReview.Describe()
            : job.Status+"   /   "+(dup?"Keep at least one copy in each set.":CapText()+", biggest first.");
        ShowEmpty(dup,job);
    }
    private static string CapText()=>ToolsService.LargeFileCap switch{<=0=>"All matching files (up to 200,000)",var n=>$"Top {n:N0} by size"};
    private void SelectDrive(object sender,SelectionChangedEventArgs e){
        if(syncing||DriveChoice.SelectedItem is not string choice)return;
        _root=choice=="My user folder"?DiskScans.Home:choice;
        RootText.Text=_root;ResetResults();Status.Text="Press Scan to check this location.";
        // The scan while you're away keeps its own folder unless you agree to switch it.
        if(IdleFileReview.Current.Enabled&&!string.Equals(IdleFileReview.Current.Root,_root,StringComparison.OrdinalIgnoreCase)
           &&SkinDialog.Show(Window.GetWindow(this),$"Also use {(_root==DiskScans.Home?"your user folder":_root)} for the scan while you're away?\n\nNo keeps the current folder for that scan.","File review",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
            IdleFileReview.SetRoot(_root);
        ShowIdle();
    }
    private void PickRoot_Click(object sender, RoutedEventArgs e){
        if(DiskScans.For(IsDup).Running){Status.Text="Stop the current scan before changing folders.";return;}
        var d=new OpenFolderDialog{Title="Choose a folder",InitialDirectory=_root==DiskScans.All?DiskScans.Home:_root};
        if(d.ShowDialog(Window.GetWindow(this))==true){
            if(!DriveChoice.Items.Contains(d.FolderName))DriveChoice.Items.Add(d.FolderName);
            DriveChoice.SelectedItem=d.FolderName;
        }
    }
    private void ResetResults(){
        FilesHelp.Visibility=Visibility.Visible;
        EmptyState.Visibility=Visibility.Collapsed;
        _files=new(); FileList.ItemsSource=null;
        FileFilter.SelectedIndex=0;FileQuery.Clear();
        FileSummary.Visibility=Visibility.Collapsed;ResultsBox.Visibility=Visibility.Visible;
        Breakdown.Content="Statistics";Breakdown.IsEnabled=false;
        UpdateFiles();
    }
    private void SwitchStats(object sender,RoutedEventArgs e){
        bool show=FileSummary.Visibility!=Visibility.Visible;
        if(show&&FileStats.Children.Count==0)ShowFileSummary(IsDup);
        FileSummary.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        ResultsBox.Visibility=show?Visibility.Collapsed:Visibility.Visible;
        Breakdown.Content=show?"Back to files":"Statistics";
    }
    private void FilterFiles(object sender,RoutedEventArgs e){if(FileList!=null)UpdateFiles();}
    private void UpdateFiles(){
        string query=FileQuery.Text.Trim();
        bool Match(FoundFile f)=>f.Path.Contains(query,StringComparison.OrdinalIgnoreCase)||f.GroupText.Contains(query,StringComparison.OrdinalIgnoreCase);
        bool Filter(FoundFile f)=>FileFilter.SelectedIndex switch{0=>f.CanChoose,2=>f.IsSelected,3=>f.IsComponent,_=>true};
        var rows=IsDup?SortSets(_files.GroupBy(f=>f.Group).Where(g=>g.Any(Filter)&&g.Any(Match))).SelectMany(g=>g).ToList():
                SortFiles(_files.Where(f=>Filter(f)&&Match(f))).ToList();
        FileList.ItemsSource=rows;
        ResultLine.Text=_files.Count==0?"":rows.Count==0?"No matches. Try All files or clear the search.":
            (IsDup?$"{rows.Select(f=>f.Group).Distinct().Count()} sets including kept copies   /   ":"")+$"{rows.Count} of {_files.Count} files   /   {_files.Count(f=>f.IsComponent)} protected in scan";
        CountChosen();
    }
    private void CountChosen(){
        var picked=_files.Where(f=>f.IsSelected).ToList();
        ChosenLine.Text=picked.Count==0?"Nothing marked":$"{Format.Bytes(picked.Sum(f=>f.Size))} in {picked.Count} file{(picked.Count==1?"":"s")}";
        ChosenLine.ToolTip="Counts marked files hidden by the filter or search too";
        RecycleBtn.IsEnabled=picked.Count!=0;
    }
    private void ClearPicks(object sender,RoutedEventArgs e){
        foreach(var f in _files.Where(f=>f.IsSelected))f.IsSelected=false;
        UpdateFiles();
    }
    private void PickFile(object sender,RoutedEventArgs e){
        if(sender is not CheckBox {DataContext:FoundFile f} box)return;
        Mark(f,box.IsChecked==true);
    }
    /// <summary>The one path for marking a file – the tick box, a click on the row and Space all come here.</summary>
    private void Mark(FoundFile f,bool on){
        if(on&&!f.CanChoose){Status.Text=$"{f.Name} is protected (app or system file) and can't be marked.";f.IsSelected=false;return;}
        f.IsSelected=on;
        if(IsDup&&f.IsSelected&&!_files.Any(x=>x.Group==f.Group&&!x.IsSelected)){
            f.IsSelected=false;
            Status.Text="Keep one copy in "+f.GroupText+". Unmark another copy before choosing this one.";
        }
        if(FileFilter.SelectedIndex==2)UpdateFiles();else CountChosen();
    }
    internal void PresentFiles(List<FoundFile> files){
        _files=files;
        DiskScans.For(IsDup).Files=files;
        if(files.Count>0){
            FilesHelp.Visibility=Visibility.Collapsed;
            Status.Text=IsDup?"Compare folders within each set. Mark only extra copies. Keep at least one.":"Mark only files you no longer need.";
        }
        if(files.Count>0&&files.All(f=>f.IsComponent)){
            FileFilter.SelectedIndex=1;
            Status.Text="All results are protected. Removing app components can break installed software.";
        }
        FileStats.Children.Clear();TypeBars.Children.Clear();FolderBars.Children.Clear();
        Breakdown.IsEnabled=files.Count>0;
        UpdateFiles();
    }
    private void Find_Click(object sender,RoutedEventArgs e){
        var size=Sizes[Math.Max(0,MinSize.SelectedIndex)];
        if(!IsDup)ToolsService.LargeFileCap=ShowCount.SelectedIndex switch{1=>1000,2=>0,_=>ToolsService.DefaultCap};
        // duplicates never compare empty files, so "Any size" there means 1 byte and up
        ResetResults();DiskScans.Start(IsDup,_root,size.Key,IsDup?Math.Max(1,size.Bytes):size.Bytes);
    }
    private void Stop_Click(object sender,RoutedEventArgs e)=>DiskScans.For(IsDup).Token?.Cancel();

    // ---------- summary of found files ----------

    private static string TypeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".webm" or ".m4v" => "Videos",
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".heic" or ".raw" or ".cr2" or ".nef" or ".bmp" or ".webp" or ".psd" => "Pictures",
        ".mp3" or ".flac" or ".wav" or ".m4a" or ".aac" or ".ogg" => "Music",
        ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => "Archives",
        ".iso" or ".img" or ".vhd" or ".vhdx" or ".vmdk" => "Disk images",
        ".exe" or ".msi" or ".msix" or ".appx" => "Installers",
        ".pdf" or ".docx" or ".doc" or ".xlsx" or ".pptx" or ".txt" => "Documents",
        ".pak" or ".bin" or ".dat" or ".cache" or ".bundle" => "Game / app data",
        "" => "No extension",
        var e => e.TrimStart('.').ToUpperInvariant() + " files",
    };

    private Border StatCard(string label, string value, string glyph)
    {
        var sp = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        var ic = new TextBlock { Text = glyph, FontFamily = (System.Windows.Media.FontFamily)FindResource("IconFont"), FontSize = 14, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        ic.SetResourceReference(TextBlock.ForegroundProperty, "AccentLightBrush");
        head.Children.Add(ic);
        head.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("Sub"), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(head);
        sp.Children.Add(new TextBlock { Text = value, TextWrapping=TextWrapping.Wrap, FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
        return new Border { Style = (Style)FindResource("Card"), Child = sp };
    }

    private static void Bars(Panel host, IEnumerable<(string Name, long Bytes, int Count)> rows, long total)
    {
        host.Children.Clear();
        foreach (var (name, bytes, count) in rows)
        {
            var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var size = new TextBlock { Text = $"{Format.Bytes(bytes)} · {count}", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            size.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
            DockPanel.SetDock(size, Dock.Right);
            dp.Children.Add(size);
            var st = new StackPanel();
            st.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = name, Margin = new Thickness(0, 0, 0, 3) });
            st.Children.Add(new ProgressBar { Maximum = 100, Value = total > 0 ? 100.0 * bytes / total : 0 });
            dp.Children.Add(st);
            host.Children.Add(dp);
        }
        if (host.Children.Count == 0) host.Children.Add(new TextBlock { Text = "–", Opacity = 0.6 });
    }

    /// <summary>Totals, the file types and the folders that use the most space – shown automatically after every search.</summary>
    private void ShowFileSummary(bool dup)
    {
        FileStats.Children.Clear();
        if (_files.Count == 0) { FileSummary.Visibility = Visibility.Collapsed; return; }
        // for duplicates the space that counts is the extra copies (ticked); for large files, everything found
        var counted = dup ? _files.GroupBy(f=>f.Group).SelectMany(g=>g.OrderByDescending(f=>f.IsComponent).Skip(1).Where(f=>f.CanChoose)).ToList() : _files;
        long total = counted.Sum(f => f.Size);
        if (dup)
        {
            var sets = _files.GroupBy(f => f.Group).ToList();
            var biggest = sets.OrderByDescending(g => g.Sum(f => f.Size) - g.First().Size).First();
            FileStats.Children.Add(StatCard("Reviewable extras", Format.Bytes(total), "\uE74D"));
            FileStats.Children.Add(StatCard("Sets of identical files", $"{sets.Count}  ({_files.Count} files)", "\uE8C8"));
            FileStats.Children.Add(StatCard("Largest matching set", $"{biggest.First().Name}  ×{biggest.Count()}", "\uE7C3"));
            TypesTitle.Text = "EXTRA COPIES BY FILE TYPE";
        }
        else
        {
            var largest = _files.OrderByDescending(f => f.Size).First();
            FileStats.Children.Add(StatCard("Found", $"{Format.Bytes(total)} in {_files.Count} files", "\uEDA2"));
            FileStats.Children.Add(StatCard("Largest file", $"{largest.SizeText} · {largest.Name}", "\uE7C3"));
            var old = _files.Where(f => f.Modified != default && f.Modified < DateTime.Now.AddYears(-1)).ToList();
            FileStats.Children.Add(StatCard("Not changed for a year+", $"{Format.Bytes(old.Sum(f => f.Size))} in {old.Count}", "\uE823"));
            TypesTitle.Text = "BY FILE TYPE";
        }
        Bars(TypeBars, counted.GroupBy(f => TypeOf(f.Path)).Select(g => (g.Key, g.Sum(f => f.Size), g.Count())).OrderByDescending(x => x.Item2).Take(6), total);
        Bars(FolderBars, counted.GroupBy(f => f.Folder, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.Sum(f => f.Size), g.Count())).OrderByDescending(x => x.Item2).Take(6), total);
        FileSummary.Visibility = Visibility.Collapsed;
    }

    private void ShowRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FoundFile f }) { FileList.SelectedItem = f; ToolsService.ShowInExplorer(f.Path); }
    }

    private void ShowFile_Click(object sender, RoutedEventArgs e)
    {
        if (FileList.SelectedItem is FoundFile f) ToolsService.ShowInExplorer(f.Path);
        else Status.Text = "Click a file in the list first.";
    }

    private async void Recycle_Click(object sender, RoutedEventArgs e)
    {
        var chosen = _files.Where(f => f.IsSelected && f.CanChoose).ToList();
        if (chosen.Count == 0) { Status.Text = "Tick the files to remove first."; return; }
        if (IsDup)
        {
            // never remove every copy of a set
            var allGone = _files.GroupBy(f => f.Group).Where(g => g.All(f => f.IsSelected)).Select(g => g.Key).ToList();
            if (allGone.Count > 0)
            {
                SkinDialog.Show(Window.GetWindow(this), $"In set(s) {string.Join(", ", allGone)} every copy is ticked. Untick at least one copy in each set so you keep the file.",
                    "Keep one copy", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
        }
        var kept=_files.Except(chosen).ToList();
        var names=string.Join("\n\n",chosen.Select(f=>$"{f.GroupText}  {f.SizeText}\n{f.Path}"));
        if(SkinDialog.Show(Window.GetWindow(this),$"Move {chosen.Count} files ({Format.Bytes(chosen.Sum(f=>f.Size))}) to the Recycle Bin? This includes files hidden by filters.\n\n{names}",
          "Review files before removal",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        PFiles.IsEnabled=false;
        TUninst.Parent.SetValue(IsEnabledProperty,false);
        try{
            Status.Text="Rechecking files before recycling...";
            var errors=await Task.Run(()=>chosen.Select(f=>{
                var issue=ToolsService.Recheck(f,kept);
                return issue.Length>0?issue:ToolsService.Recycle(f.Path);
            }).Where(x=>x.Length>0).ToList());
            var left=_files.Where(f=>!f.IsSelected||File.Exists(f.Path)).ToList();
            foreach(var f in left)f.IsSelected=false;
            if(IsDup)left=left.GroupBy(f=>f.Group).Where(g=>g.Count()>1).SelectMany(g=>g).ToList();
            ResetResults();PresentFiles(left);
            Status.Text=$"Recycled {chosen.Count-errors.Count}. Skipped {errors.Count}.";
            if(errors.Count>0)SkinDialog.Show(Window.GetWindow(this),string.Join("\n",errors),"Skipped files",MessageBoxButton.OK,MessageBoxImage.Information);
        }finally{PFiles.IsEnabled=true;TUninst.Parent.ClearValue(IsEnabledProperty);}
    }

    // ---------- drives ----------

    private async Task LoadDrives()
    {
        Status.Text = "Reading drives…";
        var drives = await ToolsService.GetDrivesAsync();
        DriveList.ItemsSource = drives;
        if (drives.Count > 0) DriveList.SelectedIndex = 0;
        Status.Text = "";
    }

    private async void DrivesRefresh_Click(object sender, RoutedEventArgs e) => await LoadDrives();

    private async void Optimize_Click(object sender, RoutedEventArgs e)
    {
        if (DriveList.SelectedItem is not DriveRow d) { Status.Text = "Pick a drive first."; return; }
        OptBtn.IsEnabled = false;
        OptOut.Text = d.Media == "SSD" ? $"Sending TRIM to {d.Letter}… (usually under a minute)" : $"Optimizing {d.Letter}… (a hard disk can take a long time – you can keep using the PC)";
        OptOut.Text = await ToolsService.OptimizeAsync(d);
        OptBtn.IsEnabled = true;
        await LoadDrives();
    }

    // ---------- timer ----------

    private void ShowTimer() =>
        TimerText.Text = ToolsService.ScheduledAt is { } t ? $"⏰ {ToolsService.ScheduledAction} scheduled for {t:t}." : "Nothing scheduled.";

    private bool Ask(string text, string title = "FusionDeck") =>
        SkinDialog.Show(Window.GetWindow(this), text, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private async void Schedule_Click(object sender, RoutedEventArgs e)
    {
        bool restart = TAction.SelectedIndex == 1;
        int minutes = Minutes[Math.Max(0, TMinutes.SelectedIndex)];
        if (!Ask($"{(restart ? "Restart" : "Shut down")} this PC in {minutes} minute(s)?\n\nUnsaved work in open apps can be lost. You can cancel it here until then.", "Shutdown timer")) return;
        Status.Text = await ToolsService.ScheduleAsync(restart, minutes);
        ShowTimer();
    }

    private async void CancelSchedule_Click(object sender, RoutedEventArgs e)
    {
        Status.Text = await ToolsService.CancelScheduleAsync();
        ShowTimer();
    }

    // ---------- right-click menu ----------

    private List<CtxEntry> _ctx = new();

    private void ShowShellMenu()
    {
        var st = AppSettings.Current;
        ShellOn.IsChecked = st.ShellMenuOn && ShellMenu.IsInstalled;
        if (_shellBoxes.Count == 0) BuildShellItems();
        foreach (var cb in _shellBoxes)
        {
            cb.IsChecked = st.ShellMenuItems.Contains((string)cb.Tag);
            cb.IsEnabled = ShellOn.IsChecked == true;
        }
        PaintShellRows();
        ShellApplyBtn.IsEnabled = ShellOn.IsChecked == true;
        ClassicMenu.Visibility = RightClickMenu.IsWindows11 ? Visibility.Visible : Visibility.Collapsed;
        ClassicMenu.IsChecked = RightClickMenu.ClassicMenu;
        ShellNote.Text = RightClickMenu.IsWindows11 && !RightClickMenu.ClassicMenu
            ? "Windows 11 note: Windows only lets Store-packaged apps into its short menu, so the FusionDeck menu is under \"Show more options\" (or Shift + right-click). Tick \"Classic right-click menu\" to always get the full menu."
            : "";
    }

    private void ShellOn_Click(object sender, RoutedEventArgs e)
    {
        var st = AppSettings.Current;
        if (!Ask(ShellOn.IsChecked == true ? "Add the FusionDeck entries to the right-click menu in File Explorer?" : "Remove the FusionDeck entries from the right-click menu?", "Right-click menu"))
        { ShellOn.IsChecked = !(ShellOn.IsChecked == true); return; }
        if (ShellOn.IsChecked == true)
        {
            st.ShellMenuOn = true;
            Status.Text = ShellMenu.Install(st.ShellMenuItems);
        }
        else
        {
            st.ShellMenuOn = false;
            Status.Text = ShellMenu.Remove();
        }
        st.Save();
        ShowShellMenu();
    }

    private void ShellApply_Click(object sender, RoutedEventArgs e)
    {
        if (!Ask("Update the FusionDeck entries in the right-click menu to the ticked ones?", "Right-click menu")) return;
        var st = AppSettings.Current;
        st.ShellMenuItems = _shellBoxes.Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
        st.ShellMenuOn = true;
        st.Save();
        Status.Text = st.ShellMenuItems.Count == 0 ? ShellMenu.Remove() : ShellMenu.Install(st.ShellMenuItems);
        ShowShellMenu();
    }

    private void ClassicMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!Ask(ClassicMenu.IsChecked == true ? "Switch File Explorer to the classic (full) right-click menu?" : "Switch back to the Windows 11 right-click menu?", "Right-click menu"))
        { ClassicMenu.IsChecked = !(ClassicMenu.IsChecked == true); return; }
        try
        {
            RightClickMenu.ClassicMenu = ClassicMenu.IsChecked == true;
            Status.Text = (ClassicMenu.IsChecked == true ? "Classic menu on." : "Windows 11 menu back.") + " Press Restart Explorer (or sign out and in) to see it.";
        }
        catch (Exception ex) { Status.Text = "Couldn't change it: " + ex.Message; }
        ShowShellMenu();
    }

    private async void RestartExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (!Ask("Restart File Explorer?\n\nThe taskbar and open Explorer windows disappear for a few seconds and come back. Open files in other apps are not affected.", "Restart Explorer")) return;
        Status.Text = "Restarting Explorer…";
        Status.Text = await RightClickMenu.RestartExplorerAsync();
    }

    private async Task LoadCtx()
    {
        Status.Text = "Reading the right-click menu…";
        _ctx = await Task.Run(RightClickMenu.Scan);
        ApplyCtxFilter();
        Status.Text = $"{_ctx.Count} entries · {_ctx.Count(c => !c.Enabled)} turned off.";
    }

    private void ApplyCtxFilter()
    {
        if (CtxList == null) return;
        var q = CtxSearch.Text.Trim();
        IEnumerable<CtxEntry> list = _ctx;
        list = CtxFilter.SelectedIndex switch
        {
            1 => list.Where(c => !c.IsWindows),
            2 => list.Where(c => c.IsWindows),
            3 => list.Where(c => !c.Enabled),
            _ => list,
        };
        if (q.Length > 0)
            list = list.Where(c => c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase)
                                   || c.Detail.Contains(q, StringComparison.OrdinalIgnoreCase));
        // grouped by who added the entries, so one app's entries can be switched together
        var view = new System.Windows.Data.ListCollectionView(list.OrderBy(c => c.IsWindows).ThenBy(c => Owner(c)).ThenBy(c => c.Name).ToList());
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(null, new CtxOwner()));
        CtxList.ItemsSource = view;
    }

    private static string Owner(CtxEntry c) => c.IsWindows ? "Windows" : c.Publisher.Length > 0 ? c.Publisher : "Unknown publisher";

    private sealed class CtxOwner : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type t, object p, System.Globalization.CultureInfo c) => value is CtxEntry e ? Owner(e) : "";
        public object ConvertBack(object value, Type t, object p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
    }

    private async Task CtxGroup(object sender, bool on)
    {
        if ((sender as FrameworkElement)?.Tag is not System.Windows.Data.CollectionViewGroup g) return;
        var items = g.Items.OfType<CtxEntry>().Where(c => c.CanToggle && c.Enabled != on).ToList();
        if (items.Count == 0) { Status.Text = on ? "Those are already on." : "Nothing in this group can be turned off."; return; }
        if (SkinDialog.Show(Window.GetWindow(this), $"Turn {(on ? "on" : "off")} {items.Count} right-click entr{(items.Count == 1 ? "y" : "ies")} from {g.Name}?\n\n• " +
                string.Join("\n• ", items.Take(15).Select(c => c.Title)) + (items.Count > 15 ? "\n…" : "") + "\n\nNothing is deleted – you can turn them back on here.",
                "Right-click menu", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await SetCtx(items, on, asked: true);
    }

    private async void CtxGroupOff_Click(object sender, RoutedEventArgs e) => await CtxGroup(sender, false);
    private async void CtxGroupOn_Click(object sender, RoutedEventArgs e) => await CtxGroup(sender, true);

    private void CtxFilter_Changed(object sender, RoutedEventArgs e) => ApplyCtxFilter();
    private async void CtxRefresh_Click(object sender, RoutedEventArgs e) => await LoadCtx();

    private async Task SetCtx(IEnumerable<CtxEntry> entries, bool on, bool asked = false)
    {
        var list = entries.Where(c => c.CanToggle && c.Enabled != on).ToList();
        if (list.Count == 0) { Status.Text = on ? "Those are already on." : "Pick entries that are on (basic Windows entries stay on)."; return; }
        if (!asked && !Ask($"Turn {(on ? "on" : "off")} {(list.Count == 1 ? "this right-click entry" : $"{list.Count} right-click entries")}?\n\n• " + string.Join("\n• ", list.Take(12).Select(c => c.Title)) + (list.Count > 12 ? "\n…" : ""), "Right-click menu")) { await LoadCtx(); return; }
        string last = "";
        foreach (var c in list) last = RightClickMenu.SetEnabled(c, on);
        await LoadCtx();
        Status.Text = list.Count == 1 ? last : $"{(on ? "Turned on" : "Turned off")} {list.Count} entries. New Explorer windows show the change (or press Restart Explorer).";
    }

    private async void CtxToggle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is CtxEntry c) await SetCtx(new[] { c }, !c.Enabled);
    }

    private async void CtxOff_Click(object sender, RoutedEventArgs e) => await SetCtx(CtxList.SelectedItems.OfType<CtxEntry>(), false);
    private async void CtxOn_Click(object sender, RoutedEventArgs e) => await SetCtx(CtxList.SelectedItems.OfType<CtxEntry>(), true);
}
