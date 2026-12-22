using System.IO;
using System.Windows;
using System.Windows.Threading;
using PCOptimizer.Helpers;
using PCOptimizer.Services;
using PCOptimizer.Windows;
using Forms = System.Windows.Forms;

namespace PCOptimizer;

/// <summary>Requests from the "FusionDeck" right-click menu (see <see cref="ShellMenu"/>).</summary>
public partial class App
{
    private readonly Dictionary<string, List<string>> _ctxPending = new();
    private DispatcherTimer? _ctxTimer;

    /// <summary>Shows a small message from the tray.</summary>
    public void Notify(string title, string text, bool warn = false) =>
        _tray?.ShowBalloonTip(5000, title, text, warn ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);

    /// <summary>Explorer starts one copy per selected item, so requests are gathered for a moment and handled together.</summary>
    public void HandleCtx(string action, string path)
    {
        if (action is "ping") return;
        if (action is "show" or "open") { ShowMainWindow(); return; }
        if (!_ctxPending.TryGetValue(action, out var list)) _ctxPending[action] = list = new();
        if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
        _ctxTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _ctxTimer.Stop();
        _ctxTimer.Tick -= CtxTick;
        _ctxTimer.Tick += CtxTick;
        _ctxTimer.Start();
    }

    private async void CtxTick(object? sender, EventArgs e)
    {
        _ctxTimer!.Stop();
        var batch = _ctxPending.ToList();
        _ctxPending.Clear();
        foreach (var (action, paths) in batch)
        {
            try { await RunCtx(action, paths); }
            catch (Exception ex) { Notify("FusionDeck", $"{action}: {ex.Message}", true); ActivityLog.Add("Context menu", $"{action}: {ex.Message}"); }
        }
    }

    /// <summary>A window to own message boxes, so they appear in front of Explorer even when FusionDeck is in the tray.</summary>
    private static Window Front()
    {
        var w = new Window
        {
            Width = 0, Height = 0, WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true,
            AllowsTransparency = true, Background = System.Windows.Media.Brushes.Transparent, Left = SystemParameters.WorkArea.Width / 2, Top = SystemParameters.WorkArea.Height / 3,
        };
        w.Show();
        w.Activate();
        return w;
    }

    private static MessageBoxResult Ask(string text, string title, MessageBoxButton b = MessageBoxButton.YesNo, MessageBoxImage i = MessageBoxImage.Question)
    {
        var w = Front();
        try { return SkinDialog.Show(w, text, title, b, i); } finally { w.Close(); }
    }

    private static string Names(List<string> paths) =>
        string.Join("\n", paths.Take(8).Select(p => "• " + p)) + (paths.Count > 8 ? $"\n… and {paths.Count - 8} more" : "");

    private async Task RunCtx(string action, List<string> raw)
    {
        var paths = raw.Where(p => p.Length > 0 && (File.Exists(p) || Directory.Exists(p))).ToList();
        switch (action)
        {
            case "shred":
            {
                var files = paths.Where(File.Exists).ToList();
                if (files.Count == 0) { Notify("Shred", "Only files can be shredded (not folders)."); return; }
                if (Ask($"Shred {files.Count} file(s)?\n\n{Names(files)}\n\nEach file is overwritten with random data and deleted. It does NOT go to the Recycle Bin and can't be recovered.",
                        "Shred – FusionDeck", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                var results = await Task.Run(() => files.Select(PrivacyService.Shred).ToList());
                int ok = results.Count(r => r.StartsWith("Shredded"));
                Notify("Shred", ok == files.Count ? $"Shredded {ok} file(s)." : $"Shredded {ok} of {files.Count}. {results.FirstOrDefault(r => !r.StartsWith("Shredded"))}", ok != files.Count);
                break;
            }
            case "vault":
            {
                if (paths.Count == 0) return;
                if (!VaultService.Exists)
                {
                    if (Ask("You don't have a vault yet. Open FusionDeck to create one?", "Vault") == MessageBoxResult.Yes) { ShowMainWindow(); Jump.To(FeatureIndex.ByTitle("Vault") ?? FeatureIndex.All[0]); }
                    return;
                }
                bool unlockedHere = false;
                if (!VaultService.IsUnlocked)
                {
                    var w = Front();
                    string? pw;
                    try { pw = InputDialog.Ask(w, "Vault", $"Vault password – to add {paths.Count} item(s):", InputDialog.Kind.Password, topmost: true); }
                    finally { w.Close(); }
                    if (string.IsNullOrEmpty(pw)) return;
                    if (!await Task.Run(() => VaultService.Unlock(pw))) { Ask("Wrong vault password.", "Vault", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                    unlockedHere = true;
                }
                int added = 0; string? err = null;
                foreach (var p in paths)
                {
                    try { await Task.Run(() => { if (Directory.Exists(p)) VaultService.AddFolder(p); else VaultService.AddFile(p); }); added++; }
                    catch (Exception ex) { err ??= $"{Path.GetFileName(p)}: {ex.Message}"; }
                }
                if (unlockedHere) VaultService.Lock();
                Notify("Vault", $"Added {added} item(s) to the vault." + (err != null ? " Problem: " + err : " The originals are still where they were – delete them if you only want the vault copy."), err != null);
                break;
            }
            case "hash":
                foreach (var f in paths.Where(File.Exists).Take(10))
                {
                    var hash = await Task.Run(() => ShellMenu.Sha256(f));
                    if (Ask($"{Path.GetFileName(f)}\n{Format.Bytes(new FileInfo(f).Length)}\n\nSHA-256:\n{hash}\n\nCopy the hash to the clipboard?", "File hash – FusionDeck",
                            MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                        try { Clipboard.SetText(hash); } catch { }
                }
                break;
            case "scan":
            {
                var mp = ShellMenu.DefenderExe();
                if (mp == null) { Notify("Virus scan", "Microsoft Defender isn't available on this PC (another antivirus may have replaced it).", true); return; }
                foreach (var p in paths)
                {
                    Notify("Virus scan", $"Scanning {Path.GetFileName(p.TrimEnd('\\'))} with Microsoft Defender…");
                    var r = await ProcessRunner.RunAsync(mp, $"-Scan -ScanType 3 -File \"{p.TrimEnd('\\')}\"", 60 * 60_000);
                    ActivityLog.Add("Context menu", $"Defender scan of {p}: exit {r.ExitCode}");
                    if (r.ExitCode == 0) Notify("Virus scan", $"✔ No threats found in {Path.GetFileName(p.TrimEnd('\\'))}.");
                    else if (r.ExitCode == 2) Ask($"Microsoft Defender found a threat in:\n{p}\n\nIt has dealt with it as set in Windows Security. See Windows Security → Virus & threat protection → Protection history.",
                        "Virus scan", MessageBoxButton.OK, MessageBoxImage.Warning);
                    else Notify("Virus scan", $"The scan didn't finish (code {r.ExitCode}). Try Windows Security → Virus & threat protection.", true);
                }
                break;
            }
            case "block":
            case "allow":
            {
                bool allow = action == "allow";
                var exes = paths.Where(p => File.Exists(p) && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToList();
                if (exes.Count == 0) return;
                if (Ask($"{(allow ? "Allow" : "Block")} internet access for:\n\n{Names(exes)}\n\n{(allow ? "It will be able to connect again." : "It won't be able to connect to the internet or the local network until you allow it again (App Firewall page or this menu).")}",
                        "App Firewall – FusionDeck") != MessageBoxResult.Yes) return;
                int ok = 0;
                foreach (var exe in exes)
                {
                    var app = AppSettings.Current.NetApps.FirstOrDefault(a => a.Path.Equals(exe, StringComparison.OrdinalIgnoreCase));
                    if (app == null)
                    {
                        app = new NetApp { Path = exe, Name = Path.GetFileNameWithoutExtension(exe), IsWindows = NetworkGuard.IsWindowsProgram(exe) };
                        AppSettings.Current.NetApps.Add(app);
                    }
                    if (await NetworkGuard.DecideAsync(app, allow, remember: true)) ok++;
                }
                Notify("App Firewall", $"{(allow ? "Allowed" : "Blocked")} {ok} of {exes.Count} program(s).", ok != exes.Count);
                break;
            }
            case "clean":
            {
                var cats = JunkCleaner.BuildCategories().Where(c =>
                    c.Name is "User temporary files" or "Windows temporary files" or "Error reports" or "DirectX / GPU shader cache").ToList();
                await Task.Run(() => cats.ForEach(c => JunkCleaner.Scan(c, true))); // with a file list: only these files can be deleted
                long size = cats.Sum(c => c.SizeBytes);
                if (size == 0) { Notify("Quick clean", "Nothing to clean."); return; }
                if (Ask($"Quick clean will delete {Format.Bytes(size)} of temporary files and caches.\nContinue?", "Quick clean – FusionDeck") != MessageBoxResult.Yes) return;
                // exactly the files counted above; files that appeared after the question are left alone
                var plan = cats.Select(c => (c, only: (IReadOnlyList<ScanEntry>)(c.Preview ?? new()).ToList())).ToList();
                var freed = (await Task.Run(() => plan.Select(x => JunkCleaner.Clean(x.c, x.only)).ToList())).Sum(r => r.BytesFreed);
                ActivityLog.Add("Context menu", $"Quick clean freed {Format.Bytes(freed)}");
                Notify("Quick clean", $"Freed {Format.Bytes(freed)}.");
                break;
            }
            case "dns":
                await NetworkService.FlushDnsAsync();
                Notify("FusionDeck", "DNS cache flushed.");
                break;
            case "gadget":
                SetGadgetVisible(!GadgetVisible);
                break;
            case "explorer":
                Notify("FusionDeck", await RightClickMenu.RestartExplorerAsync());
                break;
        }
    }
}
