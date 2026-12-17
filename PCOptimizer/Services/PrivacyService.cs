using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace PCOptimizer.Services;

/// <summary>One reversible Windows privacy / annoyance setting (current user only, HKCU).</summary>
public class PrivacyTweak : System.ComponentModel.INotifyPropertyChanged
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    /// <summary>(key under HKCU, value name, value when the tweak is ON).</summary>
    public required (string Key, string Value, int On)[] Values { get; init; }
    public bool NeedsExplorerRestart { get; init; }

    private bool _isOn;
    public bool IsOn { get => _isOn; set { _isOn = value; PropertyChanged?.Invoke(this, new(nameof(IsOn))); } }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

public static class PrivacyService
{
    private static AppSettings S => AppSettings.Current;

    // ---------- privacy eraser: categories (all start UNticked – the user chooses) ----------

    public static readonly string[] ChromiumBrowsers = { "chrome", "msedge", "brave" };

    public static List<JunkCategory> BuildCategories()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        // History lives in its own files in Chromium browsers – bookmarks, passwords and autofill are separate files and are NOT touched.
        List<string> History(string root) => new[] { "History", "History-journal", "Visited Links", "Top Sites", "Top Sites-journal", "Shortcuts", "Shortcuts-journal", "Network Action Predictor", "Network Action Predictor-journal" }
            .Select(f => Path.Combine(root, "*", f)).ToList();
        List<string> Cookies(string root) => new[] { @"Network\Cookies", @"Network\Cookies-journal", "Cookies", "Cookies-journal" }
            .Select(f => Path.Combine(root, "*", f)).ToList();

        JunkCategory Cat(string group, string name, string desc, List<string>? files = null, List<string>? folders = null, string pattern = "*", params string[] close) =>
            new() { Group = group, Name = name, Description = desc, Files = files ?? new(), Folders = folders ?? new(), FilePattern = pattern, MustClose = close, IsSelected = false };

        var chrome = Path.Combine(local, @"Google\Chrome\User Data");
        var edge = Path.Combine(local, @"Microsoft\Edge\User Data");
        var brave = Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data");
        const string keep = "Bookmarks, saved passwords and autofill are kept.";
        const string logout = "You'll be signed out of websites.";

        return new()
        {
            Cat("Google Chrome", "Chrome – browsing history", "Visited sites, typed addresses, top sites. " + keep, History(chrome), close: "chrome"),
            Cat("Google Chrome", "Chrome – cookies", "Website logins and trackers. " + logout, Cookies(chrome), close: "chrome"),
            Cat("Microsoft Edge", "Edge – browsing history", "Visited sites, typed addresses, top sites. " + keep, History(edge), close: "msedge"),
            Cat("Microsoft Edge", "Edge – cookies", "Website logins and trackers. " + logout, Cookies(edge), close: "msedge"),
            Cat("Brave", "Brave – browsing history", "Visited sites, typed addresses, top sites. " + keep, History(brave), close: "brave"),
            Cat("Brave", "Brave – cookies", "Website logins and trackers. " + logout, Cookies(brave), close: "brave"),
            Cat("Firefox", "Firefox – cookies", "Website logins and trackers. " + logout + " (Firefox history shares a file with your bookmarks, so clear it in Firefox: Ctrl+Shift+Del.)",
                new() { Path.Combine(roaming, @"Mozilla\Firefox\Profiles\*\cookies.sqlite"), Path.Combine(roaming, @"Mozilla\Firefox\Profiles\*\cookies.sqlite-wal") }, close: "firefox"),
            Cat("Windows", "Recent files list", "The \"Recent\" list in File Explorer and Start. The files themselves are not touched.",
                folders: new() { Path.Combine(roaming, @"Microsoft\Windows\Recent") }, pattern: "*.lnk"),
            Cat("Windows", "Jump lists", "Recent items shown when you right-click apps on the taskbar. Pinned items in jump lists are reset too.",
                folders: new() { Path.Combine(roaming, @"Microsoft\Windows\Recent\AutomaticDestinations"), Path.Combine(roaming, @"Microsoft\Windows\Recent\CustomDestinations") }),
        };
    }

    // ---------- reversible privacy switches ----------

    private const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";

    public static List<PrivacyTweak> BuildTweaks()
    {
        var list = new List<PrivacyTweak>
        {
            new() { Id = "adid", Name = "Turn off the advertising ID",
                    Description = "Apps can't use your ad ID to show personalised ads.",
                    Values = new[] { (@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0) } },
            new() { Id = "tailored", Name = "Turn off tailored experiences",
                    Description = "Microsoft doesn't use your diagnostic data for tips, ads and recommendations.",
                    Values = new[] { (@"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0) } },
            new() { Id = "tips", Name = "Turn off tips, suggestions and \"finish setting up\" prompts",
                    Description = "No Windows tips notifications, Start suggestions or welcome screens after updates.",
                    Values = new[] { (Cdm, "SubscribedContent-338389Enabled", 0), (Cdm, "SystemPaneSuggestionsEnabled", 0),
                                     (Cdm, "SubscribedContent-310093Enabled", 0), (Cdm, "SoftLandingEnabled", 0),
                                     (@"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0) } },
            new() { Id = "websearch", Name = "Turn off Bing web results in Start search",
                    Description = "Start search only finds apps, files and settings on this PC – what you type isn't sent to Bing.",
                    Values = new[] { (@"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1) }, NeedsExplorerRestart = true },
            new() { Id = "ext", Name = "Show file extensions",
                    Description = "Safer: you can see that \"invoice.pdf.exe\" is a program, not a PDF.",
                    Values = new[] { (@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt", 0) }, NeedsExplorerRestart = true },
        };
        foreach (var t in list) t.IsOn = t.Values.All(v => Read(v.Key, v.Value) == v.On);
        return list;
    }

    private static int? Read(string key, string name)
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(key); return k?.GetValue(name) is int i ? i : null; } catch { return null; }
    }

    private static string BackupKey(string key, string name) => key + "|" + name;

    /// <summary>Turns a tweak on (remembering what was there before) or off (putting that back).</summary>
    public static string Set(PrivacyTweak t, bool on)
    {
        try
        {
            foreach (var (key, name, onValue) in t.Values)
            {
                var bk = BackupKey(key, name);
                if (on)
                {
                    if (!S.TweakBackup.ContainsKey(bk)) S.TweakBackup[bk] = Read(key, name); // null = wasn't set
                    using var k = Registry.CurrentUser.CreateSubKey(key, true);
                    k.SetValue(name, onValue, RegistryValueKind.DWord);
                }
                else
                {
                    S.TweakBackup.TryGetValue(bk, out var before);
                    using var k = Registry.CurrentUser.CreateSubKey(key, true);
                    if (before is int b && b != onValue) k.SetValue(name, b, RegistryValueKind.DWord);
                    else if (before is int) k.SetValue(name, 1 - onValue, RegistryValueKind.DWord); // was already "on" before us: use the Windows default
                    else k.DeleteValue(name, false); // wasn't set before → Windows default
                    S.TweakBackup.Remove(bk);
                }
            }
            S.Save();
            t.IsOn = on;
            ActivityLog.Add("Privacy", $"{t.Name}: {(on ? "on" : "off")}");
            return $"{t.Name}: {(on ? "on" : "off")}." + (t.NeedsExplorerRestart ? " Takes effect after you sign out, or restart Explorer." : "");
        }
        catch (Exception ex) { t.IsOn = !on; return $"Couldn't change \"{t.Name}\": {ex.Message}"; }
    }

    /// <summary>Puts back every value PC Optimizer changed (used by Reset).</summary>
    public static List<string> ResetTweaks()
    {
        var r = new List<string>();
        foreach (var t in BuildTweaks().Where(t => t.Values.Any(v => S.TweakBackup.ContainsKey(BackupKey(v.Key, v.Value)))))
            r.Add(Set(t, false));
        if (r.Count == 0) r.Add("Privacy switches: nothing was changed by PC Optimizer");
        return r;
    }

    // ---------- file shredder ----------

    /// <summary>Folders the shredder refuses (Windows and installed programs).</summary>
    public static bool IsProtected(string path)
    {
        var full = Path.GetFullPath(path);
        string[] roots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        };
        return roots.Any(r => r.Length > 0 && full.StartsWith(r.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
               || full.StartsWith(AppSettings.Folder, StringComparison.OrdinalIgnoreCase); // never our own settings / vault
    }

    /// <summary>Overwrites a file with random data, renames it, then deletes it. Can't be undone.</summary>
    public static string Shred(string path)
    {
        try
        {
            if (IsProtected(path)) return $"Skipped (Windows or program folder): {path}";
            var fi = new FileInfo(path);
            if (!fi.Exists) return "Not found: " + path;
            if (fi.Attributes.HasFlag(FileAttributes.ReparsePoint)) return "Skipped (link): " + path;
            if (fi.IsReadOnly) fi.IsReadOnly = false;
            long len = fi.Length;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.WriteThrough))
            {
                var buf = new byte[1 << 16];
                for (long done = 0; done < len; done += buf.Length)
                {
                    RandomNumberGenerator.Fill(buf);
                    fs.Write(buf, 0, (int)Math.Min(buf.Length, len - done));
                }
                fs.Flush(true);
            }
            var renamed = Path.Combine(fi.DirectoryName!, Path.GetRandomFileName());
            File.Move(path, renamed);
            File.Delete(renamed);
            ActivityLog.Add("Privacy", "Shredded " + Path.GetFileName(path));
            return "Shredded: " + path;
        }
        catch (Exception ex) { return $"Couldn't shred {path}: {ex.Message}"; }
    }

    // ---------- password generator ----------

    public static string GeneratePassword(int length, bool upper, bool lower, bool digits, bool symbols)
    {
        var sets = new List<string>();
        if (upper) sets.Add("ABCDEFGHJKLMNPQRSTUVWXYZ");   // no I/O – easier to read
        if (lower) sets.Add("abcdefghijkmnopqrstuvwxyz");  // no l
        if (digits) sets.Add("23456789");                  // no 0/1
        if (symbols) sets.Add("!@#$%^&*-_=+?");
        if (sets.Count == 0) sets.Add("abcdefghijkmnopqrstuvwxyz");
        length = Math.Clamp(length, 8, 128);
        var all = string.Concat(sets);
        var chars = new char[length];
        // at least one from each chosen set, then fill, then shuffle
        for (int i = 0; i < length; i++)
        {
            var set = i < sets.Count ? sets[i] : all;
            chars[i] = set[RandomNumberGenerator.GetInt32(set.Length)];
        }
        for (int i = length - 1; i > 0; i--) { int j = RandomNumberGenerator.GetInt32(i + 1); (chars[i], chars[j]) = (chars[j], chars[i]); }
        return new string(chars);
    }
}
