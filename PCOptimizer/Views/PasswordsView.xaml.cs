using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PCOptimizer.Services;
using PCOptimizer.Windows;

namespace PCOptimizer.Views;

public partial class PasswordsView : UserControl
{
    private Login? _editing;
    private bool _syncing;
    private static readonly DispatcherTimer ClipTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private static string? _clipValue;

    public PasswordsView()
    {
        InitializeComponent();
        foreach (var n in new[] { 12, 16, 20, 24, 32, 40, 64 }) GenLength.Items.Add(n);
        GenLength.SelectedItem = 20;
        foreach (var m in new[] { 1, 5, 10, 15, 30, 60, 0 }) IdleBox.Items.Add(new ComboBoxItem { Content = m == 0 ? "never" : $"{m} minute{(m == 1 ? "" : "s")}", Tag = m });
        IdleBox.SelectedItem = IdleBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == PasswordStore.IdleMinutes) ?? IdleBox.Items[2];
        PasswordStore.Changed += OnChanged;
        Unloaded += (_, _) => PasswordStore.Changed -= OnChanged;
        Loaded += (_, _) => { PasswordStore.Changed -= OnChanged; PasswordStore.Changed += OnChanged; BrowserBridge.Seen -= OnSeen; BrowserBridge.Seen += OnSeen; Refresh(); };
        Unloaded += (_, _) => BrowserBridge.Seen -= OnSeen;
        ClipTimer.Tick += (_, _) =>
        {
            ClipTimer.Stop();
            try { if (_clipValue != null && Clipboard.ContainsText() && Clipboard.GetText() == _clipValue) Clipboard.Clear(); } catch { }
            _clipValue = null;
        };
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Refresh);
    private void OnSeen() => Dispatcher.BeginInvoke(() => { if (VaultService.IsUnlocked) ShowExtState(); });

    public void Refresh()
    {
        bool open = VaultService.IsUnlocked;
        LockedPanel.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        OpenPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (!open)
        {
            bool exists = VaultService.Exists;
            LockedTitle.Text = exists ? "Passwords are locked" : "No vault yet";
            LockedText.Text = exists
                ? "Unlock with your vault password. The vault locks itself again after the idle time you choose here, or when you press Lock."
                : "Your passwords are kept inside the vault, so it needs a vault first (Vault page → Create vault). Then come back here.";
            UnlockBtn.Visibility = exists ? Visibility.Visible : Visibility.Collapsed;
            GoVaultBtn.Visibility = exists ? Visibility.Collapsed : Visibility.Visible;
            return;
        }
        ShowList();
        if (VaultService.NeedsUpgrade)
            Status.Text = "⚠ Open the Vault page once: your vault is still in the old single-file format, which can't store passwords yet (it upgrades itself there).";
    }

    private const string AllFolders = "All folders", Unfiled = "No folder";

    /// <summary>Refreshes the folder lists (filter + editor) from the logins, keeping the current choices.</summary>
    private void FillFolders()
    {
        var folders = PasswordStore.Folders();
        var keep = FolderFilter.SelectedItem as string ?? AllFolders;
        _syncing = true;
        FolderFilter.ItemsSource = new[] { AllFolders, Unfiled }.Concat(folders).ToList();
        FolderFilter.SelectedItem = keep == AllFolders || keep == Unfiled || folders.Contains(keep) ? keep : AllFolders;
        var typed = FolderBox.Text;
        FolderBox.ItemsSource = folders;
        FolderBox.Text = typed;
        _syncing = false;
    }

    private void FolderFilter_Changed(object s, SelectionChangedEventArgs e) { if (!_syncing && VaultService.IsUnlocked) ShowList(); }

    private void History_Click(object s, RoutedEventArgs e)
    {
        if (_editing == null) return;
        var l = PasswordStore.All().FirstOrDefault(x => x.Id == _editing.Id);
        HistoryMenu.Items.Clear();
        if (l == null || l.History.Count == 0)
            HistoryMenu.Items.Add(new MenuItem { Header = "No earlier passwords – they're kept here when you change one", IsEnabled = false });
        else
            for (int i = 0; i < l.History.Count; i++)
            {
                var h = l.History[i]; int idx = i;
                var item = new MenuItem { Header = $"{Mask(h.Password)}   ·   replaced {h.Replaced:g}" };
                var copy = new MenuItem { Header = "Copy" };
                copy.Click += (_, _) => { CopySecret(h.Password); Status.Text = "Earlier password copied – cleared in 30 seconds."; };
                var back = new MenuItem { Header = "Put this one back" };
                back.Click += (_, _) =>
                {
                    if (SkinDialog.Show(Window.GetWindow(this), $"Make this earlier password ({h.Replaced:g}) the current one again?\nThe current one is kept in the list.",
                            "Passwords", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                    PasswordStore.RestorePrevious(l.Id, idx);
                    _editing = PasswordStore.All().FirstOrDefault(x => x.Id == l.Id);
                    Edit(_editing);
                    EditNote.Text = "Earlier password put back.";
                };
                item.Items.Add(copy); item.Items.Add(back);
                HistoryMenu.Items.Add(item);
            }
        HistoryMenu.PlacementTarget = HistoryBtn;
        HistoryMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        HistoryMenu.IsOpen = true;
    }

    private static string Mask(string pw) => pw.Length <= 2 ? new string('•', pw.Length) : pw[0] + new string('•', Math.Min(10, pw.Length - 2)) + pw[^1];

    private void ShowExtState() => ExtState.Text = BrowserBridge.Summary();

    private void ShowList()
    {
        ShowExtState();
        var q = SearchBox.Text.Trim();
        var all = PasswordStore.All();
        FillFolders();
        var folder = FolderFilter.SelectedItem as string;
        var shown = all.Where(l => folder is null or AllFolders || (folder == Unfiled ? l.Folder.Length == 0 : l.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)))
                       .Where(l => q.Length == 0 || l.Folder.Contains(q, StringComparison.OrdinalIgnoreCase) || l.Display.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                   l.Url.Contains(q, StringComparison.OrdinalIgnoreCase) || l.Username.Contains(q, StringComparison.OrdinalIgnoreCase))
                       .OrderBy(l => l.Display, StringComparer.OrdinalIgnoreCase).ToList();
        var keep = _editing?.Id;
        List.ItemsSource = shown;
        if (keep != null) List.SelectedItem = shown.FirstOrDefault(l => l.Id == keep);
        Status.Text = all.Count == 0 ? "No logins yet – Add login, or import them from your browser."
            : $"{all.Count} login(s){(q.Length > 0 ? $", {shown.Count} shown" : "")}. Double-click copies the password.";
        if (_editing == null) Edit(null);
    }

    // ---------- unlock / lock ----------

    private void Unlock_Click(object s, RoutedEventArgs e)
    {
        var pw = InputDialog.Ask(Window.GetWindow(this), "Unlock passwords", "Vault password:");
        if (pw == null) return;
        if (!VaultService.Unlock(pw)) { SkinDialog.Show(Window.GetWindow(this), "Wrong password.", "Passwords"); return; }
        PasswordStore.Activity();
        Refresh();
    }

    private void Lock_Click(object s, RoutedEventArgs e) { _editing = null; VaultService.Lock(); Refresh(); }
    private void GoVault_Click(object s, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.Navigate("vault");
    private void Extension_Click(object s, RoutedEventArgs e) { new BrowserExtensionWindow { Owner = Window.GetWindow(this) }.ShowDialog(); if (VaultService.IsUnlocked) ShowExtState(); }

    // ---------- list ----------

    private void Search_Changed(object s, TextChangedEventArgs e) { if (VaultService.IsUnlocked) ShowList(); }

    // ---------- folders ----------

    private void FoldersMenu_Click(object s, RoutedEventArgs e)
    {
        FoldersMenu.Items.Clear();
        var current = FolderFilter.SelectedItem as string;
        bool inFolder = current != null && current != AllFolders && current != Unfiled;
        var picked = List.SelectedItems.OfType<Login>().ToList();
        var folders = PasswordStore.Folders();

        MenuItem Item(string header, Action act, bool enabled = true)
        {
            var m = new MenuItem { Header = header, IsEnabled = enabled };
            m.Click += (_, _) => act();
            return m;
        }

        FoldersMenu.Items.Add(Item("New folder…", () =>
        {
            var name = InputDialog.Ask(Window.GetWindow(this), "New folder", "Folder name (e.g. Work, Banking, Games):", InputDialog.Kind.Text);
            if (string.IsNullOrWhiteSpace(name)) return;
            if (picked.Count > 0 && SkinDialog.Show($"Move the {picked.Count} selected login(s) into \"{name.Trim()}\" too?", "New folder", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                PasswordStore.MoveTo(picked.Select(l => l.Id), name);
            else PasswordStore.CreateFolder(name);
            FolderFilter.SelectedItem = name.Trim();
            ShowList();
        }));

        var move = new MenuItem { Header = picked.Count == 0 ? "Move selected to (select logins first – Ctrl/Shift-click for several)" : $"Move {picked.Count} selected to", IsEnabled = picked.Count > 0 };
        foreach (var f in folders) move.Items.Add(Item(f, () => { PasswordStore.MoveTo(picked.Select(l => l.Id), f); ShowList(); }));
        if (folders.Count > 0) move.Items.Add(new Separator());
        move.Items.Add(Item("No folder", () => { PasswordStore.MoveTo(picked.Select(l => l.Id), ""); ShowList(); }));
        FoldersMenu.Items.Add(move);

        FoldersMenu.Items.Add(new Separator());
        FoldersMenu.Items.Add(Item(inFolder ? $"Rename \"{current}\"…" : "Rename folder… (pick one in the folder list first)", () =>
        {
            var name = InputDialog.Ask(Window.GetWindow(this), "Rename folder", $"New name for \"{current}\":", InputDialog.Kind.Text);
            if (string.IsNullOrWhiteSpace(name)) return;
            PasswordStore.RenameFolder(current!, name);
            FolderFilter.SelectedItem = name.Trim();
            ShowList();
        }, inFolder));
        FoldersMenu.Items.Add(Item(inFolder ? $"Remove \"{current}\" (logins are kept)…" : "Remove folder… (pick one in the folder list first)", () =>
        {
            if (SkinDialog.Show($"Remove the folder \"{current}\"? Its logins are kept and moved to \"No folder\".", "Remove folder", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            PasswordStore.DeleteFolder(current!);
            FolderFilter.SelectedItem = AllFolders;
            ShowList();
        }, inFolder));
        FoldersMenu.Items.Add(new Separator());
        FoldersMenu.Items.Add(Item("Auto-organize logins without a folder…", AutoOrganize));

        FoldersMenu.PlacementTarget = FoldersBtn;
        FoldersMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        FoldersMenu.IsOpen = true;
    }

    private void AutoOrganize()
    {
        var plan = PasswordStore.All().Where(l => l.Folder.Length == 0)
            .Select(l => (Login: l, Folder: PasswordStore.Suggest(l))).Where(x => x.Folder != null).ToList();
        if (plan.Count == 0) { SkinDialog.Show("Nothing to sort: every login already has a folder, or none of the websites matched a known type.", "Auto-organize"); return; }
        var preview = string.Join("\n", plan.GroupBy(x => x.Folder!).OrderBy(g => g.Key)
            .Select(g => $"📁 {g.Key} ({g.Count()}): " + string.Join(", ", g.Take(6).Select(x => x.Login.Display)) + (g.Count() > 6 ? ", …" : "")));
        var left = PasswordStore.All().Count(l => l.Folder.Length == 0) - plan.Count;
        if (SkinDialog.Show($"These logins will be moved:\n\n{preview}\n\n{(left > 0 ? $"{left} login(s) didn't match anything and stay in \"No folder\". " : "")}Logins already in a folder aren't touched. You can move or rename anything later.\n\nGo ahead?",
                "Auto-organize – preview", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        foreach (var g in plan.GroupBy(x => x.Folder!)) PasswordStore.MoveTo(g.Select(x => x.Login.Id), g.Key);
        ShowList();
        Status.Text = $"Sorted {plan.Count} login(s) into {plan.Select(x => x.Folder).Distinct().Count()} folder(s).";
    }

    private void List_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is Login l) Edit(l);
    }

    private void Edit(Login? l)
    {
        _editing = l;
        EditTitle.Text = l == null ? "New login" : l.Display;
        NameBox.Text = l?.Name ?? "";
        FolderBox.Text = l?.Folder ?? (FolderFilter.SelectedItem is string f && f != AllFolders && f != Unfiled ? f : "");
        HistoryBtn.Content = l is { History.Count: > 0 } ? $"Previous passwords ({l.History.Count})" : "Previous passwords";
        HistoryBtn.IsEnabled = l != null;
        UrlBox.Text = l?.Url ?? "";
        UserBox.Text = l?.Username ?? "";
        SetPw(l?.Password ?? "");
        NotesBox.Text = l?.Notes ?? "";
        DeleteBtn.IsEnabled = l != null;
        EditNote.Text = l == null ? "" : $"Added {l.Created:g} · changed {l.Modified:g}" + (l.LastUsed is { } u ? $" · last filled {u:g}" : "");
    }

    private void Add_Click(object s, RoutedEventArgs e) { List.SelectedItem = null; Edit(null); NameBox.Focus(); }

    private void Save_Click(object s, RoutedEventArgs e)
    {
        var pw = CurrentPw();
        if (UrlBox.Text.Trim().Length == 0 && NameBox.Text.Trim().Length == 0) { EditNote.Text = "Give it a name or a website."; return; }
        if (pw.Length == 0) { EditNote.Text = "Enter or generate a password."; return; }
        var l = _editing == null ? new Login() : new Login { Id = _editing.Id, Created = _editing.Created, LastUsed = _editing.LastUsed };
        l.Folder = FolderBox.Text.Trim();
        l.Name = NameBox.Text.Trim(); l.Url = UrlBox.Text.Trim(); l.Username = UserBox.Text.Trim(); l.Password = pw; l.Notes = NotesBox.Text;
        try { PasswordStore.Upsert(l); _editing = l; EditNote.Text = "✅ Saved (encrypted in the vault)."; ShowList(); }
        catch (Exception ex) { EditNote.Text = "Couldn't save: " + ex.Message; }
    }

    private void Delete_Click(object s, RoutedEventArgs e)
    {
        if (_editing == null) return;
        if (SkinDialog.Show(Window.GetWindow(this), $"Delete the login for {_editing.Display}?", "Passwords", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try { PasswordStore.Delete(_editing.Id); _editing = null; ShowList(); }
        catch (Exception ex) { EditNote.Text = "Couldn't delete: " + ex.Message; }
    }

    // ---------- password box ----------

    private bool _showPw;
    private string CurrentPw() => _showPw ? PwText.Text : PwBox.Password;

    private void SetPw(string pw)
    {
        _syncing = true;
        PwBox.Password = pw; PwText.Text = pw;
        _syncing = false;
        ShowStrength(pw);
    }

    private void ShowPw_Click(object s, RoutedEventArgs e)
    {
        var current = CurrentPw();
        _showPw = !_showPw;
        bool show = _showPw;
        SetPw(current);
        ShowPw.Content = show ? "\uED1A" : "\uE7B3"; // eye crossed out / eye
        ShowPw.ToolTip = show ? "Hide password" : "Show password";
        PwText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PwBox.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Pw_Changed(object s, RoutedEventArgs e) { if (!_syncing) ShowStrength(PwBox.Password); }
    private void PwText_Changed(object s, TextChangedEventArgs e) { if (!_syncing) ShowStrength(PwText.Text); }

    private void ShowStrength(string pw)
    {
        var (score, text) = PasswordStore.Strength(pw);
        StrengthBar.Value = pw.Length == 0 ? 0 : score + 0.3;
        StrengthText.Text = text;
        StrengthText.Foreground = (System.Windows.Media.Brush)FindResource(score <= 1 ? "BadBrush" : score == 2 ? "WarnBrush" : "GoodBrush");
    }

    private void Generate_Click(object s, RoutedEventArgs e)
    {
        SetPw(PasswordStore.Generate(GenLength.SelectedItem is int n ? n : 20, GenSymbols.IsChecked == true));
        EditNote.Text = "New password generated – press Save to keep it.";
    }

    // ---------- copy / open ----------

    private void CopyPassword_Click(object s, RoutedEventArgs e)
    {
        var pw = CurrentPw();
        if (pw.Length == 0) return;
        CopySecret(pw);
        Status.Text = "Password copied – it's cleared from the clipboard in 30 seconds.";
        if (_editing != null) PasswordStore.MarkUsed(_editing.Id);
    }

    private void CopyUser_Click(object s, RoutedEventArgs e)
    {
        if (UserBox.Text.Length == 0) return;
        try { Clipboard.SetText(UserBox.Text); Status.Text = "Username copied."; } catch { }
    }

    public static void CopySecret(string text)
    {
        try
        {
            // not kept in Windows' clipboard history (Win+V) or synced to other devices
            var data = new DataObject();
            data.SetText(text);
            data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[] { 1, 0, 0, 0 }));
            data.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[] { 0, 0, 0, 0 }));
            data.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[] { 0, 0, 0, 0 }));
            Clipboard.SetDataObject(data, true);
            _clipValue = text;
            ClipTimer.Stop(); ClipTimer.Start();
        }
        catch { }
    }

    private void Open_Click(object s, RoutedEventArgs e)
    {
        var u = UrlBox.Text.Trim();
        if (u.Length == 0) return;
        if (!u.Contains("://")) u = "https://" + u;
        if (Uri.TryCreate(u, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http")) VpnService.Shell(uri.ToString());
    }

    // ---------- import / leaks / settings ----------

    // ---------- import from a browser ----------
    // Browsers keep saved passwords locked to themselves; the supported way out is the browser's own
    // "Export passwords", which asks for your Windows PIN/password first. PC Optimizer opens that page,
    // waits for the file to land in Downloads, imports it and offers to delete it (it's plain text).

    private static readonly Dictionary<string, (string Name, string Exe, string Page, string Steps)> Exporters = new()
    {
        ["chrome"] = ("Chrome", "chrome.exe", "chrome://password-manager/settings",
            "Press \"Download file\" next to Export passwords, confirm with your Windows PIN or password, and save it in Downloads."),
        ["edge"] = ("Edge", "msedge.exe", "edge://settings/passwords",
            "Press ⋯ (More actions) next to Saved passwords → Export passwords, confirm with your Windows PIN or password, and save it in Downloads."),
        ["brave"] = ("Brave", "brave.exe", "brave://password-manager/settings",
            "Press \"Download file\" next to Export passwords, confirm with your Windows PIN or password, and save it in Downloads."),
        ["firefox"] = ("Firefox", "firefox.exe", "about:logins",
            "Press ⋯ (top right) → Export passwords…, confirm with your Windows PIN or password, and save it in Downloads."),
    };

    private FileSystemWatcher? _watch;
    private DispatcherTimer? _watchEnd;

    private void ImportMenu_Click(object s, RoutedEventArgs e)
    {
        if (ImportBtn.ContextMenu is { } m) { m.PlacementTarget = ImportBtn; m.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; m.IsOpen = true; }
    }

    private static string DownloadsDir()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            if (k?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") is string d && Directory.Exists(Environment.ExpandEnvironmentVariables(d)))
                return Environment.ExpandEnvironmentVariables(d);
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    private static string? BrowserExe(string exe)
    {
        foreach (var root in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            try
            {
                using var k = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
                if (k?.GetValue(null) is string p && File.Exists(p.Trim('"'))) return p.Trim('"');
            }
            catch { }
        return null;
    }

    private void ImportFrom_Click(object s, RoutedEventArgs e)
    {
        if (s is not MenuItem { Tag: string key } || !Exporters.TryGetValue(key, out var b)) return;
        var downloads = DownloadsDir();
        StartWatching(downloads, b.Name);
        new OpenPageDialog($"Import from {b.Name}",
            $"{b.Name} keeps its saved passwords locked to itself; its own Export button is the safe way to get them out. PC Optimizer then imports the file and offers to delete it.",
            b.Name, BrowserExe(b.Exe), b.Page,
            b.Steps + "\n\nPC Optimizer will notice the file and ask to import it – nothing else to do here.",
            $"Watching {downloads} for the next 5 minutes. Saved it somewhere else? Use Import from browser… → Choose a CSV file.")
        { Owner = Window.GetWindow(this) }.Show();
    }

    private void StartWatching(string dir, string browser)
    {
        StopWatching();
        if (!Directory.Exists(dir)) return;
        var since = DateTime.Now;
        _watch = new FileSystemWatcher(dir, "*.csv") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite, EnableRaisingEvents = true };
        void Seen(object? _, FileSystemEventArgs ev) => Dispatcher.BeginInvoke(async () =>
        {
            if (_watch == null) return;
            await Task.Delay(1500); // let the browser finish writing
            if (_watch == null || !File.Exists(ev.FullPath) || File.GetLastWriteTime(ev.FullPath) < since) return;
            string head;
            try { using var r = new StreamReader(ev.FullPath); head = (r.ReadLine() ?? "").ToLowerInvariant(); } catch { return; }
            if (!head.Contains("password")) return; // some other CSV
            StopWatching();
            ImportFile(ev.FullPath, $"Found the passwords {browser} exported:\n{ev.FullPath}\n\nImport them into your vault now?");
        });
        _watch.Created += Seen;
        _watch.Renamed += (o, ev) => Seen(o, ev);
        _watch.Changed += Seen;
        _watchEnd = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        _watchEnd.Tick += (_, _) => StopWatching();
        _watchEnd.Start();
        Status.Text = $"Waiting for {browser}'s export in {dir}…";
        Unloaded -= OnUnloadStopWatching; Unloaded += OnUnloadStopWatching;
    }

    private void OnUnloadStopWatching(object s, RoutedEventArgs e) => StopWatching();

    private void StopWatching()
    {
        _watchEnd?.Stop(); _watchEnd = null;
        if (_watch != null) { _watch.EnableRaisingEvents = false; _watch.Dispose(); _watch = null; }
    }

    private void Import_Click(object s, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Password export (*.csv)|*.csv", Title = "Choose the passwords CSV your browser exported", InitialDirectory = DownloadsDir() };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        ImportFile(dlg.FileName, null);
    }

    private void ImportFile(string file, string? ask)
    {
        if (!VaultService.IsUnlocked) { SkinDialog.Show(Window.GetWindow(this), "Unlock your passwords first, then import again.\n" + file, "Passwords"); return; }
        if (ask != null && SkinDialog.Show(Window.GetWindow(this), ask, "Passwords", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            int n = PasswordStore.ImportCsv(File.ReadAllText(file));
            ShowList();
            if (SkinDialog.Show(Window.GetWindow(this),
                    $"Imported {n} new login(s) (ones already in the vault are skipped).\n\n" +
                    $"The CSV file has all your passwords in plain text. Delete it now?\n{file}\n\n" +
                    "Tip: once you use the extension, you can turn off \"Offer to save passwords\" in the browser so they're kept only in the vault.",
                    "Passwords", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                try { File.Delete(file); Status.Text = $"Imported {n} login(s) and deleted the CSV file."; }
                catch (Exception ex) { Status.Text = $"Imported {n} login(s), but the CSV couldn't be deleted: {ex.Message}"; }
            }
            else Status.Text = $"Imported {n} login(s). Remember to delete {Path.GetFileName(file)} – it isn't encrypted.";
        }
        catch (Exception ex) { Status.Text = "Import failed: " + ex.Message; }
    }

    private async void Leaks_Click(object s, RoutedEventArgs e)
    {
        var all = PasswordStore.All();
        if (all.Count == 0) return;
        LeakBtn.IsEnabled = false;
        var leaked = new List<string>();
        var weak = all.Where(l => PasswordStore.Strength(l.Password).score <= 1).Select(l => l.Display).ToList();
        var reused = all.GroupBy(l => l.Password).Where(g => g.Count() > 1).SelectMany(g => g.Select(l => l.Display)).ToList();
        try
        {
            int i = 0;
            foreach (var g in all.GroupBy(l => l.Password))
            {
                Status.Text = $"Checking {++i} of {all.Select(l => l.Password).Distinct().Count()}…";
                int n = await PasswordStore.TimesLeakedAsync(g.Key);
                if (n > 0) leaked.AddRange(g.Select(l => $"{l.Display} (seen {n:N0} times)"));
            }
            Status.Text = leaked.Count == 0 ? $"✅ None of your passwords is in a known leak. {(weak.Count + reused.Count > 0 ? "Some are weak or reused – see the list below." : "")}" : $"⚠ {leaked.Count} login(s) use a leaked password – change them.";
            if (leaked.Count + weak.Count + reused.Count > 0)
                SkinDialog.Show(Window.GetWindow(this),
                    (leaked.Count > 0 ? "Leaked (change these first – attackers try them):\n• " + string.Join("\n• ", leaked) + "\n\n" : "") +
                    (reused.Count > 0 ? "Used on more than one site:\n• " + string.Join("\n• ", reused.Distinct()) + "\n\n" : "") +
                    (weak.Count > 0 ? "Weak:\n• " + string.Join("\n• ", weak) : ""),
                    "Password check", MessageBoxButton.OK, leaked.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex) { Status.Text = "Leak check failed: " + ex.Message; }
        finally { LeakBtn.IsEnabled = true; }
    }

    private void Idle_Changed(object s, SelectionChangedEventArgs e)
    {
        if (IdleBox.SelectedItem is not ComboBoxItem { Tag: int m }) return;
        AppSettings.Current.PasswordIdleMinutes = m;
        AppSettings.Current.Save();
        if (VaultService.IsUnlocked) PasswordStore.Activity();
    }
}
