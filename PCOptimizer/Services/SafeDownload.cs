using System.Net;
using System.Net.Http;

namespace PCOptimizer.Services;

/// <summary>
/// Opens a direct HTTPS download and follows redirects one hop at a time, so every hop can be checked:
/// at most 5 redirects, HTTPS only (a redirect to http:// or any other scheme is refused, never followed),
/// no user names or passwords in addresses. The caller gets the final address, its host and the file name
/// (from the server's Content-Disposition header, else the last part of the final address) before saving anything.
/// </summary>
internal sealed class SafeDownload : IDisposable
{
    public const int MaxRedirects = 5;

    internal sealed class Refused(string message) : Exception(message);

    readonly HttpClient http;
    public HttpResponseMessage Response { get; private set; } = null!;
    public Uri FinalUri { get; private set; } = null!;
    public List<Uri> Hops { get; } = new();
    public string FileName { get; private set; } = "download.bin";
    public long? Length => Response.Content.Headers.ContentLength;
    public string? ContentType => Response.Content.Headers.ContentType?.MediaType;

    SafeDownload()
    {
        // Redirects are followed by hand below, so each hop is checked before it is requested.
        http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(20) })
        { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("FusionDeck-Download/1.0");
    }

    /// <summary>Checks an address typed by the user. Returns null when fine, else a plain-English reason.</summary>
    internal static string? Problem(Uri uri) =>
        uri.Scheme != Uri.UriSchemeHttps ? "Only HTTPS addresses are allowed (the address must start with https://)." :
        uri.UserInfo.Length != 0 ? "Remove the user name or password from the address." :
        null;

    /// <summary>Requests <paramref name="start"/>, following up to 5 HTTPS redirects, and stops when the file's headers arrive.</summary>
    internal static async Task<SafeDownload> OpenAsync(Uri start, IProgress<string>? progress, CancellationToken token)
    {
        var d = new SafeDownload();
        try
        {
            var uri = start;
            for (int hop = 0; ; hop++)
            {
                if (Problem(uri) is { } why) throw new Refused(hop == 0 ? why : $"The link redirected to {Show(uri)}. {why} The download was stopped for safety.");
                progress?.Report(hop == 0 ? $"Connecting to {uri.Host}…" : $"Following redirect {hop} of up to {MaxRedirects} → {uri.Host}…");
                var request = new HttpRequestMessage(HttpMethod.Get, uri);
                var response = await d.http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                int code = (int)response.StatusCode;
                if (code is 301 or 302 or 303 or 307 or 308)
                {
                    var location = response.Headers.Location;
                    response.Dispose();
                    if (location == null) throw new Refused($"{uri.Host} answered with a redirect ({code}) but did not say where to.");
                    if (hop >= MaxRedirects) throw new Refused($"The link redirected more than {MaxRedirects} times. The download was stopped.");
                    var next = location.IsAbsoluteUri ? location : new Uri(uri, location);
                    // a fragment is never sent; keep the hop list readable
                    d.Hops.Add(next);
                    uri = next;
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    var reason = response.ReasonPhrase is { Length: > 0 } r ? $" ({r})" : "";
                    response.Dispose();
                    throw new Refused(code switch
                    {
                        404 => $"The file was not found on {uri.Host} (404{reason}).",
                        401 or 403 => $"{uri.Host} refused access ({code}{reason}). The link may need you to be signed in in a browser.",
                        429 => $"{uri.Host} says too many requests (429). Try again later.",
                        >= 500 => $"{uri.Host} had a server error ({code}{reason}). Try again later.",
                        _ => $"{uri.Host} answered {code}{reason}.",
                    });
                }
                d.Response = response;
                d.FinalUri = uri;
                d.FileName = NameFor(response, uri);
                return d;
            }
        }
        catch { d.Dispose(); throw; }
    }

    /// <summary>Short display form of an address: scheme, host and path, no query string.</summary>
    internal static string Show(Uri uri)
    {
        var s = uri.GetLeftPart(UriPartial.Path);
        return s.Length > 90 ? s[..87] + "…" : s;
    }

    static string NameFor(HttpResponseMessage response, Uri uri)
    {
        var cd = response.Content.Headers.ContentDisposition;
        string? name = cd?.FileNameStar ?? cd?.FileName;
        name = name?.Trim('"', ' ');
        if (string.IsNullOrWhiteSpace(name))
        {
            var last = uri.Segments.Length > 0 ? Uri.UnescapeDataString(uri.Segments[^1]).Trim('/') : "";
            name = last;
        }
        return Clean(name);
    }

    internal static string Clean(string? name)
    {
        name = System.IO.Path.GetFileName(name ?? "");
        foreach (var c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim(' ', '.');
        if (name.Length > 150)
        {
            var ext = System.IO.Path.GetExtension(name);
            if (ext.Length > 20) ext = "";
            name = name[..100].TrimEnd(' ', '.') + ext;
        }
        name = name.TrimEnd(' ', '.');
        // Windows reserves these device names, with or without an extension (CON, CON.txt, CON.tar.gz).
        var stem = name.Split('.')[0].TrimEnd(' ');
        if (System.Text.RegularExpressions.Regex.IsMatch(stem, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            name = "_" + name;
        return name.Length == 0 ? "download.bin" : name;
    }

    public void Dispose()
    {
        Response?.Dispose();
        http.Dispose();
    }
}
