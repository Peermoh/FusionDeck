using System.Net.Http;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PCOptimizer.Services;

/// <summary>
/// Makes WireGuard configs with recommended settings:
/// • Free: registers an anonymous Cloudflare WARP device (as the open-source wgcf tool does) – a working tunnel with no account.
/// • Own server: matching key pairs plus a client config (this PC) and a server config to paste on the server.
/// Keys are X25519 (RFC 7748), made here – the private key never leaves the PC.
/// </summary>
public static class WgConfigMaker
{
    // ---------- X25519 ----------

    private static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
    private static readonly BigInteger A24 = 121665;

    private static BigInteger Le(ReadOnlySpan<byte> b) => new(b, isUnsigned: true, isBigEndian: false);
    private static byte[] ToLe(BigInteger v)
    {
        var o = new byte[32];
        var b = v.ToByteArray(isUnsigned: true, isBigEndian: false);
        b.AsSpan(0, Math.Min(32, b.Length)).CopyTo(o);
        return o;
    }
    private static BigInteger Mod(BigInteger a) { var r = a % P; return r.Sign < 0 ? r + P : r; }

    /// <summary>RFC 7748 X25519(k, u).</summary>
    public static byte[] X25519(byte[] scalar, byte[] u)
    {
        var k = (byte[])scalar.Clone();
        k[0] &= 248; k[31] &= 127; k[31] |= 64;
        var uu = (byte[])u.Clone(); uu[31] &= 127;
        BigInteger kk = Le(k), x1 = Mod(Le(uu)), x2 = 1, z2 = 0, x3 = x1, z3 = 1;
        int swap = 0;
        for (int t = 254; t >= 0; t--)
        {
            int kt = (int)((kk >> t) & 1);
            swap ^= kt;
            if (swap == 1) { (x2, x3) = (x3, x2); (z2, z3) = (z3, z2); }
            swap = kt;
            var a = Mod(x2 + z2); var aa = Mod(a * a);
            var b = Mod(x2 - z2); var bb = Mod(b * b);
            var e = Mod(aa - bb);
            var c = Mod(x3 + z3); var d = Mod(x3 - z3);
            var da = Mod(d * a); var cb = Mod(c * b);
            x3 = Mod((da + cb) * (da + cb));
            z3 = Mod(x1 * Mod((da - cb) * (da - cb)));
            x2 = Mod(aa * bb);
            z2 = Mod(e * Mod(aa + A24 * e));
        }
        if (swap == 1) { (x2, x3) = (x3, x2); (z2, z3) = (z3, z2); }
        return ToLe(Mod(x2 * BigInteger.ModPow(z2, P - 2, P)));
    }

    private static readonly byte[] Base = Enumerable.Range(0, 32).Select(i => (byte)(i == 0 ? 9 : 0)).ToArray();

    /// <summary>A new WireGuard key pair, base64 like "wg genkey | wg pubkey".</summary>
    public static (string priv, string pub) NewKeyPair()
    {
        var k = RandomNumberGenerator.GetBytes(32);
        k[0] &= 248; k[31] &= 127; k[31] |= 64; // clamped, as wg genkey does
        return (Convert.ToBase64String(k), Convert.ToBase64String(X25519(k, Base)));
    }

    public static string PublicFromPrivate(string priv) => Convert.ToBase64String(X25519(Convert.FromBase64String(priv), Base));

    // ---------- Cloudflare WARP ----------

    public static async Task<string> WarpAsync(CancellationToken ct = default)
    {
        var (priv, pub) = NewKeyPair();
        var body = JsonSerializer.Serialize(new
        {
            key = pub, install_id = "", fcm_token = "", tos = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            model = "PC", serial_number = "", locale = "en_US",
        });
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.cloudflareclient.com/v0a1922/reg")
        { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.TryAddWithoutValidation("User-Agent", "okhttp/3.12.1");
        req.Headers.TryAddWithoutValidation("CF-Client-Version", "a-6.3-1922");
        using var resp = await OAuth.Http.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"Cloudflare said {(int)resp.StatusCode}: {text[..Math.Min(200, text.Length)]}");
        using var doc = JsonDocument.Parse(text);
        var cfg = doc.RootElement.GetProperty("config");
        var peer = cfg.GetProperty("peers")[0];
        var peerKey = peer.GetProperty("public_key").GetString()!;
        var endpointHost = peer.GetProperty("endpoint").TryGetProperty("host", out var h) ? h.GetString()! : "engage.cloudflareclient.com:2408";
        var addr = cfg.GetProperty("interface").GetProperty("addresses");
        var v4 = addr.GetProperty("v4").GetString();
        var v6 = addr.TryGetProperty("v6", out var a6) ? a6.GetString() : null;
        return Client(priv, v6 != null ? $"{v4}/32, {v6}/128" : $"{v4}/32", "1.1.1.1, 1.0.0.1, 2606:4700:4700::1111, 2606:4700:4700::1001",
            peerKey, endpointHost, "Free Cloudflare WARP tunnel – made by PC Optimizer");
    }

    // ---------- own server ----------

    public sealed record OwnServer(string ClientConf, string ServerConf, string ClientPublic, string ServerPublic);

    /// <summary>Configs for a server at <paramref name="endpoint"/> (host:port), tunnel network 10.8.0.0/24.</summary>
    public static OwnServer ForOwnServer(string endpoint, string? serverPrivate = null)
    {
        var (cPriv, cPub) = NewKeyPair();
        string sPriv, sPub;
        if (string.IsNullOrWhiteSpace(serverPrivate)) (sPriv, sPub) = NewKeyPair();
        else { sPriv = serverPrivate.Trim(); sPub = PublicFromPrivate(sPriv); }
        var psk = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)); // extra post-quantum-resistant layer
        if (!endpoint.Contains(':')) endpoint += ":51820";
        var client = Client(cPriv, "10.8.0.2/32", "1.1.1.1, 9.9.9.9", sPub, endpoint, "Own WireGuard server – made by PC Optimizer", psk);
        var server = $"""
            # WireGuard server config – made by PC Optimizer {DateTime.Now:yyyy-MM-dd}
            # Linux: save as /etc/wireguard/wg0.conf, then: sudo systemctl enable --now wg-quick@wg0
            # Change eth0 below to the server's internet-facing network card (see: ip route | grep default).
            # Open UDP port {endpoint.Split(':').Last()} on the server's firewall / router.
            [Interface]
            PrivateKey = {sPriv}
            Address = 10.8.0.1/24
            ListenPort = {endpoint.Split(':').Last()}
            PostUp = sysctl -w net.ipv4.ip_forward=1; iptables -t nat -A POSTROUTING -s 10.8.0.0/24 -o eth0 -j MASQUERADE
            PostDown = iptables -t nat -D POSTROUTING -s 10.8.0.0/24 -o eth0 -j MASQUERADE

            [Peer]
            # this PC ({Environment.MachineName})
            PublicKey = {cPub}
            PresharedKey = {psk}
            AllowedIPs = 10.8.0.2/32
            """;
        return new OwnServer(client, server, cPub, sPub);
    }

    private static string Client(string priv, string address, string dns, string peerPub, string endpoint, string comment, string? psk = null) => $"""
        # {comment} ({DateTime.Now:yyyy-MM-dd})
        [Interface]
        PrivateKey = {priv}
        Address = {address}
        DNS = {dns}
        MTU = 1280

        [Peer]
        PublicKey = {peerPub}
        {(psk != null ? $"PresharedKey = {psk}\n" : "")}AllowedIPs = 0.0.0.0/0, ::/0
        Endpoint = {endpoint}
        PersistentKeepalive = 25
        """;
}
