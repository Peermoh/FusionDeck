using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PCOptimizer.Services;

namespace PCOptimizer.Windows;

public partial class BackupWindow : Window
{
    private CancellationTokenSource? _cts;
    private TargetKind _adding;
    private bool _loading;

    public BackupWindow(string tab = "dest")
    {
        InitializeComponent();
        foreach (var n in new[] { 1, 2, 3, 5, 10, 20, 50 }) KeepBox.Items.Add(n);
        foreach (var p in S3Store.Presets) S3Preset.Items.Add(p.name);
        GId.Text = AppSettings.Current.Google.ClientId;
        GSecret.Password = AppSettings.Current.Google.ClientSecret;
        OId.Text = AppSettings.Current.OneDrive.ClientId;
        DId.Text = AppSettings.Current.Dropbox.ClientId;
        if (tab == "restore") TRestore.IsChecked = true;
        if (tab == "accounts") TAcc.IsChecked = true;
        VaultBackup.Finished += OnFinished;
        Closed += (_, _) => { VaultBackup.Finished -= OnFinished; _cts?.Cancel(); };
        Refresh();
    }

    private void OnFinished(BackupTarget t) => Dispatcher.BeginInvoke(Refresh);

    private void Tab_Changed(object sender, RoutedEventArgs e)
    {
        if (PDest == null) return;
        PDest.Visibility = TDest.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PRestore.Visibility = TRestore.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PAcc.Visibility = TAcc.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Refresh()
    {
        _loading = true;
        var sel = (Targets.SelectedItem as BackupTarget)?.Id;
        Targets.ItemsSource = null;
        Targets.ItemsSource = VaultBackup.Targets.ToList();
        Targets.SelectedItem = VaultBackup.Targets.FirstOrDefault(t => t.Id == sel) ?? VaultBackup.Targets.FirstOrDefault();
        SourceBox.ItemsSource = null;
        SourceBox.ItemsSource = VaultBackup.Targets.ToList();
        if (SourceBox.SelectedIndex < 0 && VaultBackup.Targets.Count > 0) SourceBox.SelectedIndex = 0;
        _loading = false;
        ShowTargetSettings();

        string Acc(OAuthAccount a, string who) => a.SignedIn ? $"✔ Signed in as {a.Email}{(a.Name.Length > 0 ? $" ({a.Name})" : "")}" : a.ClientId.Length > 0 ? "Not signed in" : $"Not set up – enter the {who} below first";
        GState.Text = Acc(AppSettings.Current.Google, "Client ID and secret");
        OState.Text = Acc(AppSettings.Current.OneDrive, "Client ID");
        DState.Text = Acc(AppSettings.Current.Dropbox, "App key");
        GOut.IsEnabled = AppSettings.Current.Google.SignedIn;
        OOut.IsEnabled = AppSettings.Current.OneDrive.SignedIn;
        DOut.IsEnabled = AppSettings.Current.Dropbox.SignedIn;
        if (!VaultBackup.IsRunning && _cts == null)
            Status.Text = VaultService.Exists ? VaultBackup.Health().text : "There's no vault on this PC yet – you can restore one from a backup on the Restore tab.";
    }

    private void ShowTargetSettings()
    {
        _loading = true;
        var t = Targets.SelectedItem as BackupTarget;
        KeepBox.IsEnabled = AutoBox.IsEnabled = t != null;
        if (t == null) { KeepBox.SelectedItem = 5; AutoBox.IsChecked = false; } // shown greyed until a destination is selected
        if (t != null) { KeepBox.SelectedItem = KeepBox.Items.Cast<int>().OrderBy(n => Math.Abs(n - t.Keep)).First(); AutoBox.IsChecked = t.Auto; }
        _loading = false;
    }

    private void Targets_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowTargetSettings();

    private void TargetSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || Targets.SelectedItem is not BackupTarget t) return;
        if (KeepBox.SelectedItem is int k) t.Keep = k;
        t.Auto = AutoBox.IsChecked == true;
        AppSettings.Current.Save();
        Refresh();
    }

    // ---------- busy ----------

    private async Task Run(Func<IProgress<string>, CancellationToken, Task> work)
    {
        if (_cts != null) { Status.Text = "Something is already running – wait for it to finish."; return; }
        _cts = new CancellationTokenSource();
        Busy.Visibility = Visibility.Visible;
        var p = new Progress<string>(m => Status.Text = m);
        try { await work(p, _cts.Token); }
        catch (OperationCanceledException) { Status.Text = "Stopped."; }
        catch (Exception ex) { Status.Text = "⚠ " + ex.Message; SkinDialog.Show(this, ex.Message, "Vault backups", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally
        {
            Busy.Visibility = Visibility.Hidden;
            _cts.Dispose(); _cts = null;
            var keep = Status.Text;
            Refresh();
            if (keep.Length > 0) Status.Text = keep;
        }
    }

    // ---------- destinations ----------

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AddBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Item(string text, Action a, bool enabled = true)
        {
            var mi = new MenuItem { Header = text, IsEnabled = enabled };
            mi.Click += (_, _) => a();
            menu.Items.Add(mi);
        }
        Item("USB drive or another disk…", AddFolder);
        foreach (var s in CloudFolders.Detect())
            Item($"{s.Service} folder on this PC  ({s.Path})", () => AddTarget(new BackupTarget { Kind = TargetKind.Synced, Name = s.Service, Path = s.Path }));
        Item("Network share / NAS (\\\\server\\share)…", () => ShowAdd(TargetKind.Share));
        menu.Items.Add(new Separator());
        Item("Google Drive" + (AppSettings.Current.Google.SignedIn ? $"  ({AppSettings.Current.Google.Email})" : "  – sign in first (opens Cloud accounts)"),
            () => { if (AppSettings.Current.Google.SignedIn) AddTarget(new BackupTarget { Kind = TargetKind.GoogleDrive, Name = "Google Drive", Path = AppSettings.Current.Google.Email }); else TAcc.IsChecked = true; });
        Item("OneDrive" + (AppSettings.Current.OneDrive.SignedIn ? $"  ({AppSettings.Current.OneDrive.Email})" : "  – sign in first (opens Cloud accounts)"),
            () => { if (AppSettings.Current.OneDrive.SignedIn) AddTarget(new BackupTarget { Kind = TargetKind.OneDrive, Name = "OneDrive", Path = AppSettings.Current.OneDrive.Email }); else TAcc.IsChecked = true; });
        Item("Dropbox" + (AppSettings.Current.Dropbox.SignedIn ? $"  ({AppSettings.Current.Dropbox.Email})" : "  – sign in first (opens Cloud accounts)"),
            () => { if (AppSettings.Current.Dropbox.SignedIn) AddTarget(new BackupTarget { Kind = TargetKind.Dropbox, Name = "Dropbox", Path = AppSettings.Current.Dropbox.Email }); else TAcc.IsChecked = true; });
        Item("WebDAV (Nextcloud, Koofr, Yandex, NAS …)…", () => ShowAdd(TargetKind.WebDav));
        Item("S3 storage (Backblaze B2, Cloudflare R2, Wasabi, Amazon S3 …)…", () => ShowAdd(TargetKind.S3));
        menu.IsOpen = true;
    }

    private void AddFolder()
    {
        var usb = DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady && d.DriveType == DriveType.Removable);
        var dlg = new OpenFolderDialog { Title = "Choose a drive or folder for backups (a USB drive or another disk)", InitialDirectory = usb?.Name ?? "" };
        if (dlg.ShowDialog(this) != true) return;
        var root = Path.GetPathRoot(dlg.FolderName) ?? "";
        if (VaultService.Exists && string.Equals(root, Path.GetPathRoot(VaultService.Location), StringComparison.OrdinalIgnoreCase) &&
            SkinDialog.Show(this, "This is the same drive as the vault. A backup there won't help if that drive fails or is wiped.\n\nUse it anyway?",
                "Vault backups", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        string label = root;
        try { var d = new DriveInfo(root); label = $"{(d.VolumeLabel.Length > 0 ? d.VolumeLabel : "Drive")} ({root.TrimEnd('\\')})"; } catch { }
        AddTarget(new BackupTarget { Kind = TargetKind.Folder, Name = label, Path = dlg.FolderName });
    }

    private async void AddTarget(BackupTarget t)
    {
        if (VaultBackup.Targets.Any(x => x.Kind == t.Kind && string.Equals(x.Path, t.Path, StringComparison.OrdinalIgnoreCase) && x.Bucket == t.Bucket))
        { Status.Text = "That destination is already in the list."; return; }
        await Run(async (p, ct) =>
        {
            p.Report($"Checking {t.Name}…");
            if (t.Kind == TargetKind.Share) VaultBackup.ConnectShare(t);
            var where = await VaultBackup.StoreFor(t).TestAsync(ct);
            VaultBackup.Targets.Add(t);
            AppSettings.Current.Save();
            AddPanel.Visibility = Visibility.Collapsed;
            p.Report($"✔ Added: {where}");
            if (VaultService.Exists &&
                SkinDialog.Show(this, $"Added {t.Name}.\n\nMake the first backup there now?", "Vault backups", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                var r = await VaultBackup.RunAsync(t, p, ct);
                p.Report("✔ Backed up and verified: " + r);
            }
        });
    }

    private void ShowAdd(TargetKind kind)
    {
        _adding = kind;
        AddPanel.Visibility = Visibility.Visible;
        FName.Text = FPath.Text = FRegion.Text = FBucket.Text = FUser.Text = ""; FSecret.Password = "";
        bool s3 = kind == TargetKind.S3, dav = kind == TargetKind.WebDav;
        S3Preset.Visibility = s3 ? Visibility.Visible : Visibility.Collapsed;
        LRegion.Visibility = FRegion.Visibility = LBucket.Visibility = FBucket.Visibility = s3 ? Visibility.Visible : Visibility.Collapsed;
        LPath.Text = s3 ? "Endpoint" : dav ? "WebDAV address" : "Share path";
        LUser.Text = s3 ? "Key ID" : "Username";
        LSecret.Text = s3 ? "Application key" : "Password";
        AddTitle.Text = s3 ? "Add S3 storage" : dav ? "Add WebDAV" : "Add network share";
        AddHelp.Text = s3
            ? "Create a bucket and an application key limited to that bucket in your provider's console, then fill these in. Backups go into \"PC Optimizer Backups/\" in the bucket."
            : dav
                ? "Examples – Nextcloud: https://your-server/remote.php/dav/files/USERNAME/   Koofr: https://app.koofr.net/dav/Koofr/   Yandex: https://webdav.yandex.com/   Use an app password if the service has them. Backups go into a \"PC Optimizer Backups\" folder there."
                : "For example \\\\NAS\\backup. Leave username and password empty if Windows can already open it. Backups go into a \"PC Optimizer Backups\" folder there.";
        if (s3) S3Preset.SelectedIndex = 0;
        FName.Text = s3 ? "" : dav ? "WebDAV" : "Network share";
    }

    private void S3Preset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (S3Preset.SelectedIndex < 0) return;
        var p = S3Store.Presets[S3Preset.SelectedIndex];
        FName.Text = p.name.Split(' ')[0] == "Other" ? "S3 storage" : p.name;
        FPath.Text = p.endpoint;
        FRegion.Text = p.regionHint == "auto" ? "auto" : "";
        FRegion.ToolTip = p.regionHint;
    }

    private void AddCancel_Click(object sender, RoutedEventArgs e) => AddPanel.Visibility = Visibility.Collapsed;

    private void AddSave_Click(object sender, RoutedEventArgs e)
    {
        var t = new BackupTarget { Kind = _adding, Name = FName.Text.Trim(), Path = FPath.Text.Trim(), User = FUser.Text.Trim(), Region = FRegion.Text.Trim(), Bucket = FBucket.Text.Trim() };
        if (FSecret.Password.Length > 0) t.Secret = FSecret.Password;
        if (t.Path.Length == 0 || t.Path.Contains('<')) { Status.Text = "Fill in the " + LPath.Text.ToLower() + " (replace the <…> part)."; return; }
        if (t.Kind == TargetKind.S3 && (t.Bucket.Length == 0 || t.User.Length == 0 || t.Secret.Length == 0)) { Status.Text = "Bucket, key ID and application key are needed."; return; }
        if (t.Kind == TargetKind.Share && !t.Path.StartsWith(@"\\")) { Status.Text = @"A network share starts with \\ (for example \\NAS\backup)."; return; }
        if (t.Name.Length == 0) t.Name = t.KindName;
        AddTarget(t);
    }

    private async void RunOne_Click(object sender, RoutedEventArgs e)
    {
        if (Targets.SelectedItem is not BackupTarget t) { Status.Text = "Add or select a destination first."; return; }
        await Run(async (p, ct) => { var r = await VaultBackup.RunAsync(t, p, ct); p.Report("✔ Backed up and verified: " + r); });
    }

    private async void RunAll_Click(object sender, RoutedEventArgs e)
    {
        if (VaultBackup.Targets.Count == 0) { Status.Text = "Add a destination first."; return; }
        await Run(async (p, ct) =>
        {
            var failed = new List<string>();
            foreach (var t in VaultBackup.Targets.ToList())
            {
                if (!VaultBackup.Available(t)) { failed.Add($"{t.Name}: not connected"); continue; }
                try { await VaultBackup.RunAsync(t, p, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { failed.Add($"{t.Name}: {ex.Message}"); }
            }
            p.Report(failed.Count == 0 ? "✔ Backed up to every destination." : "⚠ " + string.Join("  ·  ", failed));
        });
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Targets.SelectedItem is not BackupTarget t) return;
        if (SkinDialog.Show(this, $"Stop backing up to {t.Name}?\n\nBackups already there are left as they are.", "Vault backups",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        VaultBackup.Targets.Remove(t);
        AppSettings.Current.Save();
        Refresh();
    }

    // ---------- restore ----------

    private async void ListBackups_Click(object sender, RoutedEventArgs e)
    {
        if (SourceBox.SelectedItem is not BackupTarget t) { Status.Text = "Add a destination first (Where backups go), or use \"Restore from a file…\"."; return; }
        await Run(async (p, ct) =>
        {
            p.Report($"Reading backups in {t.Name}…");
            var list = await VaultBackup.ListBackupsAsync(t, ct);
            Backups.ItemsSource = list;
            p.Report(list.Count == 0 ? "No backups there yet." : $"{list.Count} backup(s) – newest first.");
        });
    }

    private bool ConfirmRestore(string what)
    {
        var msg = VaultService.Exists
            ? $"Restore {what}?\n\nFiles missing from your vault are put back; nothing in it is overwritten. The vault is locked while this runs."
            : $"Restore {what}?\n\nThere's no vault on this PC, so this backup becomes your vault (in {Path.GetDirectoryName(VaultService.SuggestedPath())}).";
        return SkinDialog.Show(this, msg, "Restore", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    private async void RestoreSel_Click(object sender, RoutedEventArgs e)
    {
        if (SourceBox.SelectedItem is not BackupTarget t || Backups.SelectedItem is not RemoteFile f) { Status.Text = "Show the backups and select one first."; return; }
        if (!ConfirmRestore(f.Name)) return;
        await Run(async (p, ct) =>
        {
            var r = await VaultBackup.RestoreFromAsync(t, f, p, ct);
            p.Report("✔ " + r.Message);
            SkinDialog.Show(this, r.Message, "Restore");
        });
    }

    private async void RestoreFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Choose a vault backup", Filter = "Vault backup (*.pcv)|*.pcv|All files|*.*" };
        if (dlg.ShowDialog(this) != true || !ConfirmRestore(Path.GetFileName(dlg.FileName))) return;
        await Run(async (p, ct) =>
        {
            var r = await Task.Run(() => VaultBackup.RestoreFromFile(dlg.FileName, p), ct);
            p.Report("✔ " + r.Message);
            SkinDialog.Show(this, r.Message, "Restore");
        });
    }

    private async void DeleteSel_Click(object sender, RoutedEventArgs e)
    {
        if (SourceBox.SelectedItem is not BackupTarget t || Backups.SelectedItem is not RemoteFile f) { Status.Text = "Select a backup first."; return; }
        if (Backups.Items.Count <= 1 && SkinDialog.Show(this, "This is the only backup there. Delete it anyway?", "Delete backup",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (SkinDialog.Show(this, $"Delete the backup {f.Name} ({f.Info}) from {t.Name}?", "Delete backup",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        await Run(async (p, ct) =>
        {
            await VaultBackup.StoreFor(t).DeleteAsync(f, ct);
            Backups.ItemsSource = await VaultBackup.ListBackupsAsync(t, ct);
            p.Report("Deleted " + f.Name);
        });
    }

    // ---------- accounts ----------

    private async void GoogleIn_Click(object sender, RoutedEventArgs e)
    {
        var a = AppSettings.Current.Google;
        a.ClientId = GId.Text.Trim();
        if (GSecret.Password.Length > 0) a.ClientSecret = GSecret.Password.Trim();
        AppSettings.Current.Save();
        await Run(async (p, ct) =>
        {
            p.Report("Your browser is open – sign in there and allow access (5 minutes max)…");
            await GoogleAccount.SignInAsync(ct);
            p.Report($"✔ Signed in to Google as {a.Email}.");
            Activate();
        });
    }

    private void GoogleOut_Click(object sender, RoutedEventArgs e)
    {
        GoogleAccount.SignOut();
        foreach (var t in VaultBackup.Targets.Where(t => t.Kind == TargetKind.GoogleDrive)) t.Auto = false;
        AppSettings.Current.Save();
        Refresh();
    }

    private async void OneDriveIn_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.OneDrive.ClientId = OId.Text.Trim();
        AppSettings.Current.Save();
        await Run(async (p, ct) =>
        {
            p.Report("Your browser is open – sign in there and allow access (5 minutes max)…");
            await OneDriveStore.SignInAsync(ct);
            p.Report($"✔ Signed in to OneDrive as {AppSettings.Current.OneDrive.Email}.");
            Activate();
        });
    }

    private void OneDriveOut_Click(object sender, RoutedEventArgs e)
    {
        OneDriveStore.SignOut();
        foreach (var t in VaultBackup.Targets.Where(t => t.Kind == TargetKind.OneDrive)) t.Auto = false;
        AppSettings.Current.Save();
        Refresh();
    }

    private async void DropboxIn_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.Dropbox.ClientId = DId.Text.Trim();
        AppSettings.Current.Save();
        try { DropboxStore.StartSignIn(); }
        catch (Exception ex) { Status.Text = "⚠ " + ex.Message; return; }
        var code = InputDialog.Ask(this, "Dropbox", "Sign in on the Dropbox page that just opened, click Allow, then paste the code Dropbox shows here:", InputDialog.Kind.Text);
        if (code == null) return;
        await Run(async (p, ct) =>
        {
            await DropboxStore.FinishSignInAsync(code, ct);
            p.Report($"✔ Signed in to Dropbox as {AppSettings.Current.Dropbox.Email}.");
        });
    }

    private void DropboxOut_Click(object sender, RoutedEventArgs e)
    {
        DropboxStore.SignOut();
        foreach (var t in VaultBackup.Targets.Where(t => t.Kind == TargetKind.Dropbox)) t.Auto = false;
        AppSettings.Current.Save();
        Refresh();
    }

    private void GoogleConsole_Click(object sender, RoutedEventArgs e) => OAuth.OpenBrowser("https://console.cloud.google.com/auth/clients");
    private void AzurePortal_Click(object sender, RoutedEventArgs e) => OAuth.OpenBrowser("https://portal.azure.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade");
    private void DropboxConsole_Click(object sender, RoutedEventArgs e) => OAuth.OpenBrowser("https://www.dropbox.com/developers/apps");
}
