using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using PCOptimizer.Services;
using PCOptimizer.Windows;

namespace PCOptimizer.Views;

public partial class VaultView : UserControl
{
    private readonly DispatcherTimer _autoLock = new() { Interval = TimeSpan.FromMinutes(10) };

    public VaultView()
    {
        InitializeComponent();
        _autoLock.Tick += (_, _) => { VaultService.Lock(); _autoLock.Stop(); Refresh(); ActivityLog.Add("Vault", "Auto-locked after 10 minutes"); };
        IsVisibleChanged += (_, _) => { if (!IsVisible && VaultService.IsUnlocked) { VaultService.Lock(); Refresh(); } }; // leaving the page locks
    }

    private Window? Owner => Window.GetWindow(this);
    private string _newLocation = "";

    public void Refresh()
    {
        SetupPanel.Visibility = !VaultService.Exists ? Visibility.Visible : Visibility.Collapsed;
        LockedPanel.Visibility = VaultService.Exists && !VaultService.IsUnlocked ? Visibility.Visible : Visibility.Collapsed;
        OpenPanel.Visibility = VaultService.IsUnlocked ? Visibility.Visible : Visibility.Collapsed;
        if (!VaultService.Exists)
        {
            if (_newLocation.Length == 0) _newLocation = VaultService.SuggestedPath();
            LocationBox.Text = _newLocation;
            LocationHint.Text = VaultService.IsOnSystemDrive(_newLocation)
                ? "⚠ This is on the Windows drive (C:). A fresh Windows install would erase it – pick another drive if you have one, and keep a USB backup."
                : "✔ Not on the Windows drive, so it survives a fresh Windows install. Still keep a USB backup in case the disk fails.";
        }
        LockedWhere.Text = (VaultService.IsFolderVault ? "Vault folder: " : "Vault file: ") + VaultService.Location;
        var health = VaultBackup.Health();
        LockedNote.Text = VaultService.KeyMissing
            ? "⚠ The vault's key file (vault.key) is missing. Unlocking puts it back from this PC's copy if there is one; otherwise restore it from a backup (Backups… → Restore)."
            : (health.ok ? "" : "⚠ ") + health.text;
        EmailHint.Text = EmailService.IsConfigured
            ? $"Registered email: {AppSettings.Current.RegisteredEmail}"
            : "No registered email yet – set it up in Settings first if you want email recovery.";
        if (VaultService.IsUnlocked)
        {
            List.ItemsSource = null;
            var items = VaultService.ItemsWithState();
            List.ItemsSource = items.OrderByDescending(e => e.IsOpen).ThenByDescending(e => e.AddedAt).ToList();
            int open = items.Count(i => i.IsOpen);
            Status.Text = $"{items.Count} item(s){(open > 0 ? $", {open} unlocked (visible on disk until you lock them)" : "")} · {VaultService.Location} · locks itself after 10 minutes or when you leave this page." +
                          (VaultService.Damaged.Count > 0 ? $"\n⚠ {VaultService.Damaged.Count} file(s) in the vault folder can't be read (damaged, or from another vault): {string.Join(", ", VaultService.Damaged.Take(5))}. Restoring the newest backup puts back what it has." : "");
            FileOptions.Visibility = VaultService.IsFolderVault ? Visibility.Visible : Visibility.Collapsed;
            HideFilesBox.IsChecked = AppSettings.Current.VaultHideFiles;
            ShowFilesBox.IsChecked = !AppSettings.Current.VaultHideFiles;
            DeleteLockBox.IsChecked = AppSettings.Current.VaultDeleteLock;
            var h = VaultBackup.Health();
            BackupNote.Text = (h.ok ? "Backups: " : "⚠ ") + h.text;
            BackupNote.Foreground = (System.Windows.Media.Brush)FindResource(h.ok ? "SubTextBrush" : "WarnBrush");
            var old = VaultService.OldFile;
            OldFilePanel.Visibility = old != null ? Visibility.Visible : Visibility.Collapsed;
            if (old != null) OldFileText.Text = $"The vault was moved to the new format (one encrypted file per item). The old vault file is still there as a spare copy ({Helpers.Format.Bytes(new System.IO.FileInfo(old).Length)}, still encrypted): {old}. Delete it once you've checked your items are all here.";
            _autoLock.Stop(); _autoLock.Start();
        }
    }

    // ---------- setup / unlock ----------

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        bool email = EmailRecovery.IsChecked == true;
        if (email && !EmailService.IsConfigured)
        {
            SkinDialog.Show("Set up your registered email in Settings first, or untick the email option.", "Vault");
            return;
        }
        var pw = InputDialog.Ask(Owner, "Vault password", "Choose a vault password (at least 8 characters).", InputDialog.Kind.NewPassword);
        if (pw == null) return;

        var where = _newLocation;
        string recovery;
        try { recovery = await Task.Run(() => VaultService.Create(where, pw, email)); }
        catch (Exception ex) { SkinDialog.Show(ex.Message, "Vault", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        var sent = email ? await EmailService.SendRecoveryDetailsAsync() : (false, "");
        var info = $"Vault file: {where}\nAfter reinstalling Windows: install PC Optimizer, choose \"Find my vault\" and unlock with your password or this key." +
                   (email ? (sent.Item1 ? "\nIt was also emailed to your registered address." : $"\n⚠ Emailing it failed: {sent.Item2}") : "");
        new RecoveryKeyWindow(recovery, info, SaveKeyToFile) { Owner = Window.GetWindow(this) }.ShowDialog();
        Refresh();
    }

    private async void Unlock_Click(object sender, RoutedEventArgs e)
    {
        var pw = InputDialog.Ask(Owner, "Unlock vault", "Vault password:");
        if (pw == null) return;
        bool ok;
        try { ok = await Task.Run(() => VaultService.Unlock(pw)); }
        catch (Exception ex) { SkinDialog.Show(ex.Message, "Vault", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        if (!ok) { await Task.Delay(1500); SkinDialog.Show("Wrong password.", "Vault", MessageBoxButton.OK, MessageBoxImage.Warning); }
        else { await UpgradeIfNeeded(); OfferEmailRecovery(); }
        Refresh();
    }

    private async void Forgot_Click(object sender, RoutedEventArgs e)
    {
        var choice = SkinDialog.Show(
            "Do you have your recovery key?\n\nYes – enter it now.\nNo – email it to your registered address.",
            "Forgot password", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (choice == MessageBoxResult.No)
        {
            if (VaultService.StoredRecoveryKey() == null)
            { SkinDialog.Show("Email recovery was not turned on for this vault, so only the recovery key you saved can open it.", "Vault"); return; }
            var (ok, msg) = await EmailService.SendRecoveryDetailsAsync();
            SkinDialog.Show(ok ? $"Sent to {AppSettings.Current.RegisteredEmail}. Check your inbox (and spam folder)." : "Could not send: " + msg, "Vault");
            return;
        }
        if (choice != MessageBoxResult.Yes) return;

        var key = InputDialog.Ask(Owner, "Recovery key", "Enter your recovery key (e.g. ABCD-EFGH-…):", InputDialog.Kind.Text);
        if (key == null) return;
        bool okKey;
        try { okKey = await Task.Run(() => VaultService.UnlockWithRecovery(key)); }
        catch (Exception ex) { SkinDialog.Show(ex.Message, "Vault", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        if (!okKey) { SkinDialog.Show("That recovery key is not correct.", "Vault", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        await UpgradeIfNeeded();

        OfferEmailRecovery();
        var pw = InputDialog.Ask(Owner, "New password", "Recovery key accepted. Choose a new vault password:", InputDialog.Kind.NewPassword);
        if (pw != null)
        {
            await Task.Run(() => VaultService.ChangePassword(pw));
            SkinDialog.Show("New password set. Your recovery key stays the same.", "Vault");
        }
        else SkinDialog.Show("Password not changed. The vault is open for now; use Change password later.", "Vault");
        Refresh();
    }

    private async void ChangePw_Click(object sender, RoutedEventArgs e)
    {
        var current = InputDialog.Ask(Owner, "Change password", "Current vault password:");
        if (current == null) return;
        if (!await Task.Run(() => VaultService.CheckPassword(current))) { SkinDialog.Show("Wrong password.", "Vault"); return; }
        var pw = InputDialog.Ask(Owner, "Change password", "New vault password:", InputDialog.Kind.NewPassword);
        if (pw == null) return;
        await Task.Run(() => VaultService.ChangePassword(pw));
        Status.Text = "Password changed.";
    }

    private async void Lock_Click(object sender, RoutedEventArgs e)
    {
        var open = VaultService.IsUnlocked ? VaultService.ItemsWithState().Where(i => i.IsOpen).ToList() : new();
        if (open.Count > 0)
        {
            var r = SkinDialog.Show($"{open.Count} item(s) are unlocked and visible on disk. Lock them again before locking the vault?\n\nYes = lock them (recommended) · No = leave them visible", "Vault",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return;
            if (r == MessageBoxResult.Yes) await LockItems(open);
        }
        VaultService.Lock();
        Refresh();
    }

    // ---------- unlock / lock single items ----------

    private void SelectAll_Click(object sender, RoutedEventArgs e) => List.SelectAll();

    private async void ToggleItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not VaultEntry it) return;
        if (it.IsOpen) await LockItems(new() { it });
        else await UnlockItems(new() { it });
    }

    private async void UnlockItems_Click(object sender, RoutedEventArgs e)
    {
        var items = List.SelectedItems.Cast<VaultEntry>().Where(i => !i.IsOpen).ToList();
        if (items.Count == 0) { Status.Text = "Select one or more locked items first (Ctrl/Shift-click for several)."; return; }
        await UnlockItems(items);
    }

    private async void LockItems_Click(object sender, RoutedEventArgs e)
    {
        var items = List.SelectedItems.Cast<VaultEntry>().Where(i => i.IsOpen).ToList();
        if (items.Count == 0) { Status.Text = "Select one or more unlocked (🔓) items first."; return; }
        await LockItems(items);
    }

    private async Task UnlockItems(List<VaultEntry> items)
    {
        var where = new List<string>();
        await RunBusy(async p => { foreach (var it in items) where.Add(await Task.Run(() => VaultService.UnlockItem(it, p))); });
        if (where.Count > 0) Status.Text = $"Unlocked {where.Count} item(s): " + string.Join(", ", where.Take(3)) + (where.Count > 3 ? ", …" : "") + ". Lock them again when you're done.";
    }

    private async Task LockItems(List<VaultEntry> items)
    {
        var notes = new List<string>();
        await RunBusy(async p => { foreach (var it in items) { var n = await Task.Run(() => VaultService.LockItem(it, p)); if (n.Length > 0) notes.Add(n); } });
        Status.Text = $"Locked {items.Count - notes.Count} item(s)." + (notes.Count > 0 ? " " + string.Join(" ", notes) : "");
    }

    /// <summary>A vault from 2.0–2.13 (one data.pcv) is moved to the one-file-per-item format right after it's unlocked.</summary>
    private async Task UpgradeIfNeeded()
    {
        if (!VaultService.NeedsUpgrade) return;
        long size = 0;
        try { size = new System.IO.FileInfo(VaultService.ContainerPath).Length; } catch { }
        bool done = false;
        await RunBusy(async p =>
        {
            p.Report($"Moving your vault to the new format (one encrypted file per item, {Helpers.Format.Bytes(size)})… don't close PC Optimizer.");
            await Task.Run(() => VaultService.Upgrade(m => p.Report(m)));
            done = true;
        });
        if (done)
            SkinDialog.Show("Your vault now keeps each item as its own encrypted file, with a random name, so a damaged file can only ever affect that one item.\n\n" +
                            "Same password, same recovery key. The old vault file is kept as a spare copy until you delete it (button on this page).\n\n" +
                            "Tip: add a backup destination with \"Backups…\".", "Vault upgraded");
        else
            SkinDialog.Show("The upgrade didn't finish, so your vault was left exactly as it was and still works. It will try again the next time you unlock it.", "Vault");
    }

    private void FileOptions_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.VaultHideFiles = HideFilesBox.IsChecked == true;
        AppSettings.Current.VaultDeleteLock = DeleteLockBox.IsChecked == true;
        AppSettings.Current.Save();
        _ = RunBusy(async p => { p.Report("Applying to the vault's files…"); await Task.Run(VaultService.ApplyFileSettings); });
    }

    private void OpenVaultFolder_Click(object sender, RoutedEventArgs e)
    {
        if (System.IO.Directory.Exists(VaultService.VaultFolder)) VpnService.Shell(VaultService.VaultFolder);
    }

    private void DeleteOld_Click(object sender, RoutedEventArgs e)
    {
        if (SkinDialog.Show("Delete the old vault file now?\n\nIt's a spare copy from before the upgrade (still encrypted). Your vault doesn't need it.",
                "Vault", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { VaultService.DeleteOldFile(); } catch (Exception ex) { SkinDialog.Show(ex.Message, "Vault"); }
        Refresh();
    }

    /// <summary>On a fresh Windows install the email copy of the recovery key is gone; it can be rebuilt from inside the vault.</summary>
    private void OfferEmailRecovery()
    {
        if (!VaultService.CanRestoreEmailRecovery) return;
        if (!EmailService.IsConfigured)
        {
            Status.Text = "Tip: set up your registered email in Settings to turn email recovery back on for this Windows install.";
            return;
        }
        if (SkinDialog.Show("Email recovery isn't set up on this Windows install yet (for example after a reinstall).\n\nTurn it on, so a forgotten password or hotkey can be sent to " +
                AppSettings.Current.RegisteredEmail + "?", "Vault", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            VaultService.RestoreEmailRecovery();
    }

    // ---------- recovery key file ----------

    private async void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        // the recovery key is a master key: confirm it's really you
        var pw = InputDialog.Ask(Owner, "Save recovery key", "Enter your vault password to save the recovery key to a file:");
        if (pw == null) return;
        if (!await Task.Run(() => VaultService.CheckPassword(pw))) { SkinDialog.Show("Wrong password.", "Vault", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        SaveKeyToFile();
    }

    private bool SaveKeyToFile()
    {
        var usb = System.IO.DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady && d.DriveType == System.IO.DriveType.Removable);
        var dlg = new SaveFileDialog
        {
            Title = "Save recovery key (a USB stick is a good place)",
            FileName = "PC Optimizer recovery key.txt",
            Filter = "Text file (*.txt)|*.txt",
            InitialDirectory = usb?.Name ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(Owner) != true) return false;
        var keyRoot = System.IO.Path.GetPathRoot(dlg.FileName);
        var vaultRoot = System.IO.Path.GetPathRoot(VaultService.Location);
        if (string.Equals(keyRoot, vaultRoot, StringComparison.OrdinalIgnoreCase) &&
            SkinDialog.Show("This is the same drive as the vault. If someone gets this drive, they get both the vault and the key to open it – and if the drive fails you lose both.\n\nSave here anyway?",
                "Recovery key", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return false;
        try
        {
            VaultService.SaveRecoveryKeyFile(dlg.FileName);
            SkinDialog.Show($"Recovery key saved to\n{dlg.FileName}\n\nKeep it somewhere safe and offline.", "Recovery key");
            return true;
        }
        catch (Exception ex) { SkinDialog.Show(ex.Message, "Recovery key", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
    }

    // ---------- location / reinstall / backup ----------

    private void PickLocation_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Choose a drive or folder for the vault (not C: if you can)" };
        if (dlg.ShowDialog(Owner) != true) return;
        _newLocation = System.IO.Path.Combine(dlg.FolderName, VaultService.FolderName, VaultService.FileName);
        Refresh();
    }

    private async void Find_Click(object sender, RoutedEventArgs e)
    {
        var found = await Task.Run(VaultService.FindExisting);
        if (found.Count == 0)
        {
            SkinDialog.Show("No vault or backup found on any drive or synced cloud folder. If it's on a USB stick, plug it in and try again. " +
                            "For Google Drive / OneDrive / Dropbox backups use \"Restore from a cloud backup…\".", "Vault");
            return;
        }
        // live vaults first, then backups, newest first
        var pick = found.OrderBy(f => f.Kind == VaultService.FoundKind.Backup).ThenByDescending(f => f.Changed).ToList();
        foreach (var f in pick)
        {
            var r = SkinDialog.Show($"Found:\n\n{f.Describe}\n\nUse this one?",
                "Find my vault", pick.Count > 1 ? MessageBoxButton.YesNoCancel : MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r == MessageBoxResult.Yes) { await UseExisting(f.Path); return; }
            if (r == MessageBoxResult.Cancel) return;
        }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Choose your vault (vault.key) or a backup (.pcv)", Filter = "PC Optimizer vault or backup (vault.key, *.pcv)|vault.key;*.pcv|All files|*.*" };
        if (dlg.ShowDialog(Owner) == true) _ = UseExisting(dlg.FileName);
    }

    private async Task UseExisting(string file)
    {
        if (VaultService.KindOf(file) == VaultService.FoundKind.Backup)
        {
            if (SkinDialog.Show($"This is a backup:\n{file}\n\nRestore it as your vault?", "Vault", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            string msg = "";
            await RunBusy(async p => msg = (await Task.Run(() => VaultBackup.RestoreFromFile(file, p))).Message);
            if (msg.Length > 0) SkinDialog.Show(msg, "Vault");
            return;
        }
        try
        {
            string? copyTo = null;
            var drive = new System.IO.DriveInfo(System.IO.Path.GetPathRoot(file)!);
            if (drive.DriveType == System.IO.DriveType.Removable)
            {
                copyTo = VaultService.SuggestedPath();
                if (SkinDialog.Show($"This vault is on a removable drive. Copy it to this PC and use the copy?\n\nCopy to: {System.IO.Path.GetDirectoryName(copyTo)}\n\n(Choose No to use it directly from the USB drive.)",
                        "Vault", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) copyTo = null;
            }
            VaultService.UseExisting(file, copyTo);
            Refresh();
            SkinDialog.Show("Vault connected. Unlock it with your password – or \"Forgot password?\" to use the recovery key.", "Vault");
        }
        catch (Exception ex) { SkinDialog.Show(ex.Message, "Vault", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void Backup_Click(object sender, RoutedEventArgs e)
    {
        _autoLock.Stop();
        new BackupWindow { Owner = Window.GetWindow(this) }.ShowDialog();
        Refresh();
    }

    private void RestoreCloud_Click(object sender, RoutedEventArgs e)
    {
        new BackupWindow(VaultBackup.Targets.Count == 0 ? "accounts" : "restore") { Owner = Window.GetWindow(this) }.ShowDialog();
        Refresh();
    }

    private async void Move_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Move the vault to… (choose a drive or folder)" };
        if (dlg.ShowDialog(Owner) != true) return;
        var dest = System.IO.Path.Combine(dlg.FolderName, VaultService.FolderName, VaultService.FileName);
        if (SkinDialog.Show($"Move the vault to\n{System.IO.Path.GetDirectoryName(dest)}?\n\nIt will be locked while moving. The old file is deleted only after the copy verifies.",
                "Move vault", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        bool moved = false;
        await RunBusy(async p => { p.Report("Moving and verifying…"); await Task.Run(() => VaultService.MoveTo(dest, m => p.Report(m))); moved = true; });
        if (moved) SkinDialog.Show($"Vault moved to\n{dest}\n\nUnlock it again to continue.", "Move vault");
    }

    // ---------- hide / restore ----------

    private async Task RunBusy(Func<IProgress<string>, Task> work)
    {
        IsEnabled = false;
        _autoLock.Stop();
        var progress = new Progress<string>(m => Status.Text = m);
        try { await work(progress); }
        catch (Exception ex) { SkinDialog.Show(ex.Message, "Vault", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { IsEnabled = true; Refresh(); }
    }

    private async void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true, Title = "Choose files to hide in the vault" };
        if (dlg.ShowDialog(Owner) != true) return;
        if (SkinDialog.Show($"Encrypt and hide {dlg.FileNames.Length} file(s)?\nThey will disappear from their folder until you restore them.",
                "Vault", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await RunBusy(async p =>
        {
            foreach (var f in dlg.FileNames) await Task.Run(() => VaultService.AddFile(f, p));
        });
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Choose a folder to hide in the vault" };
        if (dlg.ShowDialog(Owner) != true) return;
        if (SkinDialog.Show($"Encrypt and hide this folder and everything in it?\n\n{dlg.FolderName}\n\nClose any programs using files in it first.",
                "Vault", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await RunBusy(p => Task.Run(() => VaultService.AddFolder(dlg.FolderName, p)));
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        var items = List.SelectedItems.Cast<VaultEntry>().ToList();
        if (items.Count == 0) { Status.Text = "Select one or more items first."; return; }
        var restored = new List<string>();
        await RunBusy(async p =>
        {
            foreach (var it in items) restored.Add(await Task.Run(() => VaultService.Restore(it, p)));
        });
        if (restored.Count > 0)
            SkinDialog.Show("Restored to:\n\n" + string.Join("\n", restored), "Vault");
    }
}
