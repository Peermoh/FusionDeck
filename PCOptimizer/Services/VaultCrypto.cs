using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PCOptimizer.Services;

/// <summary>Pure crypto for the vault (no Windows APIs), so it can be unit-tested anywhere.</summary>
public static class VaultCrypto
{
    public const int ChunkSize = 1024 * 1024;

    public static byte[] Derive(string secret, byte[] salt, int rounds) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(secret), salt, rounds, HashAlgorithmName.SHA256, 32);

    /// <summary>AES-GCM with a random nonce: nonce(12) | ciphertext | tag(16).</summary>
    public static byte[] WrapRaw(byte[] key, byte[] data)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ct = new byte[data.Length]; var tag = new byte[16];
        using var gcm = new AesGcm(key, 16);
        gcm.Encrypt(nonce, data, ct, tag);
        return nonce.Concat(ct).Concat(tag).ToArray();
    }

    public static byte[]? UnwrapRaw(byte[] key, byte[] all)
    {
        if (all.Length < 28) return null;
        try
        {
            var pt = new byte[all.Length - 28];
            using var gcm = new AesGcm(key, 16);
            gcm.Decrypt(all[..12], all[12..^16], all[^16..], pt);
            return pt;
        }
        catch (CryptographicException) { return null; } // wrong password / key, or tampered
    }

    private static byte[] ChunkNonce(long index) { var n = new byte[12]; BitConverter.GetBytes(index).CopyTo(n, 4); return n; }

    private static byte[] ChunkAad(long index, bool last)
    {
        var aad = new byte[9];
        BitConverter.GetBytes(index).CopyTo(aad, 0);
        aad[8] = (byte)(last ? 1 : 0);
        return aad;
    }

    /// <summary>Writes recordSalt(16) then chunks of ct|tag. The record key is HMAC(dek, salt), so counter nonces never repeat.</summary>
    public static void EncryptRecord(byte[] dek, Stream input, Stream output)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        output.Write(salt);
        var key = HMACSHA256.HashData(dek, salt);
        try
        {
            using var gcm = new AesGcm(key, 16);
            var buf = new byte[ChunkSize]; var next = new byte[ChunkSize];
            var ct = new byte[ChunkSize]; var tag = new byte[16];
            int len = ReadFull(input, buf);
            for (long index = 0; ; index++)
            {
                int nextLen = len == ChunkSize ? ReadFull(input, next) : 0;
                bool last = nextLen == 0;
                gcm.Encrypt(ChunkNonce(index), buf.AsSpan(0, len), ct.AsSpan(0, len), tag, ChunkAad(index, last));
                output.Write(ct, 0, len); output.Write(tag);
                if (last) break;
                (buf, next) = (next, buf); len = nextLen;
            }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>Decrypts exactly <paramref name="length"/> bytes of record from the current position of <paramref name="input"/>.</summary>
    public static void DecryptRecord(byte[] dek, Stream input, long length, Stream output)
    {
        var salt = new byte[16];
        if (length < 32 || ReadFull(input, salt) != 16) throw new CryptographicException("Vault record is damaged.");
        var key = HMACSHA256.HashData(dek, salt);
        try
        {
            using var gcm = new AesGcm(key, 16);
            long remaining = length - 16;
            var ct = new byte[ChunkSize + 16]; var pt = new byte[ChunkSize];
            for (long index = 0; ; index++)
            {
                int n = (int)Math.Min(remaining, ChunkSize + 16);
                if (n < 16 || ReadFull(input, ct, n) != n) throw new CryptographicException("Vault record is truncated.");
                remaining -= n;
                bool last = remaining == 0;
                gcm.Decrypt(ChunkNonce(index), ct.AsSpan(0, n - 16), ct.AsSpan(n - 16, 16), pt.AsSpan(0, n - 16), ChunkAad(index, last));
                output.Write(pt, 0, n - 16);
                if (last) break;
            }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public static int ReadFull(Stream s, byte[] buf) => ReadFull(s, buf, buf.Length);

    public static int ReadFull(Stream s, byte[] buf, int count)
    {
        int total = 0, n;
        while (total < count && (n = s.Read(buf, total, count - total)) > 0) total += n;
        return total;
    }
}
