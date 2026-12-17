using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PCOptimizer.Services;

namespace PCOptimizer.Windows;

public partial class BrowserExtensionWindow : Window
{
    private sealed record PairRow(string Name, string Hash);
    public sealed record StatusRow(string Browser, string Line, System.Windows.Media.Brush Color);
    private readonly System.Windows.Threading.DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(5) };

    public BrowserExtensionWindow()
    {
        InitializeComponent();
        BrowserBridge.PairingsChanged += OnPairings;
        BrowserBridge.Seen += OnPairings;
        _poll.Tick += (_, _) => ShowStatus(); // notices "Load unpacked" / switching it on or off in the browser
        _poll.Start();
        Closed += (_, _) => { BrowserBridge.PairingsChanged -= OnPairings; BrowserBridge.Seen -= OnPairings; _poll.Stop(); };
        Refresh();
    }

    private void OnPairings() => Dispatcher.BeginInvoke(Refresh);

    private void Refresh()
    {
        bool ok = BrowserBridge.IsInstalled;
        SetupState.Text = ok
            ? $"✅ Set up. Extension files: {BrowserBridge.Dir}"
            : "Not set up yet. Set up copies the extension to your user folder and tells Chrome, Edge, Brave and Firefox where to find PC Optimizer.";
        SetupBtn.Content = ok ? "Set up again (update)" : "Set up";
        var rows = BrowserBridge.Paired().Select(p => new PairRow(p.Name, p.Hash)).ToList();
        PairList.ItemsSource = rows;
        if (rows.Count == 0) Status.Text = ok ? "No browser connected yet." : "";
        ShowStatus();
    }

    private void Recheck_Click(object s, RoutedEventArgs e) => Refresh();

    private void ShowStatus()
    {
        System.Windows.Media.Brush B(string k) => (System.Windows.Media.Brush)FindResource(k);
        var rows = new List<StatusRow>();
        bool setUp = BrowserBridge.IsInstalled;
        foreach (var x in BrowserBridge.Status())
        {
            string where = x.Profiles.Count > 0 ? $" ({string.Join(", ", x.Profiles)})" : "";
            StatusRow r =
                x.LastSeen is { } t ? new(x.Browser, $"✅ Working – last used {BrowserBridge.Ago(t)}{where}", B("GoodBrush"))
                : !setUp ? new(x.Browser, "Press Set up (step 1) first.", B("SubTextBrush"))
                : x.DisabledIn.Count > 0 && x.Profiles.Count == 0 ? new(x.Browser, $"⚠ Added but switched off ({string.Join(", ", x.DisabledIn)}) – turn it on in the browser's extensions page.", B("WarnBrush"))
                : x.Paired ? new(x.Browser, $"✅ Added and approved{where}. Click its icon once to confirm it's working.", B("GoodBrush"))
                : x.Profiles.Count > 0 ? new(x.Browser, $"Added{where} – click the PC Optimizer icon in the browser and press Connect.", B("AccentBrush"))
                : !x.BrowserFound ? new(x.Browser, "Not installed on this PC.", B("SubTextBrush"))
                : x.Browser == "Firefox" ? new(x.Browser, "Not seen yet. Firefox doesn't say which add-ons are loaded – click the icon in Firefox to check.", B("SubTextBrush"))
                : new(x.Browser, "Not added yet – see step 2.", B("SubTextBrush"));
            rows.Add(r);
        }
        StatusList.ItemsSource = rows;
    }

    private void Setup_Click(object s, RoutedEventArgs e)
    {
        try { BrowserBridge.Install(); Status.Text = "✅ Done. Now add the extension to your browser (step 2)."; }
        catch (Exception ex) { Status.Text = "Set up failed: " + ex.Message; }
        Refresh();
    }

    private void Remove_Click(object s, RoutedEventArgs e)
    {
        if (SkinDialog.Show(this, "Disconnect all browsers and remove the extension files from this PC?\nYour saved passwords are not touched.",
                "Browser extension", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Status.Text = BrowserBridge.Uninstall();
        Refresh();
    }

    private void OpenFolder_Click(object s, RoutedEventArgs e)
    {
        if (!Directory.Exists(BrowserBridge.Dir)) { Status.Text = "Press Set up first."; return; }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{BrowserBridge.Dir}\"") { UseShellExecute = true });
    }

    private static readonly Dictionary<string, (string Name, string Exe, string Page, string Policy)> BrowserInfo = new()
    {
        ["chrome"] = ("Chrome", "chrome.exe", "chrome://extensions", @"SOFTWARE\Policies\Google\Chrome"),
        ["edge"] = ("Edge", "msedge.exe", "edge://extensions", @"SOFTWARE\Policies\Microsoft\Edge"),
        ["brave"] = ("Brave", "brave.exe", "brave://extensions", @"SOFTWARE\Policies\BraveSoftware\Brave"),
        ["firefox"] = ("Firefox", "firefox.exe", "about:debugging#/runtime/this-firefox", ""),
    };

    /// <summary>Where Windows says the browser is installed ("App Paths"), or null.</summary>
    private static string? BrowserExe(string exe)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            try
            {
                using var k = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
                if (k?.GetValue(null) is string p && File.Exists(p.Trim('"'))) return p.Trim('"');
            }
            catch { }
        return null;
    }

    /// <summary>
    /// Settings on the PC (often left by a work/school account or "browser cleaner" tools) that hide Developer mode
    /// or block loading extensions from a folder.
    /// </summary>
    private static string? DeveloperModeBlocked(string policyKey)
    {
        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
            try
            {
                using var k = root.OpenSubKey(policyKey);
                if (k == null) continue;
                if (k.GetValue("DeveloperToolsAvailability") is int d && d == 2) return "DeveloperToolsAvailability = 2 (developer tools turned off)";
                if (k.GetValue("ExtensionDeveloperModeSettings") is int m && m == 1) return "ExtensionDeveloperModeSettings = 1 (developer mode not allowed)";
                using var bl = k.OpenSubKey("ExtensionInstallBlocklist");
                if (bl?.GetValueNames().Any(n => bl.GetValue(n) as string == "*") == true) return "ExtensionInstallBlocklist = * (all extensions blocked)";
            }
            catch { }
        return null;
    }

    private void OpenBrowser_Click(object s, RoutedEventArgs e)
    {
        if (s is not Button { Tag: string key } || !BrowserInfo.TryGetValue(key, out var b)) return;
        if (!BrowserBridge.IsInstalled) { Status.Text = "Press Set up first (step 1)."; return; }
        var blocked = b.Policy.Length > 0 ? DeveloperModeBlocked(b.Policy) : null;
        PolicyNote.Visibility = blocked != null ? Visibility.Visible : Visibility.Collapsed;
        if (blocked != null)
            PolicyNote.Text = $"⚠ {b.Name} has a setting on this PC that hides Developer mode: {blocked}. " +
                              $"It's stored under HKLM or HKCU\\{b.Policy}. If this is your own PC (not work/school), a program put it there; " +
                              $"removing it there brings the switch back. chrome://policy (edge://policy) lists what's set.";
        bool ff = key == "firefox";
        var path = ff ? Path.Combine(BrowserBridge.FirefoxDir, "manifest.json") : BrowserBridge.ChromiumDir;
        new OpenPageDialog($"Add the extension to {b.Name}",
            ff ? "Firefox loads it from about:debugging (no developer mode needed)." : $"{b.Name} loads it from its Extensions page.",
            b.Name, BrowserExe(b.Exe), b.Page,
            ff ? "Press \"Load Temporary Add-on…\", press Copy file path below, paste it into the File name box and press Open.\nThen click the PC Optimizer icon in Firefox's toolbar and press Connect."
               : (key == "edge" ? "Turn on Developer mode (bottom of the left-hand list – press ☰ first if the list is hidden)."
                                : "Turn on Developer mode (switch at the top right of the page).") +
                 "\nPress Load unpacked, press Copy folder path below, paste it into the folder box at the top and press Select Folder.\n" +
                 "Then click the puzzle-piece icon next to the address bar → PC Optimizer Passwords → Connect.",
            null, ff ? "Copy file path" : "Copy folder path", () => Clipboard.SetText(path), "Copied " + path)
        { Owner = this }.Show();
    }

    private void CopyPath_Click(object s, RoutedEventArgs e)
    {
        if (s is not Button { Tag: string which }) return;
        if (!BrowserBridge.IsInstalled) { Status.Text = "Press Set up first."; return; }
        var path = which == "firefox" ? Path.Combine(BrowserBridge.FirefoxDir, "manifest.json") : BrowserBridge.ChromiumDir;
        try
        {
            Clipboard.SetText(path);
            Status.Text = which == "firefox"
                ? $"Copied {path} – in Firefox press Load Temporary Add-on…, paste into the File name box and press Open."
                : $"Copied {path} – in the browser press Load unpacked, paste into the folder box at the top and press Select Folder.";
        }
        catch { }
    }

    private void Unpair_Click(object s, RoutedEventArgs e)
    {
        if (PairList.SelectedItem is not PairRow r) { Status.Text = "Choose a browser in the list first."; return; }
        BrowserBridge.Unpair(r.Hash);
        Status.Text = $"Disconnected {r.Name}. Its extension has to be approved again before it can fill anything.";
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
