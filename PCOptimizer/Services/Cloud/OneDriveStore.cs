using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace PCOptimizer.Services;

/// <summary>
/// OneDrive through Microsoft Graph. The user registers a free app once (Azure portal → App registrations →
/// "Personal Microsoft accounts" (+ work/school if wanted) → platform "Mobile and desktop" with redirect http://localhost)
/// and pastes its Application (client) ID. Public client: no secret. Scope Files.ReadWrite.AppFolder: the app can only
/// use its own folder, OneDrive\Apps\&lt;app name&gt;, and sees nothing else.
/// </summary>
public sealed class OneDriveStore : IRemoteStore
{
    private const string Authority = "https://login.microsoftonline.com/common/oauth2/v2.0";
    private const string Scopes = "Files.ReadWrite.AppFolder User.Read offline_access";
    private const string Graph = "https://graph.microsoft.com/v1.0";

    public static OAuthAccount Acc => AppSettings.Current.OneDrive;

    public static async Task SignInAsync(CancellationToken ct)
    {
        if (Acc.ClientId.Length == 0) throw new CloudException("Enter the OneDrive Application (client) ID first (the steps are shown on this page).");
        var (verifier, challenge) = OAuth.Pkce();
        var state = OAuth.B64Url(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        var listener = OAuth.Listen();
        var redirect = $"http://localhost:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}"; // Microsoft accepts any port for http://localhost
        OAuth.OpenBrowser(Authority + "/authorize?" + OAuth.Query(("client_id", Acc.ClientId), ("response_type", "code"), ("redirect_uri", redirect),
            ("response_mode", "query"), ("scope", Scopes), ("state", state), ("code_challenge", challenge), ("code_challenge_method", "S256"), ("prompt", "select_account")));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var q = await OAuth.WaitForRedirectAsync(listener, state, timeout.Token);
        if (!q.TryGetValue("code", out var code)) throw new CloudException("Sign-in cancelled: " + (q.GetValueOrDefault("error_description") ?? q.GetValueOrDefault("error") ?? "no code"));
        var tok = await OAuth.TokenRequestAsync(Authority + "/token", new Dictionary<string, string>
        {
            ["client_id"] = Acc.ClientId, ["code"] = code, ["redirect_uri"] = redirect, ["grant_type"] = "authorization_code",
            ["code_verifier"] = verifier, ["scope"] = Scopes,
        }, ct);
        Acc.Store(tok);
        Acc.SignedInAt = DateTime.Now;
        var me = await OAuth.ReadJson(await SendAsync(HttpMethod.Get, Graph + "/me?$select=displayName,userPrincipalName,mail", null, ct), ct);
        Acc.Email = me?["mail"]?.ToString() is { Length: > 0 } m ? m : me?["userPrincipalName"]?.ToString() ?? "";
        Acc.Name = me?["displayName"]?.ToString() ?? "";
        AppSettings.Current.Save();
        ActivityLog.Add("OneDrive", "Signed in as " + Acc.Email);
    }

    private static async Task<string> TokenAsync(CancellationToken ct)
    {
        if (!Acc.SignedIn) throw new CloudException("Not signed in to OneDrive.");
        if (Acc.AccessToken != null && DateTime.UtcNow < Acc.AccessExpires) return Acc.AccessToken;
        var tok = await OAuth.TokenRequestAsync(Authority + "/token", new Dictionary<string, string>
        {
            ["client_id"] = Acc.ClientId, ["refresh_token"] = Acc.Refresh, ["grant_type"] = "refresh_token", ["scope"] = Scopes,
        }, ct);
        Acc.Store(tok);
        AppSettings.Current.Save();
        return Acc.AccessToken!;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpMethod m, string url, HttpContent? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(m, url) { Content = body };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(ct));
        return await OAuth.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    public static void SignOut() { Acc.SignOut(); ActivityLog.Add("OneDrive", "Signed out"); }

    public async Task<string> TestAsync(CancellationToken ct)
    {
        var j = await OAuth.ReadJson(await SendAsync(HttpMethod.Get, Graph + "/me/drive/special/approot?$select=name,webUrl", null, ct), ct);
        return $"OneDrive of {Acc.Email} → Apps\\{j?["name"]}";
    }

    /// <summary>Upload session; pieces must be multiples of 320 KiB.</summary>
    public async Task UploadAsync(string localFile, string name, Action<long>? progress, CancellationToken ct)
    {
        var body = new JsonObject { ["item"] = new JsonObject { ["@microsoft.graph.conflictBehavior"] = "replace" } };
        var j = await OAuth.ReadJson(await SendAsync(HttpMethod.Post, $"{Graph}/me/drive/special/approot:/{Uri.EscapeDataString(name)}:/createUploadSession",
            new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct), ct);
        var url = j?["uploadUrl"]?.ToString() ?? throw new CloudException("OneDrive didn't start the upload.");
        await using var fs = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        long total = fs.Length, sent = 0;
        const int Piece = 320 * 1024 * 32; // 10 MiB
        var buf = new byte[Piece];
        int retries = 0;
        try
        {
            if (total == 0) throw new CloudException("Nothing to upload.");
            while (true)
            {
                fs.Position = sent;
                int n = await Chunks.ReadChunk(fs, buf, (int)Math.Min(Piece, total - sent), ct);
                var content = new ByteArrayContent(buf, 0, n);
                content.Headers.ContentRange = new ContentRangeHeaderValue(sent, sent + n - 1, total);
                HttpResponseMessage resp;
                try { resp = await OAuth.Http.PutAsync(url, content, ct); } // the upload URL carries its own authorisation
                catch (HttpRequestException) when (++retries <= 5) { await Task.Delay(2000 * retries, ct); sent = await NextAsync(url, ct) ?? sent; continue; }
                using (resp)
                {
                    if ((int)resp.StatusCode is 200 or 201) { progress?.Invoke(total); return; }
                    if ((int)resp.StatusCode == 202)
                    {
                        var r = await OAuth.ReadJson(resp, ct);
                        sent = long.Parse(((r?["nextExpectedRanges"] as JsonArray)?.FirstOrDefault()?.ToString() ?? $"{sent + n}-").Split('-')[0]);
                        progress?.Invoke(sent); retries = 0; continue;
                    }
                    if ((int)resp.StatusCode >= 500 && ++retries <= 5) { await Task.Delay(2000 * retries, ct); sent = await NextAsync(url, ct) ?? sent; continue; }
                    await OAuth.ReadJson(resp, ct);
                    throw new CloudException("OneDrive refused the upload: " + resp.StatusCode);
                }
            }
        }
        catch { try { await OAuth.Http.DeleteAsync(url, CancellationToken.None); } catch { } throw; }
    }

    private static async Task<long?> NextAsync(string url, CancellationToken ct)
    {
        try
        {
            var r = await OAuth.ReadJson(await OAuth.Http.GetAsync(url, ct), ct);
            return long.Parse(((r?["nextExpectedRanges"] as JsonArray)?.FirstOrDefault()?.ToString() ?? "").Split('-')[0]);
        }
        catch { return null; }
    }

    public async Task<List<RemoteFile>> ListAsync(CancellationToken ct)
    {
        var list = new List<RemoteFile>();
        string? url = Graph + "/me/drive/special/approot/children?$select=id,name,size,lastModifiedDateTime,file&$top=200";
        while (url != null)
        {
            var j = await OAuth.ReadJson(await SendAsync(HttpMethod.Get, url, null, ct), ct);
            foreach (var f in (j?["value"] as JsonArray) ?? new JsonArray())
                if (f?["file"] != null)
                    list.Add(new RemoteFile(f["id"]!.ToString(), f["name"]!.ToString(), f["size"]?.GetValue<long>() ?? 0,
                        DateTime.TryParse(f["lastModifiedDateTime"]?.ToString(), out var d) ? d.ToLocalTime() : DateTime.MinValue));
            url = j?["@odata.nextLink"]?.ToString();
        }
        return list;
    }

    public async Task DownloadAsync(RemoteFile f, string localFile, Action<long>? progress, CancellationToken ct)
    {
        using var resp = await SendAsync(HttpMethod.Get, $"{Graph}/me/drive/items/{f.Id}/content", null, ct);
        await Chunks.DownloadTo(resp, localFile, progress, ct);
    }

    public async Task DeleteAsync(RemoteFile f, CancellationToken ct)
    {
        using var resp = await SendAsync(HttpMethod.Delete, $"{Graph}/me/drive/items/{f.Id}", null, ct);
        if (!resp.IsSuccessStatusCode && (int)resp.StatusCode != 404) await OAuth.ReadJson(resp, ct);
    }
}
