using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace PCOptimizer.Services;

/// <summary>
/// Dropbox (API v2). The user creates a free app once at dropbox.com/developers → "Scoped access" → "App folder",
/// ticks files.content.write + files.content.read on the Permissions tab, and pastes the App key here.
/// Sign-in: the browser shows Dropbox's page, then a code the user pastes back (Dropbox's own flow for desktop apps
/// without a redirect). PKCE, so no app secret is needed. The app only sees Dropbox\Apps\&lt;app name&gt;.
/// </summary>
public sealed class DropboxStore : IRemoteStore
{
    public static OAuthAccount Acc => AppSettings.Current.Dropbox;
    private static string _pendingVerifier = "";

    /// <summary>Step 1: opens the browser. Step 2 is <see cref="FinishSignInAsync"/> with the code Dropbox shows.</summary>
    public static void StartSignIn()
    {
        if (Acc.ClientId.Length == 0) throw new CloudException("Enter the Dropbox App key first (the steps are shown on this page).");
        var (verifier, challenge) = OAuth.Pkce();
        _pendingVerifier = verifier;
        OAuth.OpenBrowser("https://www.dropbox.com/oauth2/authorize?" + OAuth.Query(("client_id", Acc.ClientId), ("response_type", "code"),
            ("code_challenge", challenge), ("code_challenge_method", "S256"), ("token_access_type", "offline")));
    }

    public static async Task FinishSignInAsync(string code, CancellationToken ct)
    {
        if (_pendingVerifier.Length == 0) throw new CloudException("Click \"Sign in\" first.");
        var tok = await OAuth.TokenRequestAsync("https://api.dropboxapi.com/oauth2/token", new Dictionary<string, string>
        {
            ["code"] = code.Trim(), ["grant_type"] = "authorization_code", ["client_id"] = Acc.ClientId, ["code_verifier"] = _pendingVerifier,
        }, ct);
        _pendingVerifier = "";
        Acc.Store(tok);
        Acc.SignedInAt = DateTime.Now;
        var me = await Rpc("users/get_current_account", null, ct);
        Acc.Email = me?["email"]?.ToString() ?? "";
        Acc.Name = me?["name"]?["display_name"]?.ToString() ?? "";
        AppSettings.Current.Save();
        ActivityLog.Add("Dropbox", "Signed in as " + Acc.Email);
    }

    private static async Task<string> TokenAsync(CancellationToken ct)
    {
        if (!Acc.SignedIn) throw new CloudException("Not signed in to Dropbox.");
        if (Acc.AccessToken != null && DateTime.UtcNow < Acc.AccessExpires) return Acc.AccessToken;
        var tok = await OAuth.TokenRequestAsync("https://api.dropboxapi.com/oauth2/token", new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = Acc.Refresh, ["client_id"] = Acc.ClientId,
        }, ct);
        Acc.Store(tok);
        AppSettings.Current.Save();
        return Acc.AccessToken!;
    }

    public static void SignOut() { Acc.SignOut(); ActivityLog.Add("Dropbox", "Signed out"); }

    /// <summary>Dropbox-API-Arg must be ASCII: anything else as \uXXXX.</summary>
    private static string Arg(JsonObject j)
    {
        var sb = new StringBuilder();
        foreach (var c in j.ToJsonString()) sb.Append(c < 128 ? c.ToString() : $"\\u{(int)c:x4}");
        return sb.ToString();
    }

    private static async Task<JsonNode?> Rpc(string endpoint, JsonObject? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.dropboxapi.com/2/" + endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(ct));
        if (body != null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await OAuth.Http.SendAsync(req, ct);
        return await OAuth.ReadJson(resp, ct);
    }

    private static async Task<HttpResponseMessage> Content(string endpoint, JsonObject arg, HttpContent? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://content.dropboxapi.com/2/" + endpoint) { Content = body };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(ct));
        req.Headers.TryAddWithoutValidation("Dropbox-API-Arg", Arg(arg));
        if (body != null) body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return await OAuth.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    public async Task<string> TestAsync(CancellationToken ct)
    {
        await Rpc("files/list_folder", new JsonObject { ["path"] = "" }, ct);
        return $"Dropbox of {Acc.Email} → Apps folder";
    }

    /// <summary>Upload session: 8 MB pieces (multiples of 4 MB), then commit.</summary>
    public async Task UploadAsync(string localFile, string name, Action<long>? progress, CancellationToken ct)
    {
        await using var fs = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        long total = fs.Length, sent = 0;
        const int Piece = 8 << 20;
        var buf = new byte[Piece];
        string sessionId;
        using (var start = await Content("files/upload_session/start", new JsonObject { ["close"] = false }, new ByteArrayContent(Array.Empty<byte>()), ct))
            sessionId = (await OAuth.ReadJson(start, ct))?["session_id"]?.ToString() ?? throw new CloudException("Dropbox didn't start the upload.");
        while (sent < total)
        {
            int n = await Chunks.ReadChunk(fs, buf, (int)Math.Min(Piece, total - sent), ct);
            var arg = new JsonObject { ["cursor"] = new JsonObject { ["session_id"] = sessionId, ["offset"] = sent }, ["close"] = false };
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using var resp = await Content("files/upload_session/append_v2", arg, new ByteArrayContent(buf, 0, n), ct);
                    if ((int)resp.StatusCode >= 500 && attempt < 5) { await Task.Delay(2000 * attempt, ct); continue; }
                    await OAuth.ReadJson(resp, ct);
                    break;
                }
                catch (HttpRequestException) when (attempt < 5) { await Task.Delay(2000 * attempt, ct); arg = (JsonObject)arg.DeepClone(); }
            }
            sent += n;
            progress?.Invoke(sent);
        }
        var finish = new JsonObject
        {
            ["cursor"] = new JsonObject { ["session_id"] = sessionId, ["offset"] = total },
            ["commit"] = new JsonObject { ["path"] = "/" + name, ["mode"] = "overwrite", ["mute"] = true },
        };
        using var done = await Content("files/upload_session/finish", finish, new ByteArrayContent(Array.Empty<byte>()), ct);
        var meta = await OAuth.ReadJson(done, ct);
        if (meta?["size"] is { } sz && sz.GetValue<long>() != total) throw new CloudException("Dropbox stored a different size – the upload didn't verify.");
    }

    public async Task<List<RemoteFile>> ListAsync(CancellationToken ct)
    {
        var list = new List<RemoteFile>();
        var j = await Rpc("files/list_folder", new JsonObject { ["path"] = "", ["limit"] = 2000 }, ct);
        while (true)
        {
            foreach (var e in (j?["entries"] as JsonArray) ?? new JsonArray())
                if (e?[".tag"]?.ToString() == "file")
                    list.Add(new RemoteFile(e["path_lower"]!.ToString(), e["name"]!.ToString(), e["size"]?.GetValue<long>() ?? 0,
                        DateTime.TryParse(e["server_modified"]?.ToString(), out var d) ? d.ToLocalTime() : DateTime.MinValue));
            if (j?["has_more"]?.GetValue<bool>() != true) break;
            j = await Rpc("files/list_folder/continue", new JsonObject { ["cursor"] = j["cursor"]!.ToString() }, ct);
        }
        return list;
    }

    public async Task DownloadAsync(RemoteFile f, string localFile, Action<long>? progress, CancellationToken ct)
    {
        using var resp = await Content("files/download", new JsonObject { ["path"] = f.Id }, null, ct);
        await Chunks.DownloadTo(resp, localFile, progress, ct);
    }

    public Task DeleteAsync(RemoteFile f, CancellationToken ct) => Rpc("files/delete_v2", new JsonObject { ["path"] = f.Id }, ct);
}
