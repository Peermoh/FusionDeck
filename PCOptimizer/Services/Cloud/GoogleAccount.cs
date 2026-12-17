using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace PCOptimizer.Services;

/// <summary>
/// "Sign in with Google": recovery emails go out through the Gmail API from the user's own account (no SMTP app password),
/// and backups can go to Google Drive.
///
/// Google only lets a registered app ask for sign-in, so the user creates a free "Desktop app" OAuth client once in
/// Google Cloud Console and pastes its Client ID and secret here (the Settings page walks through it). For a desktop
/// app the "secret" isn't secret (Google says so); the real protection is PKCE + the loopback redirect.
///
/// Scopes: drive.file (only files this app created – it can't see the rest of the Drive), gmail.send (send only,
/// can't read mail), openid + email (to show which account is signed in).
/// </summary>
public static class GoogleAccount
{
    private const string AuthUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string Scopes = "openid email https://www.googleapis.com/auth/drive.file https://www.googleapis.com/auth/gmail.send";

    public static OAuthAccount Acc => AppSettings.Current.Google;
    public static bool IsSetUp => Acc.ClientId.Length > 0;
    public static bool SignedIn => Acc.SignedIn;

    public static async Task SignInAsync(CancellationToken ct)
    {
        if (!IsSetUp) throw new CloudException("Enter your Google Client ID and secret first (the steps are shown on this page).");
        var (verifier, challenge) = OAuth.Pkce();
        var state = OAuth.B64Url(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        var listener = OAuth.Listen();
        var redirect = $"http://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}";
        OAuth.OpenBrowser(AuthUrl + "?" + OAuth.Query(("client_id", Acc.ClientId), ("redirect_uri", redirect), ("response_type", "code"),
            ("scope", Scopes), ("code_challenge", challenge), ("code_challenge_method", "S256"), ("state", state),
            ("access_type", "offline"), ("prompt", "consent")));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var q = await OAuth.WaitForRedirectAsync(listener, state, timeout.Token);
        if (!q.TryGetValue("code", out var code)) throw new CloudException("Sign-in cancelled: " + (q.GetValueOrDefault("error") ?? "no code"));
        if (q.TryGetValue("scope", out var granted) && !granted.Contains("gmail.send") && !granted.Contains("drive.file"))
            throw new CloudException("Google didn't grant the permissions. Sign in again and leave the boxes ticked.");
        var tok = await OAuth.TokenRequestAsync(TokenUrl, new Dictionary<string, string>
        {
            ["code"] = code, ["client_id"] = Acc.ClientId, ["client_secret"] = Acc.ClientSecret,
            ["redirect_uri"] = redirect, ["grant_type"] = "authorization_code", ["code_verifier"] = verifier,
        }, ct);
        if (tok["refresh_token"] == null) throw new CloudException("Google didn't return a long-term sign-in. Remove PC Optimizer at myaccount.google.com/permissions and sign in again.");
        Acc.Store(tok);
        Acc.SignedInAt = DateTime.Now;
        Acc.Granted = q.GetValueOrDefault("scope") ?? tok["scope"]?.ToString() ?? "";
        var me = await OAuth.ReadJson(await SendAsync(HttpMethod.Get, "https://openidconnect.googleapis.com/v1/userinfo", null, ct), ct);
        Acc.Email = me?["email"]?.ToString() ?? "";
        Acc.Name = me?["name"]?.ToString() ?? "";
        AppSettings.Current.Save();
        ActivityLog.Add("Google", "Signed in as " + Acc.Email);
    }

    public static bool CanSendMail => SignedIn && (Acc.Granted.Length == 0 || Acc.Granted.Contains("gmail.send"));

    public static async Task<string> TokenAsync(CancellationToken ct)
    {
        if (!SignedIn) throw new CloudException("Not signed in to Google.");
        if (Acc.AccessToken != null && DateTime.UtcNow < Acc.AccessExpires) return Acc.AccessToken;
        var tok = await OAuth.TokenRequestAsync(TokenUrl, new Dictionary<string, string>
        {
            ["client_id"] = Acc.ClientId, ["client_secret"] = Acc.ClientSecret, ["refresh_token"] = Acc.Refresh, ["grant_type"] = "refresh_token",
        }, ct);
        Acc.Store(tok);
        AppSettings.Current.Save();
        return Acc.AccessToken!;
    }

    public static async Task<HttpResponseMessage> SendAsync(HttpMethod m, string url, HttpContent? body, CancellationToken ct, Action<HttpRequestMessage>? extra = null)
    {
        using var req = new HttpRequestMessage(m, url) { Content = body };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(ct));
        extra?.Invoke(req);
        return await OAuth.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    /// <summary>Sends a plain-text email from the signed-in account to <paramref name="to"/> (Gmail API, users.messages.send).</summary>
    public static async Task SendMailAsync(string to, string subject, string body, CancellationToken ct)
    {
        string Enc(string s) => s.All(c => c < 128) ? s : "=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(s)) + "?=";
        var mime = $"From: {Acc.Email}\r\nTo: {to}\r\nSubject: {Enc(subject)}\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=UTF-8\r\nContent-Transfer-Encoding: base64\r\n\r\n" +
                   Convert.ToBase64String(Encoding.UTF8.GetBytes(body), Base64FormattingOptions.InsertLineBreaks);
        var json = new JsonObject { ["raw"] = OAuth.B64Url(Encoding.UTF8.GetBytes(mime)) };
        using var resp = await SendAsync(HttpMethod.Post, "https://gmail.googleapis.com/gmail/v1/users/me/messages/send",
            new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        await OAuth.ReadJson(resp, ct);
    }

    public static void SignOut()
    {
        var refresh = Acc.Refresh;
        Acc.SignOut();
        ActivityLog.Add("Google", "Signed out");
        if (refresh.Length > 0) // tell Google to forget it too (best effort)
            _ = OAuth.Http.PostAsync("https://oauth2.googleapis.com/revoke", new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refresh }));
    }
}

/// <summary>Backups in the user's Google Drive, folder "PC Optimizer Backups" (created by the app; drive.file scope sees only that).</summary>
public sealed class GoogleDriveStore : IRemoteStore
{
    private const string Api = "https://www.googleapis.com/drive/v3/files";
    private string? _folderId;

    public async Task<string> TestAsync(CancellationToken ct)
    {
        await FolderAsync(ct);
        return $"Google Drive of {GoogleAccount.Acc.Email} → {VaultBackup.BackupFolderName}";
    }

    private async Task<string> FolderAsync(CancellationToken ct)
    {
        if (_folderId != null) return _folderId;
        var q = $"name='{VaultBackup.BackupFolderName}' and mimeType='application/vnd.google-apps.folder' and trashed=false";
        var j = await OAuth.ReadJson(await GoogleAccount.SendAsync(HttpMethod.Get, Api + "?" + OAuth.Query(("q", q), ("fields", "files(id)"), ("spaces", "drive")), null, ct), ct);
        var id = (j?["files"] as JsonArray)?.FirstOrDefault()?["id"]?.ToString();
        if (id == null)
        {
            var meta = new JsonObject { ["name"] = VaultBackup.BackupFolderName, ["mimeType"] = "application/vnd.google-apps.folder" };
            var c = await OAuth.ReadJson(await GoogleAccount.SendAsync(HttpMethod.Post, Api + "?fields=id", new StringContent(meta.ToJsonString(), Encoding.UTF8, "application/json"), ct), ct);
            id = c?["id"]?.ToString() ?? throw new CloudException("Couldn't create the backup folder in Google Drive.");
        }
        return _folderId = id;
    }

    /// <summary>Resumable upload in 8 MB pieces (a dropped connection resumes from the last piece Google confirmed).</summary>
    public async Task UploadAsync(string localFile, string name, Action<long>? progress, CancellationToken ct)
    {
        var folder = await FolderAsync(ct);
        await using var fs = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        long total = fs.Length;
        var meta = new JsonObject { ["name"] = name, ["parents"] = new JsonArray(folder) };
        string session;
        using (var start = await GoogleAccount.SendAsync(HttpMethod.Post, "https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&fields=id,size",
                   new StringContent(meta.ToJsonString(), Encoding.UTF8, "application/json"), ct,
                   r => { r.Headers.Add("X-Upload-Content-Type", "application/octet-stream"); r.Headers.Add("X-Upload-Content-Length", total.ToString()); }))
        {
            if (!start.IsSuccessStatusCode) await OAuth.ReadJson(start, ct);
            session = start.Headers.Location?.ToString() ?? throw new CloudException("Google Drive didn't start the upload.");
        }
        const int Piece = 8 << 20; // multiple of 256 KB
        var buf = new byte[Piece];
        long sent = 0;
        int retries = 0;
        while (true)
        {
            fs.Position = sent;
            int n = await Chunks.ReadChunk(fs, buf, (int)Math.Min(Piece, total - sent), ct);
            var content = new ByteArrayContent(buf, 0, n);
            content.Headers.ContentRange = n == 0 ? new ContentRangeHeaderValue(total) : new ContentRangeHeaderValue(sent, sent + n - 1, total);
            HttpResponseMessage resp;
            try { resp = await GoogleAccount.SendAsync(HttpMethod.Put, session, content, ct); }
            catch (HttpRequestException) when (++retries <= 5) { await Task.Delay(2000 * retries, ct); sent = await ConfirmedAsync(session, total, ct); continue; }
            using (resp)
            {
                if ((int)resp.StatusCode == 308)
                {
                    sent = resp.Headers.TryGetValues("Range", out var r) ? long.Parse(r.First().Split('-')[1]) + 1 : 0;
                    progress?.Invoke(sent); retries = 0; continue;
                }
                if ((int)resp.StatusCode >= 500 && ++retries <= 5) { await Task.Delay(2000 * retries, ct); sent = await ConfirmedAsync(session, total, ct); continue; }
                var j = await OAuth.ReadJson(resp, ct);
                if (j?["size"] is { } sz && long.Parse(sz.ToString()) != total) throw new CloudException("Google Drive stored a different size – the upload didn't verify.");
                progress?.Invoke(total);
                return;
            }
        }
    }

    private static async Task<long> ConfirmedAsync(string session, long total, CancellationToken ct)
    {
        var c = new ByteArrayContent(Array.Empty<byte>());
        c.Headers.ContentRange = new ContentRangeHeaderValue(total);
        using var resp = await GoogleAccount.SendAsync(HttpMethod.Put, session, c, ct);
        return (int)resp.StatusCode == 308 && resp.Headers.TryGetValues("Range", out var r) ? long.Parse(r.First().Split('-')[1]) + 1 : 0;
    }

    public async Task<List<RemoteFile>> ListAsync(CancellationToken ct)
    {
        var folder = await FolderAsync(ct);
        var list = new List<RemoteFile>();
        string? page = null;
        do
        {
            var url = Api + "?" + OAuth.Query(("q", $"'{folder}' in parents and trashed=false"), ("fields", "nextPageToken,files(id,name,size,modifiedTime)"), ("pageSize", "200"))
                      + (page != null ? "&pageToken=" + Uri.EscapeDataString(page) : "");
            var j = await OAuth.ReadJson(await GoogleAccount.SendAsync(HttpMethod.Get, url, null, ct), ct);
            foreach (var f in (j?["files"] as JsonArray) ?? new JsonArray())
                list.Add(new RemoteFile(f!["id"]!.ToString(), f["name"]!.ToString(), long.TryParse(f["size"]?.ToString(), out var s) ? s : 0,
                    DateTime.TryParse(f["modifiedTime"]?.ToString(), out var d) ? d.ToLocalTime() : DateTime.MinValue));
            page = j?["nextPageToken"]?.ToString();
        } while (page != null);
        return list;
    }

    public async Task DownloadAsync(RemoteFile f, string localFile, Action<long>? progress, CancellationToken ct)
    {
        using var resp = await GoogleAccount.SendAsync(HttpMethod.Get, $"{Api}/{f.Id}?alt=media", null, ct);
        await Chunks.DownloadTo(resp, localFile, progress, ct);
    }

    public async Task DeleteAsync(RemoteFile f, CancellationToken ct)
    {
        using var resp = await GoogleAccount.SendAsync(HttpMethod.Delete, $"{Api}/{f.Id}", null, ct);
        if (!resp.IsSuccessStatusCode && (int)resp.StatusCode != 404) await OAuth.ReadJson(resp, ct);
    }
}
