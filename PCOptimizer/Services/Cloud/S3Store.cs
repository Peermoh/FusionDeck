using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace PCOptimizer.Services;

/// <summary>
/// S3-compatible object storage: Backblaze B2, Cloudflare R2, Wasabi, AWS S3, MinIO, iDrive e2 …
/// Endpoint + region + bucket + access key/secret (an application key limited to that bucket is best).
/// Requests are signed with AWS Signature V4 (path-style URLs, which every one of these accepts).
/// Files are put under "PC Optimizer Backups/" in the bucket. Big backups go up in 64 MB parts.
/// </summary>
public sealed class S3Store : IRemoteStore
{
    private readonly Uri _endpoint;
    private readonly string _region, _bucket, _key, _secret;
    private const string Prefix = VaultBackup.BackupFolderName + "/";
    private const long PartSize = 64L << 20;

    public S3Store(string endpoint, string region, string bucket, string accessKey, string secret)
    {
        if (!endpoint.Contains("://")) endpoint = "https://" + endpoint;
        _endpoint = new Uri(endpoint.TrimEnd('/'));
        if (_endpoint.Scheme != Uri.UriSchemeHttps) throw new CloudException("Use an https:// endpoint.");
        _region = region.Length > 0 ? region : "us-east-1";
        _bucket = bucket; _key = accessKey; _secret = secret;
    }

    /// <summary>Well-known endpoints, for the "add" form.</summary>
    public static readonly (string name, string endpoint, string regionHint)[] Presets =
    {
        ("Backblaze B2", "https://s3.<region>.backblazeb2.com", "us-west-004 (shown on the bucket page)"),
        ("Cloudflare R2", "https://<account id>.r2.cloudflarestorage.com", "auto"),
        ("Wasabi", "https://s3.<region>.wasabisys.com", "us-east-1, eu-central-1 …"),
        ("Amazon S3", "https://s3.<region>.amazonaws.com", "us-east-1, eu-west-1 …"),
        ("Other (MinIO, iDrive e2 …)", "https://", ""),
    };

    // ---------- Signature V4 ----------

    public static string UriEncode(string s, bool keepSlash)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            char c = (char)b;
            if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_' or '.' or '~' || (keepSlash && c == '/')) sb.Append(c);
            else sb.Append('%').Append(b.ToString("X2"));
        }
        return sb.ToString();
    }

    private static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));
    public static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    /// <summary>
    /// Returns the Authorization header value. <paramref name="headers"/> must contain every header to sign (host,
    /// x-amz-date, x-amz-content-sha256, …), names in lowercase. Public so it can be checked against AWS's published examples.
    /// </summary>
    public static string Sign(string method, string encodedPath, SortedDictionary<string, string> query, SortedDictionary<string, string> headers,
        string payloadHash, string accessKey, string secret, string region, DateTime utc, string service = "s3")
    {
        var date = utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var canonicalQuery = string.Join("&", query.Select(kv => (UriEncode(kv.Key, false), UriEncode(kv.Value, false))).OrderBy(p => p.Item1, StringComparer.Ordinal).Select(p => p.Item1 + "=" + p.Item2));
        var canonicalHeaders = string.Concat(headers.Select(h => h.Key + ":" + h.Value.Trim() + "\n"));
        var signed = string.Join(";", headers.Keys);
        var canonical = $"{method}\n{encodedPath}\n{canonicalQuery}\n{canonicalHeaders}\n{signed}\n{payloadHash}";
        var scope = $"{date}/{region}/{service}/aws4_request";
        var toSign = $"AWS4-HMAC-SHA256\n{utc:yyyyMMdd'T'HHmmss'Z'}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        var k = Hmac(Hmac(Hmac(Hmac(Encoding.UTF8.GetBytes("AWS4" + secret), date), region), service), "aws4_request");
        return $"AWS4-HMAC-SHA256 Credential={accessKey}/{scope}, SignedHeaders={signed}, Signature={Hex(Hmac(k, toSign))}";
    }

    private const string Unsigned = "UNSIGNED-PAYLOAD";

    private async Task<HttpResponseMessage> Send(HttpMethod m, string objectKey, SortedDictionary<string, string>? query, HttpContent? body, CancellationToken ct,
        string payloadHash = Unsigned, HttpCompletionOption opt = HttpCompletionOption.ResponseContentRead)
    {
        query ??= new SortedDictionary<string, string>(StringComparer.Ordinal);
        var basePath = _endpoint.AbsolutePath.TrimEnd('/');
        var path = basePath + "/" + UriEncode(_bucket, false) + (objectKey.Length > 0 ? "/" + UriEncode(objectKey, true) : "");
        var utc = DateTime.UtcNow;
        var host = _endpoint.IsDefaultPort ? _endpoint.Host : $"{_endpoint.Host}:{_endpoint.Port}";
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = host, ["x-amz-content-sha256"] = payloadHash, ["x-amz-date"] = utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture),
        };
        var auth = Sign(m.Method, path, query, headers, payloadHash, _key, _secret, _region, utc);
        var qs = string.Join("&", query.Select(kv => UriEncode(kv.Key, false) + "=" + UriEncode(kv.Value, false)));
        var url = _endpoint.GetLeftPart(UriPartial.Authority) + path + (qs.Length > 0 ? "?" + qs : "");
        var req = new HttpRequestMessage(m, new Uri(url, UriKind.Absolute)) { Content = body };
        req.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
        req.Headers.TryAddWithoutValidation("x-amz-date", headers["x-amz-date"]);
        req.Headers.TryAddWithoutValidation("Authorization", auth);
        return await OAuth.Http.SendAsync(req, opt, ct);
    }

    private static async Task<XDocument?> Check(HttpResponseMessage resp, CancellationToken ct)
    {
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            string msg = text;
            try { var x = XDocument.Parse(text); msg = (x.Root?.Element("Code")?.Value + ": " + x.Root?.Element("Message")?.Value).Trim(':', ' '); } catch { }
            throw new CloudException($"{(int)resp.StatusCode}: {OAuth.Short(msg)}");
        }
        return text.Length > 0 && text.TrimStart().StartsWith('<') ? XDocument.Parse(text) : null;
    }

    public async Task<string> TestAsync(CancellationToken ct)
    {
        await ListAsync(ct);
        return $"{_endpoint.Host} → bucket {_bucket}/{Prefix}";
    }

    public async Task UploadAsync(string localFile, string name, Action<long>? progress, CancellationToken ct)
    {
        long total = new FileInfo(localFile).Length;
        var key = Prefix + name;
        if (total <= PartSize)
        {
            await using var fs = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            var c = new StreamContent(new ProgressStream(fs, progress), 1 << 20);
            c.Headers.ContentLength = total;
            using var r = await Send(HttpMethod.Put, key, null, c, ct);
            await Check(r, ct);
        }
        else await Multipart(localFile, key, total, progress, ct);
        var stored = (await ListAsync(ct)).FirstOrDefault(f => f.Name == name);
        if (stored == null || stored.Size != total) throw new CloudException("The bucket doesn't show the backup at the right size – the upload didn't verify.");
        progress?.Invoke(total);
    }

    private async Task Multipart(string localFile, string key, long total, Action<long>? progress, CancellationToken ct)
    {
        string uploadId;
        using (var r = await Send(HttpMethod.Post, key, Q(("uploads", "")), null, ct))
            uploadId = (await Check(r, ct))?.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "UploadId")?.Value ?? throw new CloudException("The storage didn't start the upload.");
        var etags = new List<string>();
        try
        {
            await using var fs = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            var buf = new byte[PartSize];
            long sent = 0;
            for (int part = 1; sent < total; part++)
            {
                fs.Position = sent;
                int n = await Chunks.ReadChunk(fs, buf, (int)Math.Min(PartSize, total - sent), ct);
                var hash = Hex(SHA256.HashData(buf.AsSpan(0, n)));
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        using var r = await Send(HttpMethod.Put, key, Q(("partNumber", part.ToString()), ("uploadId", uploadId)), new ByteArrayContent(buf, 0, n), ct, hash);
                        if ((int)r.StatusCode >= 500 && attempt < 5) { await Task.Delay(2000 * attempt, ct); continue; }
                        await Check(r, ct);
                        etags.Add(r.Headers.ETag?.Tag ?? (r.Headers.TryGetValues("ETag", out var e) ? e.First() : throw new CloudException("No ETag for a part.")));
                        break;
                    }
                    catch (HttpRequestException) when (attempt < 5) { await Task.Delay(2000 * attempt, ct); }
                }
                sent += n;
                progress?.Invoke(sent);
            }
            var xml = new XElement("CompleteMultipartUpload", etags.Select((t, i) => new XElement("Part", new XElement("PartNumber", i + 1), new XElement("ETag", t))));
            var bodyBytes = Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting));
            using var done = await Send(HttpMethod.Post, key, Q(("uploadId", uploadId)), new ByteArrayContent(bodyBytes), ct, Hex(SHA256.HashData(bodyBytes)));
            var doc = await Check(done, ct);
            if (doc?.Root?.Name.LocalName == "Error") throw new CloudException("The storage couldn't finish the upload: " + doc.Root.Value);
        }
        catch
        {
            try { using var _ = await Send(HttpMethod.Delete, key, Q(("uploadId", uploadId)), null, CancellationToken.None); } catch { }
            throw;
        }
    }

    private static SortedDictionary<string, string> Q(params (string k, string v)[] kv)
    {
        var d = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in kv) d[k] = v;
        return d;
    }

    public async Task<List<RemoteFile>> ListAsync(CancellationToken ct)
    {
        var list = new List<RemoteFile>();
        string? token = null;
        do
        {
            var q = Q(("list-type", "2"), ("prefix", Prefix));
            if (token != null) q["continuation-token"] = token;
            using var r = await Send(HttpMethod.Get, "", q, null, ct, Hex(SHA256.HashData(Array.Empty<byte>())));
            var doc = await Check(r, ct);
            list.AddRange(ParseList(doc!));
            token = doc!.Root!.Elements().FirstOrDefault(e => e.Name.LocalName == "NextContinuationToken")?.Value;
        } while (token != null);
        return list;
    }

    public static List<RemoteFile> ParseList(XDocument doc) =>
        doc.Root!.Elements().Where(e => e.Name.LocalName == "Contents").Select(c =>
        {
            string V(string n) => c.Elements().FirstOrDefault(e => e.Name.LocalName == n)?.Value ?? "";
            var key = V("Key");
            return new RemoteFile(key, key[(key.LastIndexOf('/') + 1)..], long.TryParse(V("Size"), out var s) ? s : 0,
                DateTime.TryParse(V("LastModified"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var d) ? d.ToLocalTime() : DateTime.MinValue);
        }).Where(f => f.Name.Length > 0).ToList();

    public async Task DownloadAsync(RemoteFile f, string localFile, Action<long>? progress, CancellationToken ct)
    {
        using var r = await Send(HttpMethod.Get, f.Id, null, null, ct, Hex(SHA256.HashData(Array.Empty<byte>())), HttpCompletionOption.ResponseHeadersRead);
        await Chunks.DownloadTo(r, localFile, progress, ct);
    }

    public async Task DeleteAsync(RemoteFile f, CancellationToken ct)
    {
        using var r = await Send(HttpMethod.Delete, f.Id, null, null, ct, Hex(SHA256.HashData(Array.Empty<byte>())));
        if ((int)r.StatusCode != 404) await Check(r, ct);
    }
}
