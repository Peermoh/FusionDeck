using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace PCOptimizer.Services;

/// <summary>
/// Windows side of the folder vault's files:
///  • hidden or visible in File Explorer (the user's choice, Vault page),
///  • the delete lock: a "deny Delete / overwrite" rule for Everyone on every vault file, so dragging the folder
///    to the Recycle Bin or a stray script can't destroy it. PC Optimizer takes the rule off only for its own
///    changes. NTFS only (USB sticks with FAT32/exFAT have no permissions).
/// The lock stops accidents and ordinary programs, not an administrator who deliberately takes ownership –
/// that's what backups are for.
/// </summary>
public static class VaultLock
{
    private static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);
    private const FileSystemRights FileDeny = FileSystemRights.Delete | FileSystemRights.WriteData | FileSystemRights.AppendData;
    private const FileSystemRights DirDeny = FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles;

    public static void Install()
    {
        VaultStore.AfterWrite = Protect;
        VaultStore.BeforeDelete = Release;
    }

    private static bool Windows => OperatingSystem.IsWindows();

    public static bool IsNtfs(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    /// <summary>Applies the user's hidden/visible choice and the delete lock to one vault file.</summary>
    public static void Protect(string file)
    {
        if (!Windows || !File.Exists(file)) return;
        try
        {
            var fi = new FileInfo(file);
            fi.Attributes = AppSettings.Current.VaultHideFiles ? FileAttributes.Hidden | FileAttributes.System : FileAttributes.Archive;
            if (!AppSettings.Current.VaultDeleteLock || !IsNtfs(file)) return;
            var sec = fi.GetAccessControl();
            sec.AddAccessRule(new FileSystemAccessRule(Everyone, FileDeny, AccessControlType.Deny));
            fi.SetAccessControl(sec);
        }
        catch (Exception ex) { ActivityLog.Add("Vault", "Couldn't protect a vault file: " + ex.Message); }
    }

    /// <summary>Takes the delete lock off one file, just before PC Optimizer itself replaces or removes it.</summary>
    public static void Release(string file)
    {
        if (!Windows || !File.Exists(file)) return;
        try
        {
            var fi = new FileInfo(file);
            var sec = fi.GetAccessControl();
            if (sec.RemoveAccessRule(new FileSystemAccessRule(Everyone, FileDeny, AccessControlType.Deny)))
                fi.SetAccessControl(sec);
            if ((fi.Attributes & FileAttributes.ReadOnly) != 0) fi.Attributes &= ~FileAttributes.ReadOnly;
        }
        catch { /* the delete that follows reports the real problem */ }
    }

    /// <summary>The folder itself: hidden or visible, and "deny delete" so it can't be removed as a whole.</summary>
    public static void ProtectFolder(string folder)
    {
        if (!Windows || !Directory.Exists(folder)) return;
        try
        {
            var di = new DirectoryInfo(folder);
            if (AppSettings.Current.VaultHideFiles) di.Attributes |= FileAttributes.Hidden | FileAttributes.System;
            else di.Attributes &= ~(FileAttributes.Hidden | FileAttributes.System);
            if (!IsNtfs(folder)) return;
            var sec = di.GetAccessControl();
            var rule = new FileSystemAccessRule(Everyone, DirDeny, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
            if (AppSettings.Current.VaultDeleteLock) sec.AddAccessRule(rule); else sec.RemoveAccessRule(rule);
            di.SetAccessControl(sec);
        }
        catch (Exception ex) { ActivityLog.Add("Vault", "Couldn't protect the vault folder: " + ex.Message); }
    }

    public static void ReleaseFolder(string folder)
    {
        if (!Windows || !Directory.Exists(folder)) return;
        try
        {
            var di = new DirectoryInfo(folder);
            var sec = di.GetAccessControl();
            if (sec.RemoveAccessRule(new FileSystemAccessRule(Everyone, DirDeny, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny)))
                di.SetAccessControl(sec);
        }
        catch { }
    }

    /// <summary>Re-applies the current settings to the whole vault folder (after the user changes them).</summary>
    public static void ApplyAll(string folder)
    {
        if (!Windows || !Directory.Exists(folder)) return;
        foreach (var f in Directory.EnumerateFiles(folder, "*" + VaultStore.Ext).Append(Path.Combine(folder, VaultStore.KeyFileName)))
        {
            Release(f);
            Protect(f);
        }
        ProtectFolder(folder);
    }

    /// <summary>Takes every lock off (before moving the vault, or when the user turns the lock off).</summary>
    public static void ReleaseAll(string folder)
    {
        if (!Windows || !Directory.Exists(folder)) return;
        ReleaseFolder(folder);
        foreach (var f in Directory.EnumerateFiles(folder)) Release(f);
    }
}
