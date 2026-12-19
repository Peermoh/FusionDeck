using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Microsoft.Win32;
using PCOptimizer.Windows;

namespace PCOptimizer.Services;

/// <summary>
/// Link between the browser extension and the password manager.
///
/// The browser can't talk to an app that runs as administrator directly, so it starts a tiny relay
/// (pcopt_host.bat → pcopt_host.ps1, "native messaging") that passes each message over a local named pipe.
/// Checks on every message:
///  • the pipe only accepts this Windows user, from this PC;
///  • the relay must have been started by Chrome, Edge, Brave or Firefox, for our extension's id;
///  • the extension must have been paired: you approve it once in the app, comparing a 6-digit code;
///  • a password is only handed out for the site that is open in the tab, and only while the vault is unlocked.
/// </summary>
public static class BrowserBridge
{
    public const string PipeName = "PCOptimizer-Browser";
    public const string HostName = "com.pcoptimizer.vault";
    public const string ChromeId = "pdadhhpicdfadmfcjcmpjbkgcdjniohm";
    public const string FirefoxId = "pcoptimizer@local";
    private static readonly string[] Browsers = { "chrome.exe", "msedge.exe", "brave.exe", "firefox.exe" };

    private static readonly (string Name, string Key, bool Firefox)[] RegKeys =
    {
        ("Chrome", @"Software\Google\Chrome\NativeMessagingHosts\" + HostName, false),
        ("Edge", @"Software\Microsoft\Edge\NativeMessagingHosts\" + HostName, false),
        ("Brave", @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\" + HostName, false),
        ("Firefox", @"Software\Mozilla\NativeMessagingHosts\" + HostName, true),
    };

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCOptimizer", "Browser");
    public static string ChromiumDir => Path.Combine(Dir, "chromium");
    public static string FirefoxDir => Path.Combine(Dir, "firefox");
    private static string HostDir => Path.Combine(Dir, "host");

    public static event Action? PairingsChanged;

    /// <summary>When each browser's extension last talked to FusionDeck (since FusionDeck started).</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> LastSeen = new();
    public static event Action? Seen;

    public sealed record ExtStatus(string Browser, bool BrowserFound, List<string> Profiles, List<string> DisabledIn, DateTime? LastSeen, bool Paired)
    {
        public bool Installed => Profiles.Count > 0 || DisabledIn.Count > 0;
    }

    private static readonly (string Name, string UserData)[] ChromiumData =
    {
        ("Chrome", @"Google\Chrome\User Data"), ("Edge", @"Microsoft\Edge\User Data"), ("Brave", @"BraveSoftware\Brave-Browser\User Data"),
    };

    /// <summary>
    /// For each browser: is the extension added (Chrome/Edge/Brave: read from each profile's own settings file,
    /// which lists the extensions it has), switched on, paired, and when it last talked to FusionDeck.
    /// Firefox doesn't record temporary add-ons, so there only "last contact" says it's working.
    /// </summary>
    public static List<ExtStatus> Status()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var paired = Paired();
        var list = new List<ExtStatus>();
        foreach (var (name, rel) in ChromiumData)
        {
            var dir = Path.Combine(local, rel);
            var on = new List<string>(); var off = new List<string>();
            if (Directory.Exists(dir))
                foreach (var prof in SafeDirs(dir))
                {
                    var (found, enabled, label) = ReadProfile(prof);
                    if (found) (enabled ? on : off).Add(label);
                }
            list.Add(new ExtStatus(name, Directory.Exists(dir), on, off, LastSeen.TryGetValue(name, out var t) ? t : null,
                paired.Any(p => p.Name.StartsWith(name + " "))));
        }
        var ff = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Mozilla\Firefox\Profiles");
        list.Add(new ExtStatus("Firefox", Directory.Exists(ff), new(), new(), LastSeen.TryGetValue("Firefox", out var f) ? f : null,
            paired.Any(p => p.Name.StartsWith("Firefox "))));
        return list;
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); } catch { return Array.Empty<string>(); }
    }

    private static (bool found, bool enabled, string label) ReadProfile(string profileDir)
    {
        string label = Path.GetFileName(profileDir);
        bool found = false, enabled = false;
        foreach (var file in new[] { "Secure Preferences", "Preferences" })
        {
            var path = Path.Combine(profileDir, file);
            try
            {
                if (!File.Exists(path)) continue;
                string text;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs)) text = r.ReadToEnd();
                var root = JsonNode.Parse(text);
                if (file == "Preferences" && (string?)root?["profile"]?["name"] is { Length: > 0 } pn) label = pn;
                if (found || !text.Contains(ChromeId)) continue;
                if (root?["extensions"]?["settings"]?[ChromeId] is not JsonObject e) continue;
                found = true;
                // switched off = a non-empty "disable_reasons" (number in older versions, list in newer) or state 0
                bool off = e["disable_reasons"] switch
                {
                    JsonArray a => a.Count > 0,
                    JsonValue v => v.TryGetValue(out int n) && n != 0,
                    _ => false,
                } || (e["state"] is JsonValue sv && sv.TryGetValue(out int st) && st == 0);
                enabled = !off;
            }
            catch { }
        }
        return (found, enabled, label);
    }

    /// <summary>One line for the Passwords page.</summary>
    public static string Summary()
    {
        if (!IsInstalled) return "Browser extension: not set up – press Browser extension…";
        var parts = Status().Where(x => x.Installed || x.LastSeen != null || x.Paired).Select(x =>
            x.Browser + (x.LastSeen is { } t ? $" ✅ working (last used {Ago(t)})" : x.Paired ? " ✅ connected" : x.Profiles.Count > 0 ? " – added, press Connect in it" : " – added but switched off")).ToList();
        return parts.Count == 0 ? "Browser extension: set up, but not added to a browser yet – press Browser extension…" : "Browser extension: " + string.Join(" · ", parts);
    }

    public static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        return d.TotalSeconds < 60 ? "just now" : d.TotalMinutes < 60 ? $"{(int)d.TotalMinutes} min ago" : $"{t:t}";
    }

    // ---------- set up ----------

    public static bool IsInstalled
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(RegKeys[0].Key);
                return k?.GetValue(null) is string p && File.Exists(p) && File.Exists(Path.Combine(ChromiumDir, "manifest.json"));
            }
            catch { return false; }
        }
    }

    /// <summary>Copies the extension and its relay to %LOCALAPPDATA%\PCOptimizer\Browser and tells the browsers where the relay is.</summary>
    public static void Install()
    {
        var asm = Assembly.GetExecutingAssembly();
        var res = asm.GetManifestResourceNames().Where(n => n.StartsWith("BrowserExtension/")).ToList();
        if (res.Count == 0) throw new InvalidOperationException("The extension files are missing from this copy of FusionDeck.");
        Directory.CreateDirectory(ChromiumDir);
        Directory.CreateDirectory(FirefoxDir);
        Directory.CreateDirectory(HostDir);

        byte[] Read(string name) { using var s = asm.GetManifestResourceStream(name)!; using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); }

        foreach (var name in res)
        {
            var rel = name["BrowserExtension/".Length..].Replace('\\', '/');
            var data = Read(name);
            if (rel.StartsWith("ext/"))
            {
                File.WriteAllBytes(Path.Combine(ChromiumDir, rel[4..]), data);
                File.WriteAllBytes(Path.Combine(FirefoxDir, rel[4..]), data);
            }
            else if (rel.StartsWith("host/")) File.WriteAllBytes(Path.Combine(HostDir, rel[5..]), data);
            else if (rel == "manifest.chromium.json") File.WriteAllBytes(Path.Combine(ChromiumDir, "manifest.json"), data);
            else if (rel == "manifest.firefox.json") File.WriteAllBytes(Path.Combine(FirefoxDir, "manifest.json"), data);
        }

        var bat = Path.Combine(HostDir, "pcopt_host.bat");
        var opts = new JsonSerializerOptions { WriteIndented = true };
        var chromeManifest = Path.Combine(HostDir, "chromium.json");
        var firefoxManifest = Path.Combine(HostDir, "firefox.json");
        File.WriteAllText(chromeManifest, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["name"] = HostName, ["description"] = "FusionDeck passwords", ["path"] = bat, ["type"] = "stdio",
            ["allowed_origins"] = new[] { $"chrome-extension://{ChromeId}/" },
        }, opts));
        File.WriteAllText(firefoxManifest, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["name"] = HostName, ["description"] = "FusionDeck passwords", ["path"] = bat, ["type"] = "stdio",
            ["allowed_extensions"] = new[] { FirefoxId },
        }, opts));

        foreach (var (_, key, ff) in RegKeys)
        {
            using var k = Registry.CurrentUser.CreateSubKey(key);
            k.SetValue(null, ff ? firefoxManifest : chromeManifest);
        }
        ActivityLog.Add("Browser", "Browser extension set up in " + Dir);
        Start();
    }

    public static string? EmbeddedVersion()
    {
        try
        {
            using var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("BrowserExtension/manifest.chromium.json");
            return st == null ? null : (string?)JsonNode.Parse(st)?["version"];
        }
        catch { return null; }
    }

    public static string? InstalledVersion()
    {
        try { return (string?)JsonNode.Parse(File.ReadAllText(Path.Combine(ChromiumDir, "manifest.json")))?["version"]; }
        catch { return null; }
    }

    /// <summary>Removes the browser registrations and the copied files. The extension itself is removed in each browser.</summary>
    public static string Uninstall()
    {
        foreach (var (_, key, _) in RegKeys)
            try { Registry.CurrentUser.DeleteSubKeyTree(key, false); } catch { }
        AppSettings.Current.BrowserKeys.Clear();
        AppSettings.Current.Save();
        PairingsChanged?.Invoke();
        try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); return "Removed. Also remove the extension in each browser (its extensions page)."; }
        catch (Exception ex) { return "Unregistered, but some files are in use (" + ex.Message + "). Remove the extension in the browser, then press Remove again."; }
    }

    // ---------- pairing ----------

    public static List<(string Name, string Hash)> Paired() =>
        AppSettings.Current.BrowserKeys.Select(s => s.Split('|', 2)).Where(p => p.Length == 2).Select(p => (p[0], p[1])).ToList();

    public static void Unpair(string hash)
    {
        AppSettings.Current.BrowserKeys.RemoveAll(s => s.EndsWith("|" + hash));
        AppSettings.Current.Save();
        PairingsChanged?.Invoke();
        ActivityLog.Add("Browser", "Browser extension disconnected");
    }

    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static bool IsPaired(string? key) =>
        key is { Length: >= 40 } && Paired().Any(p => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(p.Hash), Encoding.ASCII.GetBytes(Hash(key))));

    /// <summary>The 6-digit code the extension shows for its key (same sum as popup.js).</summary>
    public static string PairCode(string key)
    {
        var h = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        var s = (((h[0] << 16) | (h[1] << 8) | h[2]) % 1_000_000).ToString("D6");
        return s[..3] + " " + s[3..];
    }

    // ---------- pipe server ----------

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime When, string Action)> Recent = new();
    private static bool _started;
    private static bool _pairing;
    private static DateTime _pairBlockedUntil;
    private static int _denied;

    public static void Start()
    {
        if (_started) return;
        _started = true;
        // a newer FusionDeck carries a newer extension: refresh the copied files (the browser just needs its reload button)
        try { if (IsInstalled && InstalledVersion() != EmbeddedVersion()) { Install(); ActivityLog.Add("Browser", "Extension files updated to " + EmbeddedVersion()); } }
        catch (Exception ex) { ActivityLog.Add("Browser", "Couldn't update the extension files: " + ex.Message); }
        new Thread(Serve) { IsBackground = true, Name = "BrowserBridge" }.Start();
    }

    private static PipeSecurity MakeSecurity(bool withLabel)
    {
        // Administrators (this elevated app) may create the pipe; the signed-in user (the relay, not elevated)
        // may only read and write. The medium label lets the non-elevated relay reach an elevated app's pipe.
        var user = WindowsIdentity.GetCurrent().User!.Value;
        var ps = new PipeSecurity();
        ps.SetSecurityDescriptorSddlForm($"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;0x12019b;;;{user})" + (withLabel ? "S:(ML;;NW;;;ME)" : ""));
        return ps;
    }

    private static NamedPipeServerStream NewServer()
    {
        try
        {
            return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 8, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, 0, MakeSecurity(true));
        }
        catch (Exception)
        {
            return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 8, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, 0, MakeSecurity(false));
        }
    }

    private static void Serve()
    {
        int failures = 0;
        while (true)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = NewServer();
                pipe.WaitForConnection();
                failures = 0;
                var p = pipe;
                pipe = null;
                Task.Run(() => HandleClient(p));
            }
            catch (Exception ex)
            {
                pipe?.Dispose();
                if (++failures == 1) ActivityLog.Add("Browser", "Extension link: " + ex.Message);
                Thread.Sleep(Math.Min(30_000, 500 * failures));
            }
        }
    }

    private static async Task HandleClient(NamedPipeServerStream pipe)
    {
        using (pipe)
        {
            string reply;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                var origin = Encoding.UTF8.GetString(await ReadFrame(pipe, 512, cts.Token));
                var body = await ReadFrame(pipe, 1 << 20, cts.Token);
                var browser = CheckCaller(pipe, origin);
                if (browser != null) { LastSeen[browser] = DateTime.Now; Seen?.Invoke(); }
                reply = browser == null
                    ? Error("refused", "Only the FusionDeck extension in Chrome, Edge, Brave or Firefox may connect.")
                    : Application.Current.Dispatcher.Invoke(() => Handle(JsonNode.Parse(body) as JsonObject, browser));
            }
            catch (Exception ex) { reply = Error("bad", ex.Message); }
            try
            {
                var bytes = Encoding.UTF8.GetBytes(reply);
                await pipe.WriteAsync(BitConverter.GetBytes(bytes.Length));
                await pipe.WriteAsync(bytes);
                await pipe.FlushAsync();
                pipe.WaitForPipeDrain();
            }
            catch { }
        }
    }

    private static async Task<byte[]> ReadFrame(Stream s, int max, CancellationToken ct)
    {
        var len = new byte[4];
        await s.ReadExactlyAsync(len, ct);
        int n = BitConverter.ToInt32(len);
        if (n < 0 || n > max) throw new InvalidDataException("message too big");
        var buf = new byte[n];
        await s.ReadExactlyAsync(buf, ct);
        return buf;
    }

    /// <summary>Returns the browser's name if the relay on the other end was started by a browser for our extension, else null.</summary>
    private static string? CheckCaller(NamedPipeServerStream pipe, string origin)
    {
        bool chromium = origin == $"chrome-extension://{ChromeId}/";
        bool firefox = origin == FirefoxId;
        if (!chromium && !firefox) return null;
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid)) return null;
        var procs = Snapshot();
        if (!procs.TryGetValue(pid, out var me) || !me.Exe.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase)) return null;
        uint cur = me.Parent;
        for (int depth = 0; depth < 4 && procs.TryGetValue(cur, out var p); depth++, cur = p.Parent)
        {
            if (!Browsers.Contains(p.Exe, StringComparer.OrdinalIgnoreCase)) continue;
            bool isFirefox = p.Exe.Equals("firefox.exe", StringComparison.OrdinalIgnoreCase);
            if (isFirefox != firefox) return null;
            return p.Exe.ToLowerInvariant() switch { "msedge.exe" => "Edge", "brave.exe" => "Brave", "firefox.exe" => "Firefox", _ => "Chrome" };
        }
        return null;
    }

    // ---------- commands (run on the UI thread) ----------

    private static string Ok(object? extra = null)
    {
        var o = extra == null ? new JsonObject() : (JsonObject)JsonSerializer.SerializeToNode(extra)!;
        o["ok"] = true;
        return o.ToJsonString();
    }

    private static string Error(string code, string message = "") =>
        new JsonObject { ["ok"] = false, ["error"] = code, ["message"] = message }.ToJsonString();

    private static string Handle(JsonObject? m, string browser)
    {
        if (m == null) return Error("bad");
        string cmd = (string?)m["cmd"] ?? "";
        string? key = (string?)m["key"];

        if (cmd == "pair") return Pair((string?)m["key"], browser);

        bool paired = IsPaired(key);
        if (cmd == "status") return Ok(new { paired, unlocked = paired && VaultService.IsUnlocked, vault = VaultService.Exists });
        if (!paired) return Error("unpaired");

        if (cmd == "unlock") return Unlock(browser);
        if (cmd == "generate") return Ok(new { password = PasswordStore.Generate(Math.Clamp((int?)m["length"] ?? 20, 12, 64)) });

        if (!VaultService.IsUnlocked) return Error("locked");
        PasswordStore.Activity();
        string url = (string?)m["url"] ?? "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var page) || (page.Scheme != "https" && page.Scheme != "http"))
            return Error("badurl", "Open a website first.");

        switch (cmd)
        {
            case "list":
                return Ok(new { items = PasswordStore.ForUrl(url).Select(l => new { id = l.Id, name = l.Display, username = l.Username }) });

            case "get":
            case "copy":
            {
                // only logins saved for the site that's open – a look-alike site gets nothing
                var l = PasswordStore.ForUrl(url).FirstOrDefault(x => x.Id == (string?)m["id"]);
                if (l == null) return Error("nomatch", "That login isn't for this site.");
                PasswordStore.MarkUsed(l.Id);
                if (cmd == "get") return Ok(new { username = l.Username, password = l.Password });
                if ((string?)m["what"] == "user") { try { Clipboard.SetText(l.Username); } catch { } }
                else Views.PasswordsView.CopySecret(l.Password);
                return Ok();
            }

            case "check":
            {
                // after a login in the browser: is this new, the same as saved, or a changed password?
                string user = ((string?)m["username"] ?? "").Trim(), pw = (string?)m["password"] ?? "";
                var l = PasswordStore.Find(url, user);
                return Ok(new { state = l == null ? "new" : l.Password == pw ? "same" : "changed", id = l?.Id });
            }

            case "add":
            {
                string user = ((string?)m["username"] ?? "").Trim(), pw = (string?)m["password"] ?? "";
                if (pw.Length == 0 || pw.Length > 1000 || user.Length > 500) return Error("bad", "Enter a password.");
                if (VaultService.NeedsUpgrade) return Error("upgrade", "Open the Vault page in FusionDeck once to upgrade the vault first.");
                var host = PasswordStore.HostOf(url);
                var same = PasswordStore.Find(url, user);
                if (same != null && same.Password == pw) return Ok(new { action = "same", id = same.Id });
                var l = new Login
                {
                    Id = same?.Id ?? Guid.NewGuid().ToString("N"), Created = same?.Created ?? DateTime.Now, Name = same?.Name ?? "",
                    Notes = same?.Notes ?? "", Folder = same?.Folder ?? "", LastUsed = DateTime.Now,
                    Url = same?.Url is { Length: > 0 } u ? u : $"{page.Scheme}://{page.Host}", Username = user, Password = pw,
                };
                PasswordStore.Upsert(l);
                string action = same == null ? "added" : "updated";
                Recent[l.Id] = (DateTime.Now, action);
                ActivityLog.Add("Browser", $"Login for {host} {action} from {browser}");
                return Ok(new { action, id = l.Id });
            }

            case "undo":
            {
                // only right after the extension saved it (the "Undo" on its bar)
                string id = (string?)m["id"] ?? "";
                if (!Recent.TryRemove(id, out var r) || DateTime.Now - r.When > TimeSpan.FromMinutes(5)) return Error("expired", "Too late to undo – change it on the Passwords page.");
                var l = PasswordStore.ForUrl(url).FirstOrDefault(x => x.Id == id);
                if (l == null) return Error("nomatch");
                if (r.Action == "added") PasswordStore.Delete(id);
                else PasswordStore.RestorePrevious(id, 0, discardCurrent: true);
                return Ok();
            }
        }
        return Error("bad", "Unknown command.");
    }

    private static string Pair(string? key, string browser)
    {
        if (key is not { Length: >= 40 and <= 100 }) return Error("bad");
        if (IsPaired(key)) return Ok();
        if (_pairing) return Error("busy", "Another connect request is waiting in FusionDeck.");
        if (DateTime.Now < _pairBlockedUntil) return Error("denied", "Too many refused requests – wait a minute.");
        _pairing = true;
        try
        {
            if(Application.Current==null || Application.Current.Dispatcher.HasShutdownStarted)return Error("denied","App unavailable.");
            var answer = SkinDialog.Show(
                $"The FusionDeck extension in {browser} wants to use your saved passwords.\n\n" +
                $"Code:  {PairCode(key)}\n\n" +
                "Allow it only if the extension shows exactly the same code and you just pressed Connect.",
                "Connect browser extension", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                if (++_denied >= 3) { _pairBlockedUntil = DateTime.Now.AddMinutes(1); _denied = 0; }
                ActivityLog.Add("Browser", $"Connect request from {browser} refused");
                return Error("denied");
            }
            _denied = 0;
            AppSettings.Current.BrowserKeys.Add($"{browser} · {DateTime.Now:d}|{Hash(key)}");
            AppSettings.Current.Save();
            PairingsChanged?.Invoke();
            ActivityLog.Add("Browser", $"Extension in {browser} connected");
            return Ok();
        }
        finally { _pairing = false; }
    }

    private static string Unlock(string browser)
    {
        if (VaultService.IsUnlocked) return Ok();
        if (!VaultService.Exists) return Error("novault", "Create a vault in FusionDeck first (Vault page).");
        if (_pairing) return Error("busy");
        _pairing = true;
        try
        {
            for (int tries = 0; tries < 3; tries++)
            {
                var pw = InputDialog.Ask(null, "Unlock passwords", $"{browser} wants your passwords.\nVault password:", InputDialog.Kind.Password, topmost: true);
                if (pw == null) return Error("cancelled", "Not unlocked.");
                if (VaultService.Unlock(pw)) { PasswordStore.Activity(); return Ok(); }
            }
            return Error("wrong", "Wrong password.");
        }
        finally { _pairing = false; }
    }

    // ---------- Win32 ----------

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint clientProcessId);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    private static Dictionary<uint, (uint Parent, string Exe)> Snapshot()
    {
        var map = new Dictionary<uint, (uint, string)>();
        var snap = CreateToolhelp32Snapshot(2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
                map[e.th32ProcessID] = (e.th32ParentProcessID, e.szExeFile);
        }
        finally { CloseHandle(snap); }
        return map;
    }
}
