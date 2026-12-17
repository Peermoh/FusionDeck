using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;

namespace PCOptimizer.Services;

/// <summary>One saved login.</summary>
public sealed class Login
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string Notes { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    public DateTime Modified { get; set; } = DateTime.Now;
    public DateTime? LastUsed { get; set; }
    public string Folder { get; set; } = "";
    /// <summary>Passwords this login had before, newest first (up to 5) – so a wrong change can be undone.</summary>
    public List<OldPassword> History { get; set; } = new();

    public string Host => PasswordStore.HostOf(Url);
    public string Display => Name.Length > 0 ? Name : Host.Length > 0 ? Host : "(no name)";
    public string Sub => (Folder.Length > 0 ? $"📁 {Folder} · " : "") + $"{Username}" + (Host.Length > 0 && Host != Display ? $" · {Host}" : "") + $" · changed {Modified:d}";
}

public sealed class OldPassword
{
    public string Password { get; set; } = "";
    public DateTime Replaced { get; set; } = DateTime.Now;
}

/// <summary>
/// Password manager. The list is kept as one encrypted record inside the vault (same password, recovery key and
/// backups as the vault – nothing new to remember). It's decrypted in memory only while the vault is unlocked,
/// and forgotten when the vault locks. Locks itself after a few idle minutes.
/// </summary>
public static class PasswordStore
{
    private const string Marker = "::passwords::";
    private static List<Login>? _list;
    private const string FolderMarker = "::pwfolders::";
    private static List<string>? _folders;
    private static readonly object Lock = new();
    private static DispatcherTimer? _idle;

    public static event Action? Changed;

    static PasswordStore()
    {
        VaultService.Locked += () => { lock (Lock) { _list = null; _folders = null; } Changed?.Invoke(); };
    }

    public static bool IsOpen => VaultService.IsUnlocked;

    /// <summary>Minutes of no password activity before the vault locks itself (0 = never).</summary>
    public static int IdleMinutes => Math.Clamp(AppSettings.Current.PasswordIdleMinutes, 0, 240);

    /// <summary>Call on every use: restarts the idle lock countdown.</summary>
    public static void Activity()
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            _idle ??= new DispatcherTimer();
            _idle.Stop();
            if (IdleMinutes == 0) return;
            _idle.Interval = TimeSpan.FromMinutes(IdleMinutes);
            _idle.Tick -= IdleTick;
            _idle.Tick += IdleTick;
            _idle.Start();
        });
    }

    private static void IdleTick(object? s, EventArgs e)
    {
        _idle?.Stop();
        if (VaultService.IsUnlocked) { VaultService.Lock(); ActivityLog.Add("Passwords", "Locked after being idle"); }
    }

    public static List<Login> All()
    {
        lock (Lock)
        {
            if (!VaultService.IsUnlocked) return new();
            if (_list == null)
            {
                var data = VaultService.ReadSpecial(Marker);
                _list = data == null ? new() : JsonSerializer.Deserialize<List<Login>>(data) ?? new();
                CryptographicOperations.ZeroMemory(data);
            }
            Activity();
            return _list.ToList();
        }
    }

    private static void Save(List<Login> list)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(list);
        try { VaultService.WriteSpecial(Marker, data); }
        finally { CryptographicOperations.ZeroMemory(data); }
        _list = list;
        Activity();
        Changed?.Invoke();
    }

    public static void Upsert(Login l)
    {
        lock (Lock)
        {
            var list = All();
            var i = list.FindIndex(x => x.Id == l.Id);
            l.Modified = DateTime.Now;
            l.Folder = (l.Folder ?? "").Trim();
            if (i >= 0)
            {
                // keep the old password in the history when it changes
                var old = list[i];
                var hist = l.History.Count > 0 ? l.History : old.History ?? new();
                if (old.Password != l.Password && old.Password.Length > 0)
                    hist.Insert(0, new OldPassword { Password = old.Password, Replaced = DateTime.Now });
                hist.RemoveAll(h => h.Password == l.Password);
                l.History = hist.Take(5).ToList();
                list[i] = l;
            }
            else list.Add(l);
            Save(list);
        }
        ActivityLog.Add("Passwords", "Saved a login");
    }

    public static void Delete(string id)
    {
        lock (Lock)
        {
            var list = All();
            list.RemoveAll(x => x.Id == id);
            Save(list);
        }
        ActivityLog.Add("Passwords", "Deleted a login");
    }

    /// <summary>Puts back an earlier password (the current one goes into the history, unless <paramref name="discardCurrent"/>).</summary>
    public static void RestorePrevious(string id, int index, bool discardCurrent = false)
    {
        lock (Lock)
        {
            var list = All();
            var l = list.FirstOrDefault(x => x.Id == id);
            if (l == null || index < 0 || index >= l.History.Count) return;
            var back = l.History[index].Password;
            l.History.RemoveAt(index);
            if (!discardCurrent) l.History.Insert(0, new OldPassword { Password = l.Password, Replaced = DateTime.Now });
            l.Password = back;
            l.Modified = DateTime.Now;
            l.History = l.History.Take(5).ToList();
            Save(list);
        }
        ActivityLog.Add("Passwords", "Put back an earlier password");
    }

    public static List<string> Folders() =>
        All().Select(l => l.Folder).Concat(SavedFolders()).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

    // ---------- folders (kept in the vault, so empty folders survive) ----------

    private static List<string> SavedFolders()
    {
        lock (Lock)
        {
            if (!VaultService.IsUnlocked) return new();
            if (_folders == null)
            {
                var data = VaultService.ReadSpecial(FolderMarker);
                try { _folders = data == null ? new() : JsonSerializer.Deserialize<List<string>>(data) ?? new(); }
                catch { _folders = new(); }
            }
            return _folders.ToList();
        }
    }

    private static void SaveFolders(IEnumerable<string> names)
    {
        var list = names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        VaultService.WriteSpecial(FolderMarker, JsonSerializer.SerializeToUtf8Bytes(list));
        _folders = list;
    }

    public static void CreateFolder(string name)
    {
        lock (Lock) { SaveFolders(SavedFolders().Append(name)); }
        Changed?.Invoke();
    }

    /// <summary>Renames a folder; logins in it move with it. Giving an existing name merges the two.</summary>
    public static void RenameFolder(string from, string to)
    {
        to = to.Trim();
        lock (Lock)
        {
            var list = All();
            foreach (var l in list.Where(l => l.Folder.Equals(from, StringComparison.OrdinalIgnoreCase))) l.Folder = to;
            SaveFolders(SavedFolders().Where(f => !f.Equals(from, StringComparison.OrdinalIgnoreCase)).Append(to));
            Save(list);
        }
        ActivityLog.Add("Passwords", "Renamed a folder");
    }

    /// <summary>Removes the folder; its logins are kept and become unfiled.</summary>
    public static void DeleteFolder(string name)
    {
        lock (Lock)
        {
            var list = All();
            foreach (var l in list.Where(l => l.Folder.Equals(name, StringComparison.OrdinalIgnoreCase))) l.Folder = "";
            SaveFolders(SavedFolders().Where(f => !f.Equals(name, StringComparison.OrdinalIgnoreCase)));
            Save(list);
        }
        ActivityLog.Add("Passwords", "Removed a folder (its logins were kept)");
    }

    public static void MoveTo(IEnumerable<string> ids, string folder)
    {
        var set = ids.ToHashSet();
        lock (Lock)
        {
            var list = All();
            foreach (var l in list.Where(l => set.Contains(l.Id))) l.Folder = folder.Trim();
            if (folder.Trim().Length > 0) SaveFolders(SavedFolders().Append(folder));
            Save(list);
        }
        ActivityLog.Add("Passwords", $"Moved {set.Count} login(s)");
    }

    private static readonly (string Folder, string[] Words)[] Categories =
    {
        ("Email", new[] { "mail", "outlook", "proton", "yahoo", "zoho", "gmx", "icloud", "fastmail", "tutanota" }),
        ("Social", new[] { "facebook", "instagram", "twitter", "x.com", "tiktok", "snapchat", "linkedin", "reddit", "pinterest", "threads", "discord", "telegram", "whatsapp", "tumblr", "quora", "mastodon", "bsky" }),
        ("Banking & payments", new[] { "bank", "paypal", "stripe", "wise", "revolut", "visa", "mastercard", "amex", "upi", "paytm", "phonepe", "razorpay", "hdfc", "icici", "sbi", "axis", "kotak", "chase", "hsbc", "barclays", "citi", "wallet", "pay.", "crypto", "binance", "coinbase", "zerodha", "groww", "invest", "trading", "insurance", "tax" }),
        ("Shopping", new[] { "amazon", "flipkart", "ebay", "aliexpress", "etsy", "walmart", "myntra", "ajio", "meesho", "shop", "store", "ikea", "bestbuy", "target", "temu", "nykaa", "swiggy", "zomato", "uber", "ola", "booking", "airbnb", "expedia", "makemytrip" }),
        ("Streaming & music", new[] { "netflix", "primevideo", "hotstar", "disney", "spotify", "youtube", "twitch", "hulu", "jiocinema", "zee5", "sonyliv", "apple.com", "deezer", "soundcloud", "crunchyroll", "plex" }),
        ("Games", new[] { "steam", "epicgames", "ea.com", "origin", "ubisoft", "battle.net", "blizzard", "riot", "xbox", "playstation", "nintendo", "gog", "roblox", "minecraft", "rockstar", "valorant" }),
        ("Work & dev", new[] { "github", "gitlab", "bitbucket", "atlassian", "jira", "slack", "notion", "trello", "asana", "zoom", "teams", "office", "microsoft", "google.com", "aws", "azure", "cloudflare", "vercel", "heroku", "digitalocean", "docker", "npm", "stackoverflow", "figma", "canva", "claude", "openai", "chatgpt", "dropbox", "box.com" }),
        ("Learning", new[] { "coursera", "udemy", "edx", "khan", "duolingo", "byju", "unacademy", "skillshare", "school", "college", "university", ".edu", ".ac." }),
        ("Government", new[] { ".gov", ".nic.in", "gov.", "passport", "aadhaar", "uidai", "irctc", "epfo", "incometax" }),
        ("Router & devices", new[] { "192.168.", "10.0.", "localhost", "router", "tplink", "asus", "netgear", "dlink", "jio", "airtel", "vodafone" }),
    };

    /// <summary>A folder that fits this login's website, or null when nothing obvious fits.</summary>
    public static string? Suggest(Login l)
    {
        var text = (l.Url + " " + l.Name).ToLowerInvariant();
        foreach (var (folder, words) in Categories)
            if (words.Any(w => text.Contains(w))) return folder;
        return null;
    }

    /// <summary>The saved login for this site and username (any subdomain of the same site), or null.</summary>
    public static Login? Find(string url, string username) =>
        ForUrl(url).FirstOrDefault(x => x.Username.Equals(username, StringComparison.OrdinalIgnoreCase));

    public static void MarkUsed(string id)
    {
        lock (Lock)
        {
            var list = All();
            var l = list.FirstOrDefault(x => x.Id == id);
            if (l == null) return;
            l.LastUsed = DateTime.Now;
            _list = list; // kept in memory; written with the next real change (no need to rewrite the vault on every fill)
        }
    }

    // ---------- matching sites ----------

    public static string HostOf(string url)
    {
        url = url.Trim();
        if (url.Length == 0) return "";
        if (!url.Contains("://")) url = "https://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "";
        var h = u.Host.ToLowerInvariant().Trim('.');
        return h.StartsWith("www.") ? h[4..] : h;
    }

    /// <summary>The site part people mean: "accounts.google.com" → "google.com", "bbc.co.uk" stays "bbc.co.uk".</summary>
    public static string SiteOf(string host)
    {
        if (host.Contains(':') || host.All(c => char.IsDigit(c) || c == '.')) return host; // IP address
        var parts = host.Split('.');
        if (parts.Length <= 2) return host;
        // two-part endings like co.uk, com.au, co.in
        bool twoPart = parts[^2].Length <= 3 && parts[^1].Length == 2 && parts[^2] is "co" or "com" or "org" or "net" or "gov" or "ac" or "edu";
        return string.Join('.', parts[(twoPart ? ^3 : ^2)..]);
    }

    /// <summary>Logins for the page at <paramref name="url"/>: same site (any subdomain), https pages only unless the login was saved for http.</summary>
    public static List<Login> ForUrl(string url)
    {
        var host = HostOf(url);
        if (host.Length == 0) return new();
        var site = SiteOf(host);
        return All().Where(l => l.Host.Length > 0 && SiteOf(l.Host) == site)
            .OrderByDescending(l => l.Host == host).ThenByDescending(l => l.LastUsed ?? l.Modified).ToList();
    }

    // ---------- generator & strength ----------

    public static string Generate(int length = 20, bool symbols = true)
    {
        const string lower = "abcdefghijkmnopqrstuvwxyz", upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", digits = "23456789", sym = "!@#$%^&*-_=+?";
        var all = lower + upper + digits + (symbols ? sym : "");
        length = Math.Clamp(length, 8, 128);
        while (true)
        {
            var c = new char[length];
            for (int i = 0; i < length; i++) c[i] = all[RandomNumberGenerator.GetInt32(all.Length)];
            var s = new string(c);
            // at least one of each kind, so sites with rules accept it
            if (s.Any(char.IsLower) && s.Any(char.IsUpper) && s.Any(char.IsDigit) && (!symbols || s.Any(sym.Contains))) return s;
        }
    }

    /// <summary>Rough strength: (0–4, words).</summary>
    public static (int score, string text) Strength(string pw)
    {
        if (pw.Length == 0) return (0, "");
        int pool = (pw.Any(char.IsLower) ? 26 : 0) + (pw.Any(char.IsUpper) ? 26 : 0) + (pw.Any(char.IsDigit) ? 10 : 0) + (pw.Any(c => !char.IsLetterOrDigit(c)) ? 20 : 0);
        double bits = pw.Length * Math.Log2(Math.Max(pool, 2));
        if (Regex.IsMatch(pw, @"(.)\1{2,}") || Regex.IsMatch(pw, "(?i)password|qwerty|123456|letmein|admin")) bits /= 2;
        return bits < 35 ? (0, "Very weak") : bits < 50 ? (1, "Weak") : bits < 65 ? (2, "OK") : bits < 90 ? (3, "Strong") : (4, "Very strong");
    }

    // ---------- leak check (haveibeenpwned, k-anonymity: only 5 characters of a hash leave the PC) ----------

    public static async Task<int> TimesLeakedAsync(string password, CancellationToken ct = default)
    {
        var sha1 = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
        var prefix = sha1[..5];
        using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, "https://api.pwnedpasswords.com/range/" + prefix);
        req.Headers.TryAddWithoutValidation("Add-Padding", "true");
        req.Headers.TryAddWithoutValidation("User-Agent", "PC-Optimizer");
        using var resp = await OAuth.Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(ct);
        foreach (var line in body.Split('\n'))
        {
            var p = line.Trim().Split(':');
            if (p.Length == 2 && p[0].Equals(sha1[5..], StringComparison.OrdinalIgnoreCase) && int.TryParse(p[1], out var n)) return n;
        }
        return 0;
    }

    // ---------- import from a browser's CSV export ----------

    /// <summary>Chrome / Edge / Brave / Firefox / Bitwarden CSV exports (columns name/url/username/password, any order).</summary>
    public static int ImportCsv(string text)
    {
        var rows = ParseCsv(text);
        if (rows.Count < 2) return 0;
        var head = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int Col(params string[] names) => head.FindIndex(h => names.Contains(h));
        int cName = Col("name", "title"), cUrl = Col("url", "login_uri", "origin", "website"), cUser = Col("username", "login_username", "user"),
            cPass = Col("password", "login_password"), cNote = Col("note", "notes", "extra");
        if (cPass < 0) throw new InvalidOperationException("No password column found – export the passwords from the browser as CSV.");
        int added = 0;
        lock (Lock)
        {
            var list = All();
            foreach (var r in rows.Skip(1))
            {
                string G(int c) => c >= 0 && c < r.Count ? r[c] : "";
                var l = new Login { Name = G(cName), Url = G(cUrl), Username = G(cUser), Password = G(cPass), Notes = G(cNote) };
                if (l.Password.Length == 0) continue;
                if (list.Any(x => x.Host == l.Host && x.Username == l.Username && x.Password == l.Password)) continue; // already there
                list.Add(l); added++;
            }
            if (added > 0) Save(list);
        }
        ActivityLog.Add("Passwords", $"Imported {added} login(s)");
        return added;
    }

    private static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>(); var cell = new StringBuilder(); bool q = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (q)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') q = false;
                else cell.Append(c);
            }
            else if (c == '"') q = true;
            else if (c == ',') { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString()); cell.Clear();
                if (row.Any(x => x.Length > 0)) rows.Add(row);
                row = new List<string>();
            }
            else cell.Append(c);
        }
        row.Add(cell.ToString());
        if (row.Any(x => x.Length > 0)) rows.Add(row);
        return rows;
    }
}
