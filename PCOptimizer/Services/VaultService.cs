using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace PCOptimizer.Services;

/// <summary>
/// Windows side of the vault: where it lives, who may touch it, deleting/restoring originals, upgrades and backups.
/// Since 2.14 a vault is a folder: vault.key + one encrypted file per hidden file (random .pcx names; the real names
/// are inside, readable only with the password) – see <see cref="VaultStore"/>. Vaults made by 2.0–2.13 are one
/// data.pcv file (<see cref="VaultContainer"/>); they still open, and are moved to the folder format on first unlock.
/// </summary>
public static class VaultService
{
    public const string FolderName = "PCOptimizerVault";
    public const string FileName = VaultStore.KeyFileName;
    public const string LegacyFileName = "data.pcv";

    /// <summary>vault.key of a folder vault, or the data.pcv of an older vault.</summary>
    public static string ContainerPath
    {
        get
        {
            var p = AppSettings.Current.VaultPath;
            if (!string.IsNullOrEmpty(p)) return p;
            var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PCOptimizer", "v-" + UserTag(), LegacyFileName);
            return File.Exists(legacy) ? legacy : "";
        }
    }

    public static bool IsFolderVault => ContainerPath.EndsWith(VaultStore.KeyFileName, StringComparison.OrdinalIgnoreCase);
    public static string VaultFolder => ContainerPath.Length > 0 ? Path.GetDirectoryName(ContainerPath)! : "";

    private static IVaultBackend? _open;
    /// <summary>Held while files are added/restored/moved, so a backup never packs a half-changed vault.</summary>
    public static readonly object Busy = new();
    /// <summary>A folder vault whose vault.key went missing still "exists" – the key can be put back from a copy.</summary>
    public static bool Exists => ContainerPath.Length > 0 && (File.Exists(ContainerPath) || (IsFolderVault && KeyMissing));
    public static bool KeyMissing => IsFolderVault && !File.Exists(ContainerPath) && Directory.Exists(VaultFolder) &&
                                     Directory.EnumerateFiles(VaultFolder, "*" + VaultStore.Ext).Any();
    public static string Location => IsFolderVault ? VaultFolder : ContainerPath;
    public static bool IsUnlocked => _open != null;
    public static bool NeedsUpgrade => _open is VaultContainer;
    public static List<VaultEntry> Entries => _open?.Entries ?? new();
    /// <summary>The hidden files and folders (not PC Optimizer's own records, like the password list).</summary>
    public static List<VaultEntry> UserEntries => Entries.Where(e => !IsSpecial(e)).ToList();
    public static bool IsSpecial(VaultEntry e) => e.OriginalPath.StartsWith("::");
    public static List<string> Damaged => (_open as VaultStore)?.Damaged ?? new();

    /// <summary>Raised (on a worker thread) after anything changes, so automatic backups know to run.</summary>
    public static event Action? Changed;
    private static void Touch() { AppSettings.Current.VaultChangedAt = DateTime.Now; AppSettings.Current.Save(); Changed?.Invoke(); }

    private static string UserTag()
    {
        var sid = OperatingSystem.IsWindows() ? WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName : Environment.UserName;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid)))[..10].ToLowerInvariant();
    }

    private static IVaultBackend V => _open ?? throw new InvalidOperationException("Vault is locked.");

    // ---------- lifecycle ----------

    /// <summary>Creates the vault (a folder vault, in the folder of <paramref name="keyPath"/>). Returns the recovery key, which must be shown once.</summary>
    public static string Create(string keyPath, string password, bool keepRecoveryForEmail)
    {
        if (Exists) throw new InvalidOperationException("A vault already exists.");
        if (File.Exists(keyPath)) throw new InvalidOperationException("A vault already exists there – use \"Find my vault\" instead.");
        var folder = Path.GetDirectoryName(keyPath)!;
        PrepareFolder(folder);
        var (v, recovery) = VaultStore.Create(folder, password);
        _open = v;
        AppSettings.Current.VaultPath = v.KeyPath;
        AppSettings.Current.VaultRecoveryProtected = keepRecoveryForEmail ? AppSettings.Protect(recovery) : "";
        AppSettings.Current.Save();
        VaultLock.ProtectFolder(folder);
        SaveKeyCopy();
        ActivityLog.Add("Vault", "Vault created");
        return recovery;
    }

    private static IVaultBackend? OpenAny(string secret, bool recovery)
    {
        if (IsFolderVault)
        {
            if (KeyMissing && !TryRestoreKeyCopy()) throw new FileNotFoundException(
                "The vault's key file (vault.key) is missing and there's no copy of it on this PC. Restore it from a backup: Vault → Find my vault → choose your newest backup.");
            return recovery ? VaultStore.OpenWithRecovery(VaultFolder, secret) : VaultStore.OpenWithPassword(VaultFolder, secret);
        }
        return recovery ? VaultContainer.OpenWithRecovery(ContainerPath, secret) : VaultContainer.OpenWithPassword(ContainerPath, secret);
    }

    public static bool Unlock(string password)
    {
        Lock();
        _open = OpenAny(password, false);
        ActivityLog.Add("Vault", _open != null ? "Vault unlocked" : "Wrong password entered");
        if (_open is VaultStore) SaveKeyCopy();
        return _open != null;
    }

    public static bool UnlockWithRecovery(string recoveryKey)
    {
        Lock();
        _open = OpenAny(recoveryKey, true);
        ActivityLog.Add("Vault", _open != null ? "Vault unlocked with recovery key" : "Wrong recovery key entered");
        return _open != null;
    }

    public static void ChangePassword(string newPassword)
    {
        V.ChangePassword(newPassword);
        SaveKeyCopy();
        Touch(); // backups must carry the new password too
        ActivityLog.Add("Vault", "Vault password changed");
    }

    public static bool CheckPassword(string password)
    {
        if (!Exists) return false;
        if (_open != null) return _open.CheckPassword(password);
        if (IsFolderVault)
        {
            if (!File.Exists(ContainerPath)) return false;
            using var s = VaultStore.OpenFromKeyBytes(VaultFolder, File.ReadAllBytes(ContainerPath), password, false, load: false);
            return s != null;
        }
        using var v = VaultContainer.OpenWithPassword(ContainerPath, password);
        return v != null;
    }

    public static string? StoredRecoveryKey()
    {
        var v = AppSettings.Unprotect(AppSettings.Current.VaultRecoveryProtected);
        return Exists && v.Length > 0 ? v : null;
    }

    /// <summary>Raised after the vault locks (the password manager forgets its decrypted list then).</summary>
    public static event Action? Locked;

    public static void Lock()
    {
        bool was = _open != null;
        _open?.Dispose();
        _open = null;
        if (was) Locked?.Invoke();
    }

    // ---------- copies of vault.key ----------
    // vault.key is useless without the password or recovery key, but without it the .pcx files can't be opened at all.
    // So it's kept three times: in the vault folder, in %LOCALAPPDATA%\PCOptimizer\VaultKeys and inside every backup.

    private static string KeyCopyDir => Path.Combine(AppSettings.Folder, "VaultKeys");

    private static void SaveKeyCopy()
    {
        try
        {
            if (_open is not VaultStore s) return;
            Directory.CreateDirectory(KeyCopyDir);
            var id = Convert.ToHexString(s.VaultId).ToLowerInvariant();
            File.WriteAllBytes(Path.Combine(KeyCopyDir, id + ".key"), s.KeyFileBytes());
            File.WriteAllText(Path.Combine(KeyCopyDir, id + ".folder"), s.Folder);
        }
        catch { }
    }

    /// <summary>Puts vault.key back from the local copy when it was deleted. Any copy is fine: they're all the same vault's key, and the password decides.</summary>
    private static bool TryRestoreKeyCopy()
    {
        try
        {
            if (!Directory.Exists(KeyCopyDir)) return false;
            foreach (var k in Directory.GetFiles(KeyCopyDir, "*.key").OrderByDescending(File.GetLastWriteTimeUtc))
            {
                // the right key decrypts the files' metadata; try it on one file
                var bytes = File.ReadAllBytes(k);
                if (VaultStore.ReadVaultId(bytes).Length != 16) continue;
                if (!KeyMatchesFolder(bytes)) continue;
                VaultStore.RestoreKeyFile(VaultFolder, bytes);
                ActivityLog.Add("Vault", "vault.key was missing – put back from this PC's copy");
                return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>The vault id isn't in the .pcx files (so they can't be linked to a vault), so a key is matched by the file list it was saved with.</summary>
    private static bool KeyMatchesFolder(byte[] keyBytes)
    {
        var listFile = Path.Combine(KeyCopyDir, Convert.ToHexString(VaultStore.ReadVaultId(keyBytes)).ToLowerInvariant() + ".folder");
        if (!File.Exists(listFile)) return Directory.GetFiles(KeyCopyDir, "*.key").Length == 1;
        return string.Equals(File.ReadAllText(listFile).Trim(), VaultFolder, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- folder protection ----------

    private static void PrepareFolder(string folder)
    {
        var di = Directory.CreateDirectory(folder);
        if (!OperatingSystem.IsWindows()) return;
        di.Attributes |= FileAttributes.Hidden | FileAttributes.System;
        // Only SYSTEM and Administrators may even list it (the app always runs elevated).
        // These are well-known SIDs, so a fresh Windows install can still open the folder.
        if (!VaultLock.IsNtfs(folder)) return; // FAT/exFAT (most USB sticks) have no permissions
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        di.SetAccessControl(sec);
    }

    internal static void PrepareFolderPublic(string folder) { PrepareFolder(folder); VaultLock.ProtectFolder(folder); }
    internal static void CheckSpace(string folder, long bytes) => NeedSpace(folder, bytes, "restore the vault");

    /// <summary>Hidden/visible and the delete lock changed on the Vault page: apply to every file now.</summary>
    public static void ApplyFileSettings()
    {
        if (!IsFolderVault || !Directory.Exists(VaultFolder)) return;
        if (!AppSettings.Current.VaultDeleteLock) VaultLock.ReleaseAll(VaultFolder);
        VaultLock.ApplyAll(VaultFolder);
    }

    // ---------- upgrade from the single-file vault ----------

    /// <summary>
    /// Moves an unlocked 2.x data.pcv vault to the folder format, same key (so the same password and recovery key).
    /// Each file is decrypted straight into its new encrypted file through an in-memory pipe – nothing plain touches the disk.
    /// Can be interrupted: next time it continues where it stopped. The old file is kept (renamed) until the user deletes it.
    /// </summary>
    public static void Upgrade(Action<string>? progress = null) { lock (Busy) UpgradeCore(progress); }

    private static void UpgradeCore(Action<string>? progress)
    {
        if (_open is not VaultContainer c) return;
        var folder = VaultFolder;
        var (header, dek) = c.KeyMaterial();
        try
        {
            VaultStore store;
            var keyPath = Path.Combine(folder, VaultStore.KeyFileName);
            if (File.Exists(keyPath))
                store = VaultStore.OpenWithKey(folder, header, dek, c.RecoveryKey)
                        ?? throw new InvalidOperationException("Another vault (vault.key) is already in " + folder + " – move one of them first.");
            else
                store = VaultStore.CreateFromContainer(folder, header, dek, c.RecoveryKey);

            NeedSpace(folder, c.Entries.Where(e => store.Entries.All(x => x.Id != e.Id)).Sum(e => e.Files.Sum(f => f.Size)), "move the vault to the new format");
            var todo = c.Entries.Where(e => store.Entries.All(x => x.Id != e.Id)).ToList();
            int n = 0, total = todo.Count;
            foreach (var e in todo)
            {
                n++;
                var copy = new VaultEntry { Id = e.Id, OriginalPath = e.OriginalPath, IsFolder = e.IsFolder, AddedAt = e.AddedAt };
                try
                {
                    foreach (var f in e.Files)
                    {
                        progress?.Invoke($"Upgrading the vault: item {n}/{total} – {Path.GetFileName(e.OriginalPath)}");
                        copy.Files.Add(PipeCopy(c, f, store, copy));
                    }
                }
                catch { store.Discard(copy.Files); throw; }
                store.Commit(copy);
            }
            if (store.Entries.Count != c.Entries.Count || store.Damaged.Count > 0)
                throw new IOException("The upgrade didn't verify – your vault was left as it was.");

            // switch over; the old file is kept, renamed, until the user deletes it
            var old = ContainerPath;
            var kept = Path.Combine(folder, "data-before-upgrade.pcv");
            c.Dispose();
            _open = store;
            if (File.Exists(kept)) kept = Path.Combine(folder, $"data-before-upgrade-{DateTime.Now:yyyyMMddHHmm}.pcv");
            File.Move(old, kept);
            AppSettings.Current.VaultPath = store.KeyPath;
            AppSettings.Current.VaultOldFile = kept;
            AppSettings.Current.Save();
            SaveKeyCopy();
            VaultLock.ProtectFolder(folder);
            Touch();
            ActivityLog.Add("Vault", $"Vault moved to the one-file-per-item format ({total} items)");
        }
        finally { CryptographicOperations.ZeroMemory(dek); }
    }

    private static string KeyCopyDirEnsure() { Directory.CreateDirectory(KeyCopyDir); return KeyCopyDir; }

    /// <summary>Decrypts from the old container on one thread while the new file is encrypted on this one.</summary>
    private static VaultFile PipeCopy(VaultContainer from, VaultFile f, VaultStore to, VaultEntry entry)
    {
        using var server = new AnonymousPipeServerStream(PipeDirection.Out);
        using var client = new AnonymousPipeClientStream(PipeDirection.In, server.ClientSafePipeHandle);
        long written = 0;
        var producer = Task.Run(() =>
        {
            try { from.Extract(f, new CountingStream(server, n => written += n)); }
            finally { server.Dispose(); } // EOF for the reader
        });
        VaultFile result;
        try { result = to.StoreStream(client, f.Size, f.RelativePath, entry, null, null); }
        catch { client.Dispose(); try { producer.Wait(); } catch { } throw; }
        try { producer.Wait(); }
        catch (AggregateException ex) { to.Discard(new[] { result }); throw ex.InnerException ?? ex; }
        if (written != f.Size) { to.Discard(new[] { result }); throw new IOException("A file in the old vault is damaged – upgrade stopped, nothing was changed."); }
        return result;
    }

    private sealed class CountingStream(Stream inner, Action<int> counted) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count) { inner.Write(buffer, offset, count); counted(count); }
        public override void Write(ReadOnlySpan<byte> buffer) { inner.Write(buffer); counted(buffer.Length); }
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException(); public override long Position { get; set; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
    }

    /// <summary>Deletes the data-before-upgrade.pcv kept after the upgrade (still encrypted; it's only a spare copy).</summary>
    public static void DeleteOldFile()
    {
        var p = AppSettings.Current.VaultOldFile;
        if (p.Length > 0 && File.Exists(p)) File.Delete(p);
        AppSettings.Current.VaultOldFile = "";
        AppSettings.Current.Save();
        ActivityLog.Add("Vault", "Deleted the pre-upgrade vault file");
    }

    public static string? OldFile => AppSettings.Current.VaultOldFile is { Length: > 0 } p && File.Exists(p) ? p : null;

    // ---------- space checks ----------

    /// <summary>Stops before starting when the vault's drive can't hold it (needs the new copy before the original is deleted).</summary>
    private static void NeedSpace(string folder, long bytes, string what)
    {
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!);
            long need = bytes + bytes / 1000 + (64L << 20); // encryption overhead + 64 MB headroom
            if (d.AvailableFreeSpace < need)
                throw new IOException($"Not enough free space on {d.Name} to {what}: needs about {Helpers.Format.Bytes(need)}, {Helpers.Format.Bytes(d.AvailableFreeSpace)} free. Free up space or move the vault (Vault → Move) first.");
        }
        catch (IOException) { throw; }
        catch { /* drive info unavailable: the write itself will fail safely */ }
    }

    /// <summary>FAT32 can't hold a file of 4 GB or more.</summary>
    private static void CheckFileLimit(string folder, long size, string name)
    {
        if (size < 4L * 1024 * 1024 * 1024 - (64L << 20)) return;
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!);
            if (d.DriveFormat.Equals("FAT32", StringComparison.OrdinalIgnoreCase))
                throw new IOException($"\"{name}\" is {Helpers.Format.Bytes(size)}, but the vault's drive {d.Name} is FAT32, which can't hold files of 4 GB or more. Move the vault to an NTFS or exFAT drive (Vault → Move).");
        }
        catch (IOException) { throw; }
        catch { }
    }

    // ---------- location: survive a fresh Windows install ----------

    /// <summary>Suggested place: the non-Windows fixed drive with the most free space (a Windows reinstall only wipes C:).</summary>
    public static string SuggestedPath()
    {
        var sysRoot = Path.GetPathRoot(Environment.SystemDirectory)!;
        var best = DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady && !d.Name.Equals(sysRoot, StringComparison.OrdinalIgnoreCase) && d.AvailableFreeSpace > 2L << 30)
            .OrderByDescending(d => d.AvailableFreeSpace)
            .FirstOrDefault();
        var root = best?.Name ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PCOptimizer") + "\\";
        return Path.Combine(root, FolderName, FileName);
    }

    public static bool IsOnSystemDrive(string path) =>
        Path.GetPathRoot(Path.GetFullPath(path))!.Equals(Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase);

    public enum FoundKind { FolderVault, OldVault, Backup }
    public record Found(string Path, FoundKind Kind, DateTime Changed, long Size)
    {
        public string Describe => Kind switch
        {
            FoundKind.FolderVault => $"Vault folder: {System.IO.Path.GetDirectoryName(Path)}",
            FoundKind.OldVault => $"Vault (older single-file format): {Path}",
            _ => $"Backup: {Path}",
        } + $"\n{Helpers.Format.Bytes(Size)}, last changed {Changed:g}";
    }

    public static FoundKind KindOf(string file) =>
        file.EndsWith(VaultStore.KeyFileName, StringComparison.OrdinalIgnoreCase) ? FoundKind.FolderVault :
        VaultPack.IsPack(file) ? FoundKind.Backup : FoundKind.OldVault;

    /// <summary>Looks for vaults and backups on every drive – used after reinstalling Windows or losing the vault.</summary>
    public static List<Found> FindExisting()
    {
        var files = new List<string>();
        void Scan(string dir, SearchOption opt)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                files.AddRange(Directory.GetFiles(dir, VaultStore.KeyFileName, opt));
                files.AddRange(Directory.GetFiles(dir, "*.pcv", opt));
            }
            catch { }
        }
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network))
        {
            Scan(Path.Combine(d.Name, FolderName), SearchOption.TopDirectoryOnly);
            Scan(Path.Combine(d.Name, VaultBackup.BackupFolderName), SearchOption.TopDirectoryOnly);
        }
        Scan(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PCOptimizer"), SearchOption.AllDirectories);
        foreach (var dir in CloudFolders.Detect().Select(c => Path.Combine(c.Path, VaultBackup.BackupFolderName))) Scan(dir, SearchOption.TopDirectoryOnly);
        return files.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(f => !Path.GetFileName(f).StartsWith("data-before-upgrade", StringComparison.OrdinalIgnoreCase))
            .Select(f => { var i = new FileInfo(f); var k = KindOf(f);
                long size = k == FoundKind.FolderVault ? Directory.EnumerateFiles(i.DirectoryName!, "*" + VaultStore.Ext).Sum(x => new FileInfo(x).Length) : i.Length;
                return new Found(f, k, k == FoundKind.FolderVault ? LatestChange(i.DirectoryName!) : i.LastWriteTime, size); })
            .ToList();
    }

    private static DateTime LatestChange(string folder)
    {
        try { return Directory.EnumerateFiles(folder).Select(File.GetLastWriteTime).DefaultIfEmpty(DateTime.MinValue).Max(); }
        catch { return DateTime.MinValue; }
    }

    /// <summary>
    /// Uses an existing vault (e.g. after a reinstall). Folder vaults and old single-file vaults on a USB drive are copied to
    /// <paramref name="copyTo"/> (a vault.key path) first, if given. Backups go through <see cref="VaultBackup.RestoreAsNewVault"/>.
    /// </summary>
    public static void UseExisting(string file, string? copyTo)
    {
        Lock();
        var kind = KindOf(file);
        if (kind == FoundKind.Backup) throw new InvalidOperationException("That's a backup – use Restore for it.");
        var target = file;
        if (copyTo != null)
        {
            var destFolder = Path.GetDirectoryName(copyTo)!;
            if (kind == FoundKind.FolderVault)
            {
                if (File.Exists(copyTo)) throw new InvalidOperationException("There's already a vault at " + destFolder);
                PrepareFolder(destFolder);
                CopyFolderVault(Path.GetDirectoryName(file)!, destFolder);
                target = copyTo;
            }
            else
            {
                var dest = Path.Combine(destFolder, LegacyFileName);
                if (File.Exists(dest)) throw new InvalidOperationException("There's already a vault file at " + dest);
                PrepareFolder(destFolder);
                VerifiedCopy(file, dest);
                target = dest;
            }
        }
        AppSettings.Current.VaultPath = target;
        AppSettings.Current.Save();
        if (kind == FoundKind.FolderVault) { RememberFolder(file); VaultLock.ApplyAll(Path.GetDirectoryName(target)!); }
        ActivityLog.Add("Vault", "Using existing vault at " + target);
    }

    private static void RememberFolder(string keyFile)
    {
        try
        {
            var id = VaultStore.ReadVaultId(File.ReadAllBytes(keyFile));
            if (id.Length == 16) File.WriteAllText(Path.Combine(KeyCopyDirEnsure(), Convert.ToHexString(id).ToLowerInvariant() + ".folder"), Path.GetDirectoryName(AppSettings.Current.VaultPath)!);
        }
        catch { }
    }

    /// <summary>Copies vault.key and every .pcx, each verified by SHA-256.</summary>
    private static void CopyFolderVault(string from, string to, Action<string>? progress = null)
    {
        var files = Directory.GetFiles(from, "*" + VaultStore.Ext).Append(Path.Combine(from, VaultStore.KeyFileName)).ToList();
        NeedSpace(to, files.Sum(f => new FileInfo(f).Length), "copy the vault");
        int i = 0;
        foreach (var f in files)
        {
            progress?.Invoke($"Copying {++i}/{files.Count}…");
            var dest = Path.Combine(to, Path.GetFileName(f));
            if (File.Exists(dest)) continue;
            VerifiedCopy(f, dest);
            VaultLock.Protect(dest);
        }
    }

    /// <summary>Moves the vault to another place. The old copy is removed only after the new one verifies.</summary>
    public static void MoveTo(string newKeyPath, Action<string>? progress = null) { lock (Busy) MoveToCore(newKeyPath, progress); }

    private static void MoveToCore(string newKeyPath, Action<string>? progress)
    {
        var newFolder = Path.GetDirectoryName(newKeyPath)!;
        if (string.Equals(Path.GetFullPath(VaultFolder).TrimEnd('\\'), Path.GetFullPath(newFolder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
        Lock();
        PrepareFolder(newFolder);
        if (IsFolderVault)
        {
            if (File.Exists(newKeyPath)) throw new InvalidOperationException("There's already a vault at " + newFolder);
            var old = VaultFolder;
            CopyFolderVault(old, newFolder, progress);
            AppSettings.Current.VaultPath = newKeyPath;
            AppSettings.Current.Save();
            RememberFolder(newKeyPath);
            VaultLock.ReleaseAll(old);
            foreach (var f in Directory.GetFiles(old, "*" + VaultStore.Ext).Append(Path.Combine(old, VaultStore.KeyFileName)))
                try { File.Delete(f); } catch { }
            try { if (!Directory.EnumerateFileSystemEntries(old).Any()) Directory.Delete(old); } catch { }
            VaultLock.ProtectFolder(newFolder);
        }
        else
        {
            var dest = Path.Combine(newFolder, LegacyFileName);
            if (File.Exists(dest)) throw new InvalidOperationException("There's already a vault file at " + dest);
            var old = ContainerPath;
            NeedSpace(newFolder, new FileInfo(old).Length, "move the vault");
            VerifiedCopy(old, dest);
            AppSettings.Current.VaultPath = dest;
            AppSettings.Current.Save();
            File.Delete(old);
        }
        ActivityLog.Add("Vault", "Vault moved to " + newFolder);
    }

    internal static void VerifiedCopy(string from, string to)
    {
        var tmp = to + ".tmp";
        File.Copy(from, tmp, overwrite: true);
        byte[] a, b;
        using (var f = File.OpenRead(from)) a = SHA256.HashData(f);
        using (var f = File.OpenRead(tmp)) b = SHA256.HashData(f);
        if (!a.SequenceEqual(b)) { File.Delete(tmp); throw new IOException("The copy didn't verify – nothing was changed."); }
        File.Move(tmp, to, overwrite: true);
    }

    /// <summary>The old single-file vault, locked or not, as a backup source (copied as it is).</summary>
    internal static void BackupLegacy(string dest)
    {
        if (_open is VaultContainer c) c.BackupTo(dest);
        else VerifiedCopy(ContainerPath, dest);
    }

    /// <summary>Recovery key (from inside the unlocked vault) for "Save recovery key to file".</summary>
    public static string? CurrentRecoveryKey => _open is { RecoveryKey.Length: > 0 } v ? v.RecoveryKey : null;

    public static void SaveRecoveryKeyFile(string file)
    {
        var key = CurrentRecoveryKey ?? throw new InvalidOperationException("Unlock the vault first.");
        var s = AppSettings.Current;
        File.WriteAllText(file,
$@"PC Optimizer – vault recovery key
Saved: {DateTime.Now:f}   Computer: {Environment.MachineName}

RECOVERY KEY:   {key}

Vault:          {Location}
Vault hotkey:   {s.HotkeyVault}  (shows / hides the Vault menu)

If you forget your password: press the vault hotkey → Vault → Forgot password? → Yes → type this key.
After reinstalling Windows: install PC Optimizer → Vault → Find my vault → unlock with your password or this key.

Anyone with this key can open your vault. Keep this file somewhere safe and offline (e.g. a USB stick in a drawer),
not on the same drive as the vault.
");
        ActivityLog.Add("Vault", "Recovery key saved to a file");
    }

    /// <summary>After unlocking on a new Windows install, email recovery can be switched back on from the key inside the vault.</summary>
    public static bool CanRestoreEmailRecovery => _open != null && _open.RecoveryKey.Length > 0 && StoredRecoveryKey() == null;

    public static void RestoreEmailRecovery()
    {
        if (_open == null || _open.RecoveryKey.Length == 0) return;
        AppSettings.Current.VaultRecoveryProtected = AppSettings.Protect(_open.RecoveryKey);
        AppSettings.Current.Save();
        ActivityLog.Add("Vault", "Email recovery turned on for this Windows install");
    }

    // ---------- guard rails ----------

    private static readonly string[] ForbiddenRoots =
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    };

    private static void CheckAllowed(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\');
        if (Path.GetPathRoot(full)!.TrimEnd('\\').Equals(full, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A whole drive can't be hidden.");
        foreach (var r in ForbiddenRoots.Where(r => !string.IsNullOrEmpty(r)))
            if (full.StartsWith(r, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"System folders ({r}) can't be hidden – programs would stop working.");
        var vaultDir = VaultFolder;
        if (!string.IsNullOrEmpty(vaultDir) && full.StartsWith(vaultDir, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The vault can't hide its own folder.");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        if (full.Equals(profile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Your whole user folder can't be hidden.");
    }

    private static void DeleteFileHard(string path)
    {
        var fi = new FileInfo(path);
        if (fi.IsReadOnly) fi.IsReadOnly = false;
        fi.Delete();
    }

    private static Action<long>? Percent(IProgress<string>? p, string verb, string name, long size) =>
        p == null || size < 32L << 20 ? null : done => p.Report($"{verb} {name}… {Math.Min(99, done * 100 / Math.Max(1, size))}%");

    // ---------- PC Optimizer's own encrypted records (e.g. the password manager's list) ----------

    /// <summary>Reads a record kept inside the vault (decrypted in memory only), or null if there isn't one.</summary>
    public static byte[]? ReadSpecial(string marker)
    {
        lock (Busy)
        {
            var e = Entries.Where(x => x.OriginalPath == marker && x.Files.Count > 0).OrderByDescending(x => x.AddedAt).FirstOrDefault();
            if (e == null) return null;
            using var ms = new MemoryStream();
            V.Extract(e.Files[0], ms);
            return ms.ToArray();
        }
    }

    /// <summary>Replaces a record inside the vault: the new copy is encrypted, verified and committed before the old one is removed.</summary>
    public static void WriteSpecial(string marker, byte[] data)
    {
        lock (Busy)
        {
            if (_open is not VaultStore st) throw new InvalidOperationException("Your vault is still in the old single-file format – unlock it on the Vault page once to upgrade it.");
            var old = Entries.Where(x => x.OriginalPath == marker).ToList();
            var entry = new VaultEntry { OriginalPath = marker };
            using (var src = new MemoryStream(data, writable: false))
                entry.Files.Add(st.StoreStream(src, data.Length, "", entry, null, null));
            st.Commit(entry);
            foreach (var o in old) st.Remove(o);
            Touch();
        }
    }

    // ---------- operations ----------

    public static VaultEntry AddFile(string path, IProgress<string>? progress = null) { lock (Busy) return AddFileCore(path, progress); }

    private static VaultEntry AddFileCore(string path, IProgress<string>? progress)
    {
        CheckAllowed(path);
        var name = Path.GetFileName(path);
        long size = new FileInfo(path).Length;
        NeedSpace(VaultFolder, size, "hide \"" + name + "\"");
        CheckFileLimit(VaultFolder, size, name);
        progress?.Report($"Encrypting {name}…");
        var entry = new VaultEntry { OriginalPath = Path.GetFullPath(path) };
        entry.Files.Add(V.Store(path, "", entry, Percent(progress, "Encrypting", name, size))); // encrypted + verified
        V.Commit(entry);                          // committed before the original goes away
        try { DeleteFileHard(path); }
        catch (Exception ex)
        {
            V.Remove(entry); // original couldn't be removed (open elsewhere): undo, so it isn't in two places
            throw new IOException($"\"{name}\" is in use by another program – close it and try again. ({ex.Message})");
        }
        Touch();
        ActivityLog.Add("Vault", "Hid and encrypted a file");
        return entry;
    }

    public static VaultEntry AddFolder(string folder, IProgress<string>? progress = null) { lock (Busy) return AddFolderCore(folder, progress); }

    private static VaultEntry AddFolderCore(string folder, IProgress<string>? progress)
    {
        CheckAllowed(folder);
        var root = Path.GetFullPath(folder).TrimEnd('\\');
        var entry = new VaultEntry { OriginalPath = root, IsFolder = true };
        var files = Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).ToList();
        NeedSpace(VaultFolder, files.Sum(f => new FileInfo(f).Length) + files.Count * 8192L, "hide this folder");
        foreach (var f in files) CheckFileLimit(VaultFolder, new FileInfo(f).Length, Path.GetFileName(f));
        try
        {
            int i = 0;
            foreach (var f in files)
            {
                var label = $"{++i}/{files.Count}: {Path.GetFileName(f)}";
                progress?.Report("Encrypting " + label);
                entry.Files.Add(V.Store(f, Path.GetRelativePath(root, f), entry, Percent(progress, "Encrypting", label, new FileInfo(f).Length)));
            }
        }
        catch
        {
            V.Discard(entry.Files); // originals untouched
            throw;
        }
        V.Commit(entry);
        var stuck = new List<string>();
        foreach (var f in files) { try { DeleteFileHard(f); } catch { stuck.Add(f); } }
        foreach (var d in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            try { Directory.Delete(d); } catch { }
        try { Directory.Delete(root); } catch { }
        Touch();
        ActivityLog.Add("Vault", $"Hid and encrypted a folder ({files.Count} files)");
        if (stuck.Count > 0)
            throw new IOException($"The folder is safely in the vault, but {stuck.Count} file(s) were in use and are still visible in the folder:\n" +
                                  string.Join("\n", stuck.Take(10)) + "\nClose the programs using them and delete those copies yourself.");
        return entry;
    }

    /// <summary>Decrypts an entry back to its original place (or a free name next to it) and removes it from the vault.</summary>
    public static string Restore(VaultEntry entry, IProgress<string>? progress = null) { lock (Busy) return RestoreCore(entry, progress); }

    private static string RestoreCore(VaultEntry entry, IProgress<string>? progress)
    {
        var opened = OpenedMap();
        if (opened.TryGetValue(entry.Id, out var openPath) && (File.Exists(openPath) || Directory.Exists(openPath)))
        {
            // it's already decrypted on disk: keep that copy and drop the vault copy
            V.Remove(entry);
            opened.Remove(entry.Id); SaveOpened(opened);
            Touch();
            ActivityLog.Add("Vault", "Restored an item from the vault");
            return openPath;
        }
        var target = FreeName(entry.OriginalPath, entry.IsFolder);
        ExtractTo(entry, target, progress);
        V.Remove(entry);
        if (opened.Remove(entry.Id)) SaveOpened(opened);
        if (_open is VaultContainer c && c.ShouldCompact)
        {
            progress?.Report("Reclaiming space…");
            _open = c.Compact();
        }
        Touch();
        ActivityLog.Add("Vault", "Restored an item from the vault");
        return target;
    }

    // ---------- unlock / lock single items (decrypted copy on disk, vault copy kept) ----------

    private const string OpenedMarker = "::opened::";

    /// <summary>Entry id → where its decrypted copy is.</summary>
    public static Dictionary<string, string> OpenedMap()
    {
        try
        {
            var d = ReadSpecial(OpenedMarker);
            return d == null ? new() : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(d) ?? new();
        }
        catch { return new(); }
    }

    private static void SaveOpened(Dictionary<string, string> map) =>
        WriteSpecial(OpenedMarker, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(map));

    /// <summary>The user's items, each marked with where it's unlocked (if it is).</summary>
    public static List<VaultEntry> ItemsWithState()
    {
        var map = _open is VaultStore ? OpenedMap() : new();
        var list = UserEntries;
        foreach (var e in list) e.OpenPath = map.TryGetValue(e.Id, out var p) ? p : "";
        return list;
    }

    /// <summary>Decrypts an item back to its place so you can use it; the encrypted copy stays in the vault. Lock puts it back.</summary>
    public static string UnlockItem(VaultEntry entry, IProgress<string>? progress = null)
    {
        lock (Busy)
        {
            if (_open is not VaultStore) throw new InvalidOperationException("Upgrade the vault first (unlock it once on the Vault page).");
            var map = OpenedMap();
            if (map.TryGetValue(entry.Id, out var already) && (File.Exists(already) || Directory.Exists(already))) return already;
            var target = FreeName(entry.OriginalPath, entry.IsFolder);
            ExtractTo(entry, target, progress);
            map[entry.Id] = target;
            SaveOpened(map);
            ActivityLog.Add("Vault", "Unlocked an item (decrypted copy on disk)");
            return target;
        }
    }

    /// <summary>Encrypts the unlocked copy again (with any changes you made) and removes it from disk.</summary>
    public static string LockItem(VaultEntry entry, IProgress<string>? progress = null)
    {
        lock (Busy)
        {
            var map = OpenedMap();
            if (!map.TryGetValue(entry.Id, out var path)) return "already locked";
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                map.Remove(entry.Id); SaveOpened(map);
                return $"the unlocked copy at {path} is gone (moved or deleted) – the vault copy is unchanged and stays locked";
            }
            _ = Directory.Exists(path) ? AddFolderCore(path, progress) : AddFileCore(path, progress);
            V.Remove(entry);           // the new copy is committed and verified before the old one goes
            map.Remove(entry.Id); SaveOpened(map);
            Touch();
            ActivityLog.Add("Vault", "Locked an item again");
            return "";
        }
    }

    private static void ExtractTo(VaultEntry entry, string target, IProgress<string>? progress)
    {
        var written = new List<string>();
        try
        {
            var targetRoot = Path.GetPathRoot(Path.GetFullPath(target))!;
            long total = entry.Files.Sum(f => f.Size);
            try
            {
                var free = new DriveInfo(targetRoot).AvailableFreeSpace;
                if (free < total + (16L << 20)) throw new IOException($"Not enough free space on {targetRoot} to restore this: needs {Helpers.Format.Bytes(total)}, {Helpers.Format.Bytes(free)} free.");
            }
            catch (IOException) { throw; } catch { }
            int i = 0;
            foreach (var vf in entry.Files)
            {
                var label = $"{++i}/{entry.Files.Count}";
                progress?.Report($"Decrypting {label}…");
                var dest = vf.RelativePath.Length == 0 ? target : Path.Combine(target, vf.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write))
                {
                    written.Add(dest);
                    V.Extract(vf, dst, Percent(progress, "Decrypting", label, vf.Size));
                }
            }
            if (entry.IsFolder) Directory.CreateDirectory(target); // keeps empty folders
        }
        catch
        {
            foreach (var w in written) { try { File.Delete(w); } catch { } } // vault copy stays intact
            throw;
        }
    }

    private static string FreeName(string path, bool folder)
    {
        bool Taken(string p) => File.Exists(p) || Directory.Exists(p);
        if (!Taken(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = folder ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
        var ext = folder ? "" : Path.GetExtension(path);
        for (int i = 1; ; i++)
        {
            var p = Path.Combine(dir, $"{name} (restored {i}){ext}");
            if (!Taken(p)) return p;
        }
    }

    /// <summary>For backups: the folder vault's own folder (whether or not it's unlocked).</summary>
    internal static VaultStore? OpenStore => _open as VaultStore;
}
