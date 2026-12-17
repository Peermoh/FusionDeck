using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace PCOptimizer.Services;

/// <summary>
/// The optional "PC Optimizer" submenu in Explorer's right-click menu.
/// Explorer starts PC Optimizer.exe with "--ctx action path" as the normal user. That copy does not ask for
/// administrator rights: it hands the request over a pipe to the PC Optimizer already running in the tray
/// (or, if none is running, starts it once with the usual Windows permission prompt). Anything that deletes,
/// blocks or changes something still asks you in PC Optimizer's own window first.
/// </summary>
public static class ShellMenu
{
    public sealed record Item(string Id, string Text, string Glyph, string Help);

    /// <summary>What can be added (Settings: ShellMenuItems holds the ones that are on).</summary>
    public static readonly Item[] All =
    {
        new("shred", "Shred (delete for good)", "shell32.dll,31", "Files: overwrite and delete – can't be undone (asks first)"),
        new("vault", "Add to vault", "imageres.dll,59", "Files and folders: encrypt into your vault (asks for the vault password)"),
        new("hash", "Check file hash (SHA-256)", "imageres.dll,102", "Files: show the SHA-256 checksum to compare with a download page"),
        new("scan", "Scan with Microsoft Defender", "imageres.dll,101", "Files and folders: virus scan with the built-in antivirus"),
        new("net", "Block / allow internet access", "imageres.dll,20", "Programs (.exe): add a firewall rule (asks first)"),
        new("clean", "Quick clean", "imageres.dll,54", "Desktop / folder background: temp files and caches (asks first)"),
        new("dns", "Flush DNS", "imageres.dll,170", "Desktop / folder background: fixes 'site can't be reached' after DNS changes"),
        new("gadget", "Show / hide gadget", "imageres.dll,104", "Desktop / folder background"),
        new("explorer", "Restart Explorer", "imageres.dll,4", "Desktop / folder background: fixes a stuck taskbar or menu"),
        new("open", "Open PC Optimizer", "", "Desktop / folder background"),
    };

    private const string Classes = @"Software\Classes\";
    private static readonly string[] OurKeys =
    {
        @"*\shell\PCOptimizer", @"Directory\shell\PCOptimizer", @"Directory\Background\shell\PCOptimizer",
        @"DesktopBackground\Shell\PCOptimizer", @"exefile\shell\PCOptimizerNet",
    };

    public static bool IsInstalled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Classes + OurKeys[0]); using var b = Registry.CurrentUser.OpenSubKey(Classes + OurKeys[2]); return k != null || b != null; }
    }

    /// <summary>Writes (or rewrites) the submenu for the current user with the chosen items.</summary>
    public static string Install(IReadOnlyCollection<string> ids)
    {
        try
        {
            Remove(log: false);
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Can't find PC Optimizer.exe.");
            string Cmd(string action, string arg) => $"\"{exe}\" --ctx {action}" + (arg.Length > 0 ? $" \"{arg}\"" : "");
            bool On(string id) => ids.Contains(id);

            var files = new List<(string id, string text, string icon, string cmd)>();
            if (On("hash")) files.Add(("1hash", "Check file hash (SHA-256)", "imageres.dll,102", Cmd("hash", "%1")));
            if (On("scan")) files.Add(("2scan", "Scan with Microsoft Defender", "imageres.dll,101", Cmd("scan", "%1")));
            if (On("vault")) files.Add(("3vault", "Add to vault", "imageres.dll,59", Cmd("vault", "%1")));
            if (On("shred")) files.Add(("4shred", "Shred (delete for good)…", "shell32.dll,31", Cmd("shred", "%1")));
            Cascade(@"*\shell\PCOptimizer", exe, files);

            var folders = new List<(string, string, string, string)>();
            if (On("scan")) folders.Add(("2scan", "Scan with Microsoft Defender", "imageres.dll,101", Cmd("scan", "%1")));
            if (On("vault")) folders.Add(("3vault", "Add folder to vault", "imageres.dll,59", Cmd("vault", "%1")));
            Cascade(@"Directory\shell\PCOptimizer", exe, folders);

            var bg = new List<(string, string, string, string)>();
            if (On("clean")) bg.Add(("1clean", "Quick clean…", "imageres.dll,54", Cmd("clean", "")));
            if (On("dns")) bg.Add(("2dns", "Flush DNS", "imageres.dll,170", Cmd("dns", "")));
            if (On("gadget")) bg.Add(("3gadget", "Show / hide gadget", "imageres.dll,104", Cmd("gadget", "")));
            if (On("explorer")) bg.Add(("4explorer", "Restart Explorer", "imageres.dll,4", Cmd("explorer", "")));
            if (On("open")) bg.Add(("9open", "Open PC Optimizer", exe + ",0", Cmd("open", "")));
            Cascade(@"Directory\Background\shell\PCOptimizer", exe, bg);
            Cascade(@"DesktopBackground\Shell\PCOptimizer", exe, bg);

            if (On("net"))
            {
                var net = new List<(string, string, string, string)>
                {
                    ("1block", "Block internet access…", "imageres.dll,100", Cmd("block", "%1")),
                    ("2allow", "Allow internet access…", "imageres.dll,101", Cmd("allow", "%1")),
                };
                Cascade(@"exefile\shell\PCOptimizerNet", exe, net, "Internet access (PC Optimizer)");
            }
            ActivityLog.Add("Context menu", "PC Optimizer right-click menu added: " + string.Join(", ", ids));
            return "Added. Right-click a file, folder or an empty spot on the desktop to see it"
                   + (RightClickMenu.IsWindows11 && !RightClickMenu.ClassicMenu ? " – on Windows 11 it's under \"Show more options\" (or tick \"Classic right-click menu\")." : ".");
        }
        catch (Exception ex) { return "Couldn't add the menu: " + ex.Message; }
    }

    private static void Cascade(string key, string exe, List<(string id, string text, string icon, string cmd)> items, string title = "PC Optimizer")
    {
        if (items.Count == 0) return;
        using var root = Registry.CurrentUser.CreateSubKey(Classes + key);
        root.SetValue("MUIVerb", title);
        root.SetValue("Icon", exe + ",0");
        root.SetValue("SubCommands", "");
        foreach (var (id, text, icon, cmd) in items)
        {
            using var v = root.CreateSubKey(@"shell\" + id);
            v.SetValue("MUIVerb", text);
            using var c = v.CreateSubKey("command");
            c.SetValue(null, cmd);
        }
    }

    public static string Remove(bool log = true)
    {
        foreach (var k in OurKeys)
            try { Registry.CurrentUser.DeleteSubKeyTree(Classes + k, false); } catch { }
        if (log) ActivityLog.Add("Context menu", "PC Optimizer right-click menu removed");
        return "Removed the PC Optimizer right-click menu.";
    }

    /// <summary>After an update/move, point the menu at the current exe.</summary>
    public static void Refresh()
    {
        if (AppSettings.Current.ShellMenuOn) Install(AppSettings.Current.ShellMenuItems);
    }

    // ---------- the hand-over pipe ----------

    private static string PipeName => "PCOptimizer-Ctx-" + System.Diagnostics.Process.GetCurrentProcess().SessionId;

    public static bool IsElevated
    {
        get { using var id = WindowsIdentity.GetCurrent(); return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
    }

    /// <summary>Client side (any copy): hands a request to the running PC Optimizer. False if none is listening.</summary>
    public static bool Send(string action, string path)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            pipe.Connect(1500);
            var bytes = Encoding.UTF8.GetBytes(action + "\t" + path + "\n");
            pipe.Write(bytes, 0, bytes.Length);
            pipe.Flush();
            return true;
        }
        catch { return false; }
    }

    /// <summary>Server side (the elevated app): receives requests and passes them to <paramref name="handle"/> on the UI thread.</summary>
    public static void Listen(Action<string, string> handle)
    {
        new Thread(() =>
        {
            int failures = 0;
            while (failures < 20)
            {
                try
                {
                    using var pipe = NewServer();
                    pipe.WaitForConnection();
                    var buf = new byte[8192];
                    int n = 0, r;
                    while (n < buf.Length && (r = pipe.Read(buf, n, buf.Length - n)) > 0) { n += r; if (buf[n - 1] == '\n') break; }
                    var line = Encoding.UTF8.GetString(buf, 0, n).Trim('\r', '\n');
                    int tab = line.IndexOf('\t');
                    if (tab <= 0) continue;
                    var action = line[..tab];
                    var path = line[(tab + 1)..];
                    if (!Actions.Contains(action) || path.Length > 1024) continue;
                    Application.Current.Dispatcher.BeginInvoke(() => handle(action, path));
                    failures = 0;
                }
                catch { failures++; Thread.Sleep(500); }
            }
        }) { IsBackground = true, Name = "ShellMenu" }.Start();
    }

    public static readonly HashSet<string> Actions = new() { "ping", "show", "open", "shred", "vault", "hash", "scan", "block", "allow", "clean", "dns", "gadget", "explorer" };

    private static NamedPipeServerStream NewServer()
    {
        // only this user (and admins) may talk to it; the medium label lets the non-elevated copy reach the elevated app
        var user = WindowsIdentity.GetCurrent().User!.Value;
        PipeSecurity Sec(bool label)
        {
            var ps = new PipeSecurity();
            ps.SetSecurityDescriptorSddlForm($"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;0x12019b;;;{user})" + (label ? "S:(ML;;NW;;;ME)" : ""));
            return ps;
        }
        try { return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.In, 4, PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, Sec(true)); }
        catch { return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.In, 4, PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, Sec(false)); }
    }

    // ---------- small helpers for the actions ----------

    public static string Sha256(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    public static string? DefenderExe()
    {
        var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
        return File.Exists(p) ? p : null;
    }
}
