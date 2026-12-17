using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PCOptimizer.Services;

/// <summary>
/// "Sign in with …" for a desktop app (RFC 8252): the browser opens the provider's own sign-in page, the user signs in
/// there (PC Optimizer never sees the password), and the browser hands a one-time code back to a tiny listener on
/// 127.0.0.1. PKCE ties that code to this app instance, so another program catching it can't use it.
/// </summary>
public static class OAuth
{
    public static readonly HttpClient Http = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
    { Timeout = Timeout.InfiniteTimeSpan };

    static OAuth() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("PCOptimizer/2.14");

    public static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static (string verifier, string challenge) Pkce()
    {
        var v = B64Url(RandomNumberGenerator.GetBytes(32));
        return (v, B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(v))));
    }

    public static void OpenBrowser(string url) { if (!UserLaunch.Url(url)) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }

    /// <summary>Free port on 127.0.0.1 for the redirect.</summary>
    public static TcpListener Listen(int port = 0)
    {
        var l = new TcpListener(IPAddress.Loopback, port);
        l.Start();
        return l;
    }

    /// <summary>Waits for the browser to come back with ?code=…&amp;state=…; answers with a short "you can close this tab" page.</summary>
    public static async Task<Dictionary<string, string>> WaitForRedirectAsync(TcpListener listener, string state, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(ct);
                using var stream = client.GetStream();
                var buf = new byte[8192];
                int n = 0;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                while (n < buf.Length)
                {
                    int r = await stream.ReadAsync(buf.AsMemory(n), timeout.Token);
                    if (r <= 0) break;
                    n += r;
                    if (Encoding.ASCII.GetString(buf, 0, n).Contains("\r\n\r\n")) break;
                }
                var line = Encoding.ASCII.GetString(buf, 0, n).Split("\r\n")[0]; // GET /?code=…&state=… HTTP/1.1
                var parts = line.Split(' ');
                if (parts.Length < 2 || !parts[1].Contains('?')) { await Reply(stream, 404, "Not found"); continue; } // e.g. /favicon.ico
                var q = ParseQuery(parts[1][(parts[1].IndexOf('?') + 1)..]);
                if (!q.TryGetValue("state", out var st) || st != state) { await Reply(stream, 400, "This sign-in link doesn't belong to this window. Close this tab and try again from PC Optimizer."); continue; }
                bool ok = q.ContainsKey("code");
                await Reply(stream, 200, ok
                    ? "Signed in. You can close this tab and go back to PC Optimizer."
                    : "Sign-in was cancelled or refused (" + WebUtility.HtmlEncode(q.GetValueOrDefault("error_description") ?? q.GetValueOrDefault("error") ?? "unknown") + "). You can close this tab.");
                return q;
            }
        }
        finally { listener.Stop(); }
    }

    private static async Task Reply(NetworkStream s, int code, string text)
    {
        var html = $"<!doctype html><meta charset=utf-8><title>PC Optimizer</title><body style=\"font-family:Segoe UI,sans-serif;background:#16181d;color:#e8e8e8;display:flex;align-items:center;justify-content:center;height:90vh\"><div style=\"font-size:18px;max-width:520px;text-align:center\">{text}</div>";
        var body = Encoding.UTF8.GetBytes(html);
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {(code == 200 ? "OK" : "Error")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await s.WriteAsync(head);
        await s.WriteAsync(body);
    }

    public static Dictionary<string, string> ParseQuery(string q) =>
        q.Split('&', StringSplitOptions.RemoveEmptyEntries)
         .Select(p => p.Split('=', 2))
         .GroupBy(p => Uri.UnescapeDataString(p[0]))
         .ToDictionary(g => g.Key, g => Uri.UnescapeDataString((g.First().Length > 1 ? g.First()[1] : "").Replace('+', ' ')));

    public static string Query(params (string k, string v)[] kv) => string.Join("&", kv.Select(p => Uri.EscapeDataString(p.k) + "=" + Uri.EscapeDataString(p.v)));

    /// <summary>POSTs a form to a token endpoint; returns the JSON or throws with the provider's error text.</summary>
    public static async Task<JsonObject> TokenRequestAsync(string url, IEnumerable<KeyValuePair<string, string>> form, CancellationToken ct)
    {
        using var resp = await Http.PostAsync(url, new FormUrlEncodedContent(form), ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        JsonObject? j = null;
        try { j = JsonNode.Parse(text) as JsonObject; } catch { }
        if (!resp.IsSuccessStatusCode || j == null)
        {
            var err = j?["error_description"]?.ToString() ?? j?["error"]?.ToString() ?? text;
            throw new CloudException(err.Contains("invalid_grant") || (j?["error"]?.ToString() == "invalid_grant")
                ? "The sign-in has expired or was removed. Sign in again." : "Sign-in failed: " + Short(err));
        }
        return j;
    }

    public static string Short(string s) => s.Length > 300 ? s[..300] + "…" : s;

    public static async Task<JsonNode?> ReadJson(HttpResponseMessage resp, CancellationToken ct)
    {
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw new CloudException($"{(int)resp.StatusCode} {resp.ReasonPhrase}: {Short(text)}");
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }
}

public class CloudException(string message) : Exception(message);

/// <summary>An OAuth sign-in stored for this Windows user: the refresh token is DPAPI-protected; access tokens live only in memory.</summary>
public class OAuthAccount
{
    public string ClientId { get; set; } = "";
    public string ClientSecretProtected { get; set; } = "";
    public string RefreshProtected { get; set; } = "";
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime SignedInAt { get; set; }
    public string Granted { get; set; } = "";   // scopes the user actually allowed

    [System.Text.Json.Serialization.JsonIgnore] public string? AccessToken;
    [System.Text.Json.Serialization.JsonIgnore] public DateTime AccessExpires;

    [System.Text.Json.Serialization.JsonIgnore] public bool SignedIn => RefreshProtected.Length > 0;
    [System.Text.Json.Serialization.JsonIgnore] public string ClientSecret { get => AppSettings.Unprotect(ClientSecretProtected); set => ClientSecretProtected = AppSettings.Protect(value); }
    [System.Text.Json.Serialization.JsonIgnore] public string Refresh { get => AppSettings.Unprotect(RefreshProtected); set => RefreshProtected = AppSettings.Protect(value); }

    public void Store(JsonObject token)
    {
        AccessToken = token["access_token"]?.ToString();
        AccessExpires = DateTime.UtcNow.AddSeconds((token["expires_in"]?.GetValue<int>() ?? 3600) - 120);
        if (token["refresh_token"]?.ToString() is { Length: > 0 } r) Refresh = r; // providers may rotate it
    }

    public void SignOut()
    {
        RefreshProtected = ""; AccessToken = null; Email = ""; Name = "";
        AppSettings.Current.Save();
    }
}
