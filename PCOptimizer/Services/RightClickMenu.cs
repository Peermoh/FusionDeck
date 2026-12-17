using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace PCOptimizer.Services;

/// <summary>One entry of Explorer's right-click menu.</summary>
public class CtxEntry
{
    public string Kind { get; init; } = "";        // "Command" (shell verb) or "Extension" (shell extension / handler)
    public string Where { get; init; } = "";       // Files, Folders, Folder background, Drives, Desktop, Everything
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";      // command line or DLL
    public string Publisher { get; init; } = "";
    public bool IsWindows { get; init; }
    public bool Protected { get; init; }           // basic entries (Open, New, Open with…) that can't be switched off
    public bool ShiftOnly { get; init; }
    public string KeyPath { get; init; } = "";     // under HKEY_CLASSES_ROOT
    public string Clsid { get; init; } = "";
    public bool Enabled { get; set; }

    public string Title => Name + (ShiftOnly ? "  (Shift + right-click)" : "");
    public string Sub => $"{Where} · {(Kind == "Command" ? "command" : "shell extension")} · {(Publisher.Length > 0 ? Publisher : "unknown publisher")}"
                         + (Protected ? " · basic Windows entry (kept on)" : "");
    public string Tip => $"{Name}\n{Where}\n{Detail}\nHKEY_CLASSES_ROOT\\{KeyPath}" + (Clsid.Length > 0 ? $"\n{Clsid}" : "");
    public string State => Enabled ? "On" : "Off";
    public bool CanToggle => !Protected;
}

/// <summary>
/// Lists and switches Explorer's right-click entries the way Windows itself supports, so everything is reversible:
/// a command is hidden with a "LegacyDisable" value (deleting it brings it back) and a shell extension is
/// switched off by listing its CLSID under "Shell Extensions\Blocked" (removing it brings it back).
/// Nothing is ever deleted.
/// </summary>
public static class RightClickMenu
{
    private const string BlockedKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";
    private const string ClassicMenuKey = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";

    private static readonly (string Path, string Where)[] VerbRoots =
    {
        (@"*\shell", "Files"), (@"AllFilesystemObjects\shell", "Files and folders"), (@"Directory\shell", "Folders"),
        (@"Folder\shell", "Folders"), (@"Directory\Background\shell", "Folder background"), (@"DesktopBackground\Shell", "Desktop"),
        (@"Drive\shell", "Drives"),
    };

    private static readonly (string Path, string Where)[] HandlerRoots =
    {
        (@"*\shellex\ContextMenuHandlers", "Files"), (@"AllFilesystemObjects\shellex\ContextMenuHandlers", "Files and folders"),
        (@"Directory\shellex\ContextMenuHandlers", "Folders"), (@"Folder\shellex\ContextMenuHandlers", "Folders"),
        (@"Directory\Background\shellex\ContextMenuHandlers", "Folder background"), (@"DesktopBackground\shellex\ContextMenuHandlers", "Desktop"),
        (@"Drive\shellex\ContextMenuHandlers", "Drives"), (@"Directory\shellex\DragDropHandlers", "Folders (drag & drop)"),
    };

    /// <summary>Verbs that make Explorer unusable if hidden.</summary>
    private static readonly HashSet<string> ProtectedVerbs = new(StringComparer.OrdinalIgnoreCase)
        { "open", "opennewwindow", "opennewprocess", "opennewtab", "explore", "find", "runas", "properties" };

    /// <summary>"New", "Open with" and the like.</summary>
    private static readonly HashSet<string> ProtectedClsids = new(StringComparer.OrdinalIgnoreCase)
    {
        "{D969A300-E7FF-11d0-A93B-00A0C90F2719}", // New ▸ (folder, text document…)
        "{09799AFB-AD67-11d1-ABCD-00C04FC30936}", // Open with
        "{e82a2d71-5b2f-43a0-97b8-81be15854de8}", // Open with (Windows 10/11)
    };

    /// <summary>Windows 11 extras that live in app packages, so a registry scan doesn't see them by name.</summary>
    private static readonly (string Clsid, string Name, string Where)[] Win11Extras =
    {
        ("{9F156763-7844-4DC4-B2B1-901F640F5155}", "Open in Terminal", "Folders / folder background"),
        ("{CB3B0003-8088-4EDE-8769-8B354AB2FF8C}", "Ask Copilot", "Files"),
        ("{8AB635F8-9A67-4698-AB99-784AD929F3B4}", "Edit with Clipchamp", "Files (videos)"),
        ("{CA6CC9F1-867A-481E-951E-A28C5E4F01EA}", "Edit in Notepad", "Files"),
        ("{BFE0E2A4-C70C-4AD7-AC3D-10D1ECEBB5B4}", "Edit with Photos", "Files (pictures)"),
        ("{2430F218-B743-4FD6-97BF-5C76541B4AE9}", "Edit with Paint", "Files (pictures)"),
        ("{7AD84985-87B4-4a16-BE58-8B72A5B390F7}", "Cast to Device", "Files (media)"),
        ("{596AB062-B4D2-4215-9F74-E9109B0A8153}", "Restore previous versions", "Files and folders"),
        ("{09A47860-11B0-4DA5-AFA5-26D86198A780}", "Scan with Microsoft Defender", "Files and folders"),
        ("{f81e9010-6ea4-11ce-a7ff-00aa003ca9f6}", "Give access to", "Files and folders"),
        ("{3dad6c5d-2167-4cae-9914-f99e41c12cfa}", "Include in library", "Folders"),
        ("{e2bf9676-5f8f-435c-97eb-11607a5bedf7}", "Share", "Files"),
    };

    // ---------- reading ----------

    public static List<CtxEntry> Scan()
    {
        var list = new List<CtxEntry>();
        var blocked = BlockedSet();
        var seenClsid = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (root, where) in VerbRoots)
        {
            using var k = Registry.ClassesRoot.OpenSubKey(root);
            if (k == null) continue;
            foreach (var verb in k.GetSubKeyNames())
            {
                try
                {
                    using var v = k.OpenSubKey(verb);
                    if (v == null) continue;
                    if (verb.Equals("PCOptimizer", StringComparison.OrdinalIgnoreCase)) continue; // our own menu has its own card
                    var name = Clean(Resolve(v.GetValue("MUIVerb") as string) ?? Resolve(v.GetValue(null) as string) ?? verb);
                    using var cmd = v.OpenSubKey("command");
                    var command = cmd?.GetValue(null) as string ?? "";
                    var delegateClsid = cmd?.GetValue("DelegateExecute") as string ?? v.GetValue("ExplorerCommandHandler") as string ?? "";
                    var file = ExeFromCommand(command) ?? DllOf(delegateClsid);
                    var pub = Publisher(file);
                    list.Add(new CtxEntry
                    {
                        Kind = "Command", Where = where, Name = name.Length > 0 ? name : verb,
                        Detail = command.Length > 0 ? command : delegateClsid.Length > 0 ? "handler " + delegateClsid : "(built into Windows)",
                        Publisher = pub, IsWindows = IsMicrosoft(pub, file), Protected = ProtectedVerbs.Contains(verb),
                        ShiftOnly = v.GetValue("Extended") != null, KeyPath = $@"{root}\{verb}",
                        Enabled = v.GetValue("LegacyDisable") == null && v.GetValue("ProgrammaticAccessOnly") == null,
                    });
                }
                catch { }
            }
        }

        foreach (var (root, where) in HandlerRoots)
        {
            using var k = Registry.ClassesRoot.OpenSubKey(root);
            if (k == null) continue;
            foreach (var h in k.GetSubKeyNames())
            {
                try
                {
                    using var hk = k.OpenSubKey(h);
                    var raw = (hk?.GetValue(null) as string ?? "").Trim();
                    // old tools "disable" by putting dashes in front of the CLSID; show those as off
                    bool dashed = raw.StartsWith('-');
                    var clsid = Guid.TryParse(raw.TrimStart('-'), out var g) ? g.ToString("B") : Guid.TryParse(h, out g) ? g.ToString("B") : "";
                    if (clsid.Length == 0) continue;
                    seenClsid.Add(clsid);
                    var dll = DllOf(clsid);
                    var pub = Publisher(dll);
                    var name = Clean(ClsidName(clsid) ?? "");
                    if (name.Length == 0 || name.StartsWith('{')) name = h.StartsWith('{') ? (Path.GetFileNameWithoutExtension(dll) ?? h) : h;
                    list.Add(new CtxEntry
                    {
                        Kind = "Extension", Where = where, Name = name, Detail = dll ?? "(no file registered)",
                        Publisher = pub, IsWindows = IsMicrosoft(pub, dll), Protected = ProtectedClsids.Contains(clsid),
                        KeyPath = $@"{root}\{h}", Clsid = clsid, Enabled = !dashed && !blocked.Contains(clsid),
                    });
                }
                catch { }
            }
        }

        foreach (var (clsid, name, where) in Win11Extras)
        {
            var c = Guid.Parse(clsid).ToString("B");
            if (seenClsid.Contains(c) || !ClsidExists(c)) continue;
            list.Add(new CtxEntry
            {
                Kind = "Extension", Where = where, Name = name, Detail = "Windows 11 app extension", Publisher = "Microsoft",
                IsWindows = true, Clsid = c, KeyPath = @"PackagedCom\ClassIndex\" + c, Enabled = !blocked.Contains(c),
            });
        }

        return list
            .OrderBy(e => e.IsWindows).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(e => e.Where)
            .ToList();
    }

    // ---------- switching ----------

    public static string SetEnabled(CtxEntry e, bool on)
    {
        if (e.Protected) return $"\"{e.Name}\" is a basic Windows entry and stays on.";
        try
        {
            if (e.Kind == "Command")
            {
                using var k = Registry.ClassesRoot.OpenSubKey(e.KeyPath, writable: true) ?? throw new InvalidOperationException("The entry is gone.");
                if (on) { k.DeleteValue("LegacyDisable", false); k.DeleteValue("ProgrammaticAccessOnly", false); }
                else k.SetValue("LegacyDisable", "", RegistryValueKind.String);
            }
            else
            {
                if (on)
                {
                    foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
                    {
                        using var b = hive.OpenSubKey(BlockedKey, writable: true);
                        foreach (var n in b?.GetValueNames().Where(n => n.Equals(e.Clsid, StringComparison.OrdinalIgnoreCase)).ToList() ?? new())
                            b!.DeleteValue(n, false);
                    }
                    // undo the old "dash" trick too
                    using var hk = Registry.ClassesRoot.OpenSubKey(e.KeyPath, writable: true);
                    if (hk?.GetValue(null) is string raw && raw.StartsWith('-')) hk.SetValue(null, raw.TrimStart('-'));
                }
                else
                {
                    using var b = Registry.LocalMachine.CreateSubKey(BlockedKey, writable: true);
                    b.SetValue(e.Clsid, e.Name, RegistryValueKind.String);
                }
            }
            e.Enabled = on;
            ActivityLog.Add("Context menu", $"{(on ? "Turned on" : "Turned off")}: {e.Name} ({e.Where})");
            return $"{(on ? "Turned on" : "Turned off")} \"{e.Name}\". New Explorer windows show the change (or press Restart Explorer).";
        }
        catch (Exception ex) { return $"Couldn't change \"{e.Name}\": {ex.Message}"; }
    }

    // ---------- Windows 11 classic menu ----------

    /// <summary>On Windows 11, shows the full classic menu straight away instead of the short one + "Show more options".</summary>
    public static bool ClassicMenu
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(ClassicMenuKey + @"\InprocServer32"); return k != null; }
        set
        {
            if (value)
            {
                using var k = Registry.CurrentUser.CreateSubKey(ClassicMenuKey + @"\InprocServer32");
                k.SetValue(null, "", RegistryValueKind.String);
            }
            else Registry.CurrentUser.DeleteSubKeyTree(ClassicMenuKey, false);
            ActivityLog.Add("Context menu", value ? "Classic right-click menu on" : "Windows 11 right-click menu back");
        }
    }

    public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    // ---------- Restart Explorer (as the normal user, via Restart Manager) ----------

    public static async Task<string> RestartExplorerAsync()
    {
        return await Task.Run(() =>
        {
            var explorers = Process.GetProcessesByName("explorer");
            if (explorers.Length == 0) return "Explorer isn't running.";
            try
            {
                if (RmStartSession(out uint session, 0, Guid.NewGuid().ToString()) != 0) throw new InvalidOperationException();
                try
                {
                    var procs = explorers.Select(p => new RM_UNIQUE_PROCESS { dwProcessId = p.Id, ProcessStartTime = ToFileTime(p.StartTime) }).ToArray();
                    if (RmRegisterResources(session, 0, null, (uint)procs.Length, procs, 0, null) != 0) throw new InvalidOperationException();
                    if (RmShutdown(session, 1 /* force */, IntPtr.Zero) != 0) throw new InvalidOperationException();
                    RmRestart(session, 0, IntPtr.Zero);
                }
                finally { RmEndSession(session); }
                ActivityLog.Add("Context menu", "Explorer restarted");
                return "Explorer restarted – the taskbar and open folders come back in a moment.";
            }
            catch
            {
                // Windows restarts the shell by itself when it ends (AutoRestartShell)
                foreach (var p in explorers) { try { p.Kill(); } catch { } }
                return "Explorer restarted.";
            }
            finally { foreach (var p in explorers) p.Dispose(); }
        });
    }

    private static System.Runtime.InteropServices.ComTypes.FILETIME ToFileTime(DateTime t)
    {
        long ft = t.ToFileTime();
        return new System.Runtime.InteropServices.ComTypes.FILETIME { dwLowDateTime = (int)(ft & 0xFFFFFFFF), dwHighDateTime = (int)(ft >> 32) };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS { public int dwProcessId; public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime; }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);
    [DllImport("rstrtmgr.dll")] private static extern int RmEndSession(uint pSessionHandle);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[]? rgsFilenames, uint nApplications, RM_UNIQUE_PROCESS[] rgApplications, uint nServices, string[]? rgsServiceNames);
    [DllImport("rstrtmgr.dll")] private static extern int RmShutdown(uint pSessionHandle, uint lActionFlags, IntPtr fnStatus);
    [DllImport("rstrtmgr.dll")] private static extern int RmRestart(uint pSessionHandle, int dwRestartFlags, IntPtr fnStatus);

    // ---------- helpers ----------

    private static HashSet<string> BlockedSet()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            using var b = hive.OpenSubKey(BlockedKey);
            foreach (var n in b?.GetValueNames() ?? Array.Empty<string>())
                if (Guid.TryParse(n, out var g)) set.Add(g.ToString("B"));
        }
        return set;
    }

    private static bool ClsidExists(string clsid)
    {
        using var a = Registry.ClassesRoot.OpenSubKey(@"CLSID\" + clsid);
        if (a != null) return true;
        using var b = Registry.ClassesRoot.OpenSubKey(@"PackagedCom\ClassIndex\" + clsid);
        return b != null;
    }

    private static string? ClsidName(string clsid)
    {
        using var k = Registry.ClassesRoot.OpenSubKey(@"CLSID\" + clsid);
        return Resolve(k?.GetValue("LocalizedString") as string) ?? Resolve(k?.GetValue(null) as string);
    }

    private static string? DllOf(string clsid)
    {
        if (clsid.Length == 0) return null;
        using var k = Registry.ClassesRoot.OpenSubKey($@"CLSID\{clsid}\InprocServer32") ?? Registry.ClassesRoot.OpenSubKey($@"CLSID\{clsid}\LocalServer32");
        var v = k?.GetValue(null) as string;
        return string.IsNullOrWhiteSpace(v) ? null : ExeFromCommand(v) ?? Environment.ExpandEnvironmentVariables(v.Trim('"'));
    }

    private static string? ExeFromCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (c.StartsWith('"')) { int end = c.IndexOf('"', 1); return end > 1 ? c[1..end] : null; }
        foreach (var ext in new[] { ".exe", ".dll" })
        {
            int i = c.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
            if (i > 0) return c[..(i + ext.Length)];
        }
        return c.Split(' ')[0];
    }

    private static string Publisher(string? file)
    {
        try
        {
            if (string.IsNullOrEmpty(file)) return "";
            var f = file;
            if (!Path.IsPathRooted(f)) f = Path.Combine(Environment.SystemDirectory, f);
            return File.Exists(f) ? (FileVersionInfo.GetVersionInfo(f).CompanyName ?? "").Trim() : "";
        }
        catch { return ""; }
    }

    private static bool IsMicrosoft(string publisher, string? file) =>
        publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)
        || (file != null && file.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase) && publisher.Length == 0);

    /// <summary>Turns "@shell32.dll,-8506" style names into text.</summary>
    private static string? Resolve(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (!s.StartsWith('@')) return s;
        var sb = new StringBuilder(512);
        return SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : null;
    }

    private static string Clean(string s) => s.Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&").Trim();

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string pszSource, StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvReserved);
}
