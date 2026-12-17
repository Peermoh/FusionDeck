using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace PCOptimizer.Services;

/// <summary>
/// WebDAV: Nextcloud / ownCloud, Koofr, Yandex Disk, pCloud (EU/US WebDAV), Synology/QNAP NAS, Box (WebDAV) …
/// Username + password (an app password where the service offers one). HTTPS only, except for addresses on the local network.
/// </summary>
public sealed class WebDavStore : IRemoteStore
{
    private readonly Uri _base;
    private readonly string _auth;

    public WebDavStore(string url, string user, string password)
    {
        if (!url.EndsWith('/')) url += "/";
        _base = new Uri(url);
        if (_base.Scheme != Uri.UriSchemeHttps && !IsLocal(_base))
            throw new CloudException("Use an https:// address – over plain http the password and backups would cross the internet unprotected.");
        _auth = Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password));
    }

    private static bool IsLocal(Uri u) =>
        u.IsLoopback || u.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
        (System.Net.IPAddress.TryParse(u.Host, out var ip) && (ip.ToString().StartsWith("192.168.") || ip.ToString().StartsWith("10.") ||
            (ip.GetAddressBytes() is [172, var b, ..] && b >= 16 && b <= 31)));

    private HttpRequestMessage Req(HttpMethod m, Uri u, HttpContent? c = null)
    {
        var r = new HttpRequestMessage(m, u) { Content = c };
        r.Headers.Authorization = new AuthenticationHeaderValue("Basic", _auth);
        return r;
    }

    private Uri Item(string name) => new(_base, Uri.EscapeDataString(name));

    private async Task EnsureFolder(CancellationToken ct)
    {
        using var probe = await OAuth.Http.SendAsync(Req(new HttpMethod("PROPFIND"), _base, Depth0()), ct);
        if (probe.IsSuccessStatusCode || (int)probe.StatusCode == 207) return;
        if ((int)probe.StatusCode == 401) throw new CloudException("The server refused the username or password.");
        using var mk = await OAuth.Http.SendAsync(Req(new HttpMethod("MKCOL"), _base), ct);
        if (!mk.IsSuccessStatusCode && (int)mk.StatusCode != 405)
            throw new CloudException($"Couldn't create the folder {_base}: {(int)mk.StatusCode} {mk.ReasonPhrase}");
    }

    private static StringContent Depth0() => new("<?xml version=\"1.0\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:resourcetype/></d:prop></d:propfind>", Encoding.UTF8, "application/xml");

    public async Task<string> TestAsync(CancellationToken ct)
    {
        await EnsureFolder(ct);
        await ListAsync(ct);
        return _base.ToString();
    }

    public async Task UploadAsync(string localFile, string name, Action<long>? progress, CancellationToken ct)
    {
        await EnsureFolder(ct);
        await using var fs = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        long total = fs.Length;
        var content = new StreamContent(new ProgressStream(fs, progress), 1 << 20);
        content.Headers.ContentLength = total;
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var resp = await OAuth.Http.SendAsync(Req(HttpMethod.Put, Item(name), content), ct);
        if (!resp.IsSuccessStatusCode) throw new CloudException($"Upload refused: {(int)resp.StatusCode} {resp.ReasonPhrase}");
        var stored = (await ListAsync(ct)).FirstOrDefault(f => f.Name == name);
        if (stored != null && stored.Size > 0 && stored.Size != total) throw new CloudException("The server stored a different size – the upload didn't verify.");
        progress?.Invoke(total);
    }

    public async Task<List<RemoteFile>> ListAsync(CancellationToken ct)
    {
        var body = new StringContent("<?xml version=\"1.0\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:getcontentlength/><d:getlastmodified/><d:resourcetype/></d:prop></d:propfind>", Encoding.UTF8, "application/xml");
        var req = Req(new HttpMethod("PROPFIND"), _base, body);
        req.Headers.Add("Depth", "1");
        using var resp = await OAuth.Http.SendAsync(req, ct);
        if ((int)resp.StatusCode == 404) return new();
        if ((int)resp.StatusCode != 207) throw new CloudException($"Listing failed: {(int)resp.StatusCode} {resp.ReasonPhrase}");
        return ParseMultistatus(await resp.Content.ReadAsStringAsync(ct), _base);
    }

    /// <summary>PROPFIND answer → files directly in the folder (public for tests).</summary>
    public static List<RemoteFile> ParseMultistatus(string xml, Uri baseUri)
    {
        XNamespace d = "DAV:";
        var list = new List<RemoteFile>();
        foreach (var r in XDocument.Parse(xml).Descendants(d + "response"))
        {
            var href = r.Element(d + "href")?.Value ?? "";
            var prop = r.Descendants(d + "prop").FirstOrDefault();
            if (prop == null || prop.Element(d + "resourcetype")?.Element(d + "collection") != null) continue;
            var abs = new Uri(baseUri, href);
            var name = Uri.UnescapeDataString(abs.AbsolutePath.TrimEnd('/').Split('/').Last());
            long.TryParse(prop.Element(d + "getcontentlength")?.Value, out var size);
            DateTime.TryParse(prop.Element(d + "getlastmodified")?.Value, out var mod);
            list.Add(new RemoteFile(name, name, size, mod));
        }
        return list;
    }

    public async Task DownloadAsync(RemoteFile f, string localFile, Action<long>? progress, CancellationToken ct)
    {
        using var resp = await OAuth.Http.SendAsync(Req(HttpMethod.Get, Item(f.Id)), HttpCompletionOption.ResponseHeadersRead, ct);
        await Chunks.DownloadTo(resp, localFile, progress, ct);
    }

    public async Task DeleteAsync(RemoteFile f, CancellationToken ct)
    {
        using var resp = await OAuth.Http.SendAsync(Req(HttpMethod.Delete, Item(f.Id)), ct);
        if (!resp.IsSuccessStatusCode && (int)resp.StatusCode != 404) throw new CloudException($"Delete failed: {(int)resp.StatusCode}");
    }
}
