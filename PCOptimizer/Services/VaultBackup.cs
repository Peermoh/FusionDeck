using System.IO;
using System.Runtime.InteropServices;

namespace PCOptimizer.Services;

public enum TargetKind { Folder, Synced, Share, GoogleDrive, OneDrive, Dropbox, WebDav, S3 }

/// <summary>One place backups go. Secrets are DPAPI-protected (this Windows user only).</summary>
public class BackupTarget
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public TargetKind Kind { get; set; }
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";     // folder / \\server\share\folder / WebDAV URL / S3 endpoint
    public string User { get; set; } = "";     // share or WebDAV user, S3 access key
    public string SecretProtected { get; set; } = "";
    public string Region { get; set; } = "";
    public string Bucket { get; set; } = "";
    public int Keep { get; set; } = 5;
    public bool Auto { get; set; } = true;
    public DateTime? LastRun { get; set; }
    public bool LastOk { get; set; }
    public string LastResult { get; set; } = "";
    public DateTime LastBackupOf { get; set; }  // VaultChangedAt that the last good backup contains

    [System.Text.Json.Serialization.JsonIgnore]
    public string Secret { get => AppSettings.Unprotect(SecretProtected); set => SecretProtected = AppSettings.Protect(value); }

    [System.Text.Json.Serialization.JsonIgnore]
    public string KindName => Kind switch
    {
        TargetKind.Folder => "Drive / USB",
        TargetKind.Synced => "Synced folder",
        TargetKind.Share => "Network share",
        TargetKind.GoogleDrive => "Google Drive",
        TargetKind.OneDrive => "OneDrive",
        TargetKind.Dropbox => "Dropbox",
        TargetKind.WebDav => "WebDAV",
        _ => "S3 storage",
    };

    [System.Text.Json.Serialization.JsonIgnore]
    public string Status => LastRun == null ? "No backup yet" : (LastOk ? "✔ " : "⚠ ") + $"{LastRun:g} – {LastResult}";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Display => $"{Name}   ({KindName}{(Auto ? ", automatic" : "")}, keeps {Keep})";
}

/// <summary>
/// Vault backups: one .pcv file per backup (<see cref="VaultPack"/>), still encrypted, so it can go anywhere –
/// a USB stick, another disk, a network share, a synced cloud folder, or straight to Google Drive, OneDrive, Dropbox,
/// WebDAV or S3. The newest N are kept per destination. Automatic backups run a couple of minutes after the vault
/// changes, even while it's locked (packing never needs the password).
/// </summary>
public static class VaultBackup
{
    public const string BackupFolderName = "PC Optimizer Backups";
    private static readonly SemaphoreSlim Running = new(1, 1);
    public static bool IsRunning => Running.CurrentCount == 0;
    public static event Action<BackupTarget>? Finished;

    public static List<BackupTarget> Targets => AppSettings.Current.BackupTargets;

    public static string Prefix => $"vault-backup-{Sanitize(Environment.MachineName)}-";
    private static string Sanitize(string s) => new(s.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());

    /// <summary>The folder a file-system target writes into (its own "PC Optimizer Backups" subfolder).</summary>
    public static string FolderOf(BackupTarget t)
    {
        var p = t.Path.TrimEnd('\\', '/');
        return System.IO.Path.GetFileName(p).Equals(BackupFolderName, StringComparison.OrdinalIgnoreCase) ? p : System.IO.Path.Combine(p.Length == 2 && p[1] == ':' ? p + "\\" : p, BackupFolderName);
    }

    public static IRemoteStore StoreFor(BackupTarget t) => t.Kind switch
    {
        TargetKind.Folder or TargetKind.Synced => new FolderStore(FolderOf(t)),
        TargetKind.Share => new FolderStore(FolderOf(t)),
        TargetKind.GoogleDrive => new GoogleDriveStore(),
        TargetKind.OneDrive => new OneDriveStore(),
        TargetKind.Dropbox => new DropboxStore(),
        TargetKind.WebDav => new WebDavStore(t.Path, t.User, t.Secret),
        _ => new S3Store(t.Path, t.Region, t.Bucket, t.User, t.Secret),
    };

    public static bool IsFileSystem(BackupTarget t) => t.Kind is TargetKind.Folder or TargetKind.Synced or TargetKind.Share;

    /// <summary>Removable drive not plugged in, share not reachable … – automatic backups just skip it.</summary>
    public static bool Available(BackupTarget t)
    {
        if (!IsFileSystem(t)) return true;
        try
        {
            if (t.Kind == TargetKind.Share) { ConnectShare(t); return Directory.Exists(t.Path); }
            var root = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(t.Path))!;
            return new DriveInfo(root).IsReady && Directory.Exists(t.Path);
        }
        catch { return false; }
    }

    // ---------- network share sign-in ----------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private class NetResource { public int Scope, Type = 1, DisplayType, Usage; public string? LocalName, RemoteName, Comment, Provider; }
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)] private static extern int WNetAddConnection2(NetResource r, string? password, string? user, int flags);

    /// <summary>Signs in to \\server\share with the saved user/password (if any). 1219 = already connected with other credentials: fine.</summary>
    public static void ConnectShare(BackupTarget t)
    {
        if (t.User.Length == 0 || !OperatingSystem.IsWindows()) return;
        var parts = t.Path.TrimStart('\\').Split('\\');
        if (parts.Length < 2) throw new CloudException(@"A network share looks like \\server\share\folder.");
        int rc = WNetAddConnection2(new NetResource { RemoteName = $@"\\{parts[0]}\{parts[1]}" }, t.Secret, t.User, 0);
        if (rc is not (0 or 1219 or 85)) throw new CloudException($"Couldn't sign in to the share (error {rc}{(rc == 86 || rc == 1326 ? ": wrong username or password" : rc == 53 ? ": server not found" : "")}).");
    }

    // ---------- running a backup ----------

    /// <summary>Makes a backup to <paramref name="t"/>, verifies it, then keeps only the newest <see cref="BackupTarget.Keep"/>.</summary>
    public static async Task<string> RunAsync(BackupTarget t, IProgress<string>? progress, CancellationToken ct)
    {
        if (!VaultService.Exists) throw new InvalidOperationException("There's no vault to back up.");
        if (VaultService.KeyMissing) throw new InvalidOperationException("The vault's key file is missing – unlock the vault first so it can be put back.");
        await Running.WaitAsync(ct);
        var changedAt = AppSettings.Current.VaultChangedAt;
        string? staging = null;
        try
        {
            var name = $"{Prefix}{DateTime.Now:yyyyMMdd-HHmmss}.pcv";
            long estimate = Estimate();
            var store = StoreFor(t);
            if (t.Kind == TargetKind.Share) ConnectShare(t);

            string uploaded;
            if (IsFileSystem(t))
            {
                var folder = FolderOf(t);
                Directory.CreateDirectory(folder);
                CheckDestination(folder, estimate);
                var dest = System.IO.Path.Combine(folder, name);
                await Task.Run(() => MakeBackupFile(dest, progress), ct);
                uploaded = dest;
            }
            else
            {
                staging = StagingFile(name, estimate);
                await Task.Run(() => MakeBackupFile(staging, progress), ct);
                long size = new FileInfo(staging).Length;
                progress?.Report($"Uploading to {t.Name}…");
                await store.UploadAsync(staging, name, done => progress?.Report($"Uploading to {t.Name}… {done * 100 / Math.Max(1, size)}% of {Helpers.Format.Bytes(size)}"), ct);
                uploaded = t.Name + " → " + name;
            }

            progress?.Report("Removing older backups…");
            var pruned = await PruneAsync(store, t.Keep, name, ct);
            t.LastRun = DateTime.Now; t.LastOk = true;
            t.LastResult = "backed up and verified" + (pruned > 0 ? $", {pruned} older removed" : "");
            t.LastBackupOf = changedAt;
            AppSettings.Current.Save();
            ActivityLog.Add("Vault", $"Backup to {t.Name} ({t.KindName}) done");
            Finished?.Invoke(t);
            return uploaded;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            t.LastRun = DateTime.Now; t.LastOk = false; t.LastResult = ex.Message;
            AppSettings.Current.Save();
            ActivityLog.Add("Vault", $"Backup to {t.Name} failed: {ex.Message}");
            Finished?.Invoke(t);
            throw;
        }
        finally
        {
            if (staging != null) { try { File.Delete(staging); } catch { } }
            Running.Release();
        }
    }

    /// <summary>Folder vault → one .pcv pack. An older single-file vault is copied as it is (also a .pcv).</summary>
    private static void MakeBackupFile(string dest, IProgress<string>? progress)
    {
        lock (VaultService.Busy)
        {
            if (VaultService.IsFolderVault) VaultPack.Create(VaultService.VaultFolder, dest, m => progress?.Report(m));
            else { progress?.Report("Copying and verifying…"); VaultService.BackupLegacy(dest); }
        }
    }

    public static long Estimate()
    {
        try
        {
            return VaultService.IsFolderVault ? VaultPack.EstimateSize(VaultService.VaultFolder) : new FileInfo(VaultService.ContainerPath).Length;
        }
        catch { return 0; }
    }

    /// <summary>Free space and the FAT32 4 GB file limit at a file-system destination.</summary>
    public static void CheckDestination(string folder, long size)
    {
        if (folder.StartsWith(@"\\")) return;
        var d = new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(folder))!);
        if (d.DriveFormat.Equals("FAT32", StringComparison.OrdinalIgnoreCase) && size >= 4L * 1024 * 1024 * 1024 - 1)
            throw new IOException($"The backup would be {Helpers.Format.Bytes(size)}, but {d.Name} is FAT32, which can't hold a file of 4 GB or more. " +
                                  "Reformat the stick as exFAT (right-click it in File Explorer → Format → exFAT; this erases it), or use another destination.");
        if (d.AvailableFreeSpace < size + (32L << 20))
            throw new IOException($"Not enough space on {d.Name}: the backup needs about {Helpers.Format.Bytes(size)}, {Helpers.Format.Bytes(d.AvailableFreeSpace)} free. Older backups there can be deleted on the Backups page.");
    }

    /// <summary>Where a backup is built before uploading: Windows' temp folder, or the vault's drive when temp is too small.</summary>
    private static string StagingFile(string name, long size)
    {
        foreach (var dir in new[] { System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PCOptimizerBackup"),
                                    System.IO.Path.Combine(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(VaultService.VaultFolder))!, "PCOptimizerBackup.tmp") })
        {
            try
            {
                var free = new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(dir))!).AvailableFreeSpace;
                if (free < size + (256L << 20)) continue;
                Directory.CreateDirectory(dir);
                foreach (var old in Directory.GetFiles(dir)) { try { File.Delete(old); } catch { } }
                return System.IO.Path.Combine(dir, name);
            }
            catch { }
        }
        throw new IOException($"Not enough free space to prepare the backup (needs about {Helpers.Format.Bytes(size)} on C: or on the vault's drive).");
    }

    /// <summary>Deletes this PC's backups beyond the newest <paramref name="keep"/> (names sort by time). Other files are never touched.</summary>
    public static async Task<int> PruneAsync(IRemoteStore store, int keep, string justMade, CancellationToken ct)
    {
        var mine = (await store.ListAsync(ct))
            .Where(f => f.Name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && f.Name.EndsWith(".pcv", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.Name, StringComparer.Ordinal).ToList();
        int n = 0;
        foreach (var f in mine.Skip(Math.Max(1, keep)))
        {
            if (f.Name == justMade) continue;
            try { await store.DeleteAsync(f, ct); n++; } catch { }
        }
        return n;
    }

    public static async Task<List<RemoteFile>> ListBackupsAsync(BackupTarget t, CancellationToken ct)
    {
        if (t.Kind == TargetKind.Share) ConnectShare(t);
        return (await StoreFor(t).ListAsync(ct))
            .Where(f => f.Name.StartsWith("vault-backup-", StringComparison.OrdinalIgnoreCase) && f.Name.EndsWith(".pcv", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.Modified).ToList();
    }

    // ---------- restoring ----------

    public record RestoreResult(string Folder, int FilesRestored, bool NewVault, string Message);

    /// <summary>Downloads a backup and restores it (see <see cref="RestoreFromFile"/>).</summary>
    public static async Task<RestoreResult> RestoreFromAsync(BackupTarget t, RemoteFile f, IProgress<string>? progress, CancellationToken ct)
    {
        if (IsFileSystem(t)) return await Task.Run(() => RestoreFromFile(f.Id, progress), ct);
        var staging = StagingFile(f.Name, f.Size);
        try
        {
            await StoreFor(t).DownloadAsync(f, staging, d => progress?.Report($"Downloading… {d * 100 / Math.Max(1, f.Size)}%"), ct);
            return await Task.Run(() => RestoreFromFile(staging, progress), ct);
        }
        finally { try { File.Delete(staging); } catch { } }
    }

    /// <summary>
    /// Restores a .pcv backup. Into the current vault when it's the same vault (puts back files that were lost or
    /// damaged – nothing existing is overwritten), or as the vault when there is none (e.g. after reinstalling Windows).
    /// A backup of a different vault is refused while a vault is set up, so one vault can't be mixed into another.
    /// </summary>
    public static RestoreResult RestoreFromFile(string file, IProgress<string>? progress)
    {
        VaultService.Lock();
        lock (VaultService.Busy)
        {
            if (!VaultPack.IsPack(file))
            {
                // a copy of an older single-file vault
                if (VaultService.Exists && !VaultService.KeyMissing)
                    throw new InvalidOperationException("This is a backup in the older single-file format. It can only be used when no vault is set up on this PC (Vault → Find my vault).");
                var dest = VaultService.SuggestedPath();
                VaultService.UseExisting(file, dest);
                return new RestoreResult(System.IO.Path.GetDirectoryName(dest)!, 1, true, "The backup is now your vault. Unlock it with your password – it'll be moved to the new format then.");
            }

            progress?.Report("Checking the backup…");
            var info = VaultPack.Read(file, null, m => progress?.Report(m));
            if (VaultService.Exists && VaultService.IsFolderVault)
            {
                var folder = VaultService.VaultFolder;
                if (!VaultService.KeyMissing)
                {
                    var current = VaultStore.ReadVaultId(File.ReadAllBytes(VaultService.ContainerPath));
                    if (!current.SequenceEqual(info.VaultId))
                        throw new InvalidOperationException("This backup is of a different vault than the one set up on this PC, so it wasn't mixed in. " +
                            "To use it instead, move or remove the current vault first.");
                }
                int before = Directory.GetFiles(folder, "*" + VaultStore.Ext).Length;
                VaultPack.Read(file, folder, m => progress?.Report(m));
                if (VaultService.KeyMissing) VaultStore.RestoreKeyFile(folder, info.KeyBytes);
                int added = Directory.GetFiles(folder, "*" + VaultStore.Ext).Length - before;
                ActivityLog.Add("Vault", $"Restored {added} file(s) from a backup into the vault");
                return new RestoreResult(folder, added, false, added == 0
                    ? "Every file in this backup is already in your vault – nothing needed restoring."
                    : $"{added} file(s) put back into your vault. Items you had restored (unhidden) since this backup was made are back in the vault list too – restore them again if you don't want them hidden.");
            }
            if (VaultService.Exists && !VaultService.IsFolderVault)
                throw new InvalidOperationException("A vault in the older format is set up here. Unlock it once (it's upgraded then), and try again.");

            // no vault on this PC: the backup becomes the vault
            var target = System.IO.Path.GetDirectoryName(VaultService.SuggestedPath())!;
            if (File.Exists(System.IO.Path.Combine(target, VaultStore.KeyFileName)))
            {
                var there = VaultStore.ReadVaultId(File.ReadAllBytes(System.IO.Path.Combine(target, VaultStore.KeyFileName)));
                if (!there.SequenceEqual(info.VaultId)) target += "-" + DateTime.Now.ToString("yyyyMMdd");
            }
            VaultService.PrepareFolderPublic(target);
            VaultService.CheckSpace(target, info.DataBytes);
            VaultPack.Read(file, target, m => progress?.Report(m));
            if (!File.Exists(System.IO.Path.Combine(target, VaultStore.KeyFileName))) VaultStore.RestoreKeyFile(target, info.KeyBytes);
            VaultService.UseExisting(System.IO.Path.Combine(target, VaultStore.KeyFileName), null);
            ActivityLog.Add("Vault", "Vault set up from a backup made " + info.Created.ToString("g"));
            return new RestoreResult(target, info.Files, true, $"Your vault is back ({info.Files} file(s), backup from {info.Created:g}). Unlock it with your password or recovery key.");
        }
    }

    // ---------- automatic backups ----------

    private static Timer? _timer;

    /// <summary>Checks every 5 minutes: a target whose last good backup is older than the vault's last change gets a new one (2 minutes after the change settles).</summary>
    public static void StartAuto()
    {
        _timer ??= new Timer(_ => _ = AutoTick(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5));
        VaultService.Changed += () => _timer?.Change(TimeSpan.FromMinutes(2.5), TimeSpan.FromMinutes(5));
    }

    private static async Task AutoTick()
    {
        try
        {
            if (IsRunning || !VaultService.Exists || VaultService.KeyMissing || VaultService.NeedsUpgrade) return;
            var changed = AppSettings.Current.VaultChangedAt;
            if (DateTime.Now - changed < TimeSpan.FromMinutes(2)) return; // still being changed
            foreach (var t in Targets.Where(t => t.Auto).ToList())
            {
                bool due = !t.LastOk ? (t.LastRun == null || DateTime.Now - t.LastRun > TimeSpan.FromMinutes(30)) // retry failures every 30 min
                                     : t.LastBackupOf < changed || (t.LastRun != null && DateTime.Now - t.LastRun > TimeSpan.FromDays(7) && changed > DateTime.MinValue);
                if (t.LastRun == null) due = true;
                if (!due || !Available(t)) continue;
                try { await RunAsync(t, null, CancellationToken.None); } catch { /* recorded on the target */ }
            }
        }
        catch { }
    }

    /// <summary>For Self-test and Smart Scan: (ok, level, text).</summary>
    public static (bool ok, string text) Health()
    {
        if (!VaultService.Exists) return (true, "No vault set up");
        if (Targets.Count == 0) return (false, "The vault has no backup. If the disk fails, its files are gone – add a backup on the Vault page.");
        var good = Targets.Where(t => t.LastOk).ToList();
        if (good.Count == 0) return (false, "No backup has succeeded yet: " + string.Join("; ", Targets.Select(t => $"{t.Name}: {t.LastResult}")));
        var newest = good.Max(t => t.LastBackupOf);
        var failing = Targets.Where(t => t.LastRun != null && !t.LastOk).ToList();
        if (newest < AppSettings.Current.VaultChangedAt && DateTime.Now - AppSettings.Current.VaultChangedAt > TimeSpan.FromDays(3))
            return (false, $"The newest backup is older than your last vault change ({AppSettings.Current.VaultChangedAt:g}).");
        if (failing.Count > 0) return (true, $"Backed up ({good.Count} destination(s) OK); {failing.Count} failing: " + string.Join("; ", failing.Select(t => t.Name)));
        return (true, $"Backed up to {good.Count} destination(s); newest {good.Max(t => t.LastRun):g}");
    }
}
