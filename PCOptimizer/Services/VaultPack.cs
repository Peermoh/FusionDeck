using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PCOptimizer.Services;

public record PackInfo(DateTime Created, byte[] VaultId, int Files, long DataBytes, byte[] KeyBytes);

/// <summary>
/// A vault backup as ONE file (.pcv): the vault's key file plus its already-encrypted item files, copied as they are.
/// Nothing is decrypted to make it, so it can be made while the vault is locked (automatic backups), and it opens only
/// with the vault's password or recovery key – the same as the vault itself.
///
///   "PCOPACK1" | created(8) | keyLen(4) | key file | count(4) | { nameLen(2) | name | len(8) | bytes }… | SHA-256 of all before (32)
/// </summary>
public static class VaultPack
{
    private static readonly byte[] Magic = "PCOPACK1"u8.ToArray();
    public const string Ext = ".pcv";

    public static bool IsPack(string path)
    {
        try { using var f = File.OpenRead(path); var m = new byte[8]; return VaultCrypto.ReadFull(f, m) == 8 && m.SequenceEqual(Magic); }
        catch { return false; }
    }

    /// <summary>Size the pack will have (for free-space and 4 GB checks).</summary>
    public static long EstimateSize(string vaultFolder)
    {
        long s = 8 + 8 + 4 + 4 + 32 + new FileInfo(Path.Combine(vaultFolder, VaultStore.KeyFileName)).Length;
        foreach (var f in Directory.EnumerateFiles(vaultFolder, "*" + VaultStore.Ext)) s += 2 + Path.GetFileName(f).Length + 8 + new FileInfo(f).Length;
        return s;
    }

    /// <summary>Writes the pack to <paramref name="dest"/> (via a .tmp file), then reads it back completely to check it.</summary>
    public static void Create(string vaultFolder, string dest, Action<string>? progress = null)
    {
        var files = Directory.EnumerateFiles(vaultFolder, "*" + VaultStore.Ext).OrderBy(f => f, StringComparer.Ordinal).ToList();
        var key = File.ReadAllBytes(Path.Combine(vaultFolder, VaultStore.KeyFileName));
        var tmp = dest + ".tmp";
        try
        {
            using (var outFs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                void W(ReadOnlySpan<byte> b) { outFs.Write(b); hash.AppendData(b); }
                W(Magic);
                W(BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
                W(BitConverter.GetBytes(key.Length)); W(key);
                W(BitConverter.GetBytes(files.Count));
                var buf = new byte[1 << 20];
                int i = 0;
                foreach (var f in files)
                {
                    progress?.Invoke($"Packing {++i}/{files.Count}…");
                    var name = Encoding.ASCII.GetBytes(Path.GetFileName(f));
                    using var src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
                    long len = src.Length;
                    W(BitConverter.GetBytes((ushort)name.Length)); W(name); W(BitConverter.GetBytes(len));
                    for (long left = len; left > 0;)
                    {
                        int n = src.Read(buf, 0, (int)Math.Min(buf.Length, left));
                        if (n <= 0) throw new IOException(Path.GetFileName(f) + " got shorter while being backed up.");
                        W(buf.AsSpan(0, n)); left -= n;
                    }
                }
                outFs.Write(hash.GetHashAndReset());
                outFs.Flush(true);
            }
            progress?.Invoke("Checking the backup…");
            Read(tmp, null, null); // full read-back: every byte against the SHA-256
            File.Move(tmp, dest, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>Reads a pack, checks its SHA-256, and (if <paramref name="extractTo"/> is set) writes its files there as .part files.</summary>
    public static PackInfo Read(string path, string? extractTo, Action<string>? progress)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        if (fs.Length < 8 + 8 + 4 + 4 + 32) throw new InvalidDataException("This isn't a PC Optimizer backup, or it's incomplete.");
        long body = fs.Length - 32;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] R(int n)
        {
            if (fs.Position + n > body) throw new InvalidDataException("The backup is incomplete or damaged.");
            var b = new byte[n];
            if (VaultCrypto.ReadFull(fs, b) != n) throw new InvalidDataException("The backup is incomplete.");
            hash.AppendData(b);
            return b;
        }
        if (!R(8).SequenceEqual(Magic)) throw new InvalidDataException("This isn't a PC Optimizer backup.");
        var created = DateTimeOffset.FromUnixTimeMilliseconds(BitConverter.ToInt64(R(8))).LocalDateTime;
        int keyLen = BitConverter.ToInt32(R(4));
        if (keyLen is < 200 or > 4096) throw new InvalidDataException("The backup is damaged (key).");
        var key = R(keyLen);
        int count = BitConverter.ToInt32(R(4));
        if (count < 0 || count > 10_000_000) throw new InvalidDataException("The backup is damaged (count).");
        var written = new List<string>();
        long data = 0;
        try
        {
            var buf = new byte[1 << 20];
            for (int i = 0; i < count; i++)
            {
                progress?.Invoke($"{(extractTo != null ? "Restoring" : "Checking")} {i + 1}/{count}…");
                int nameLen = BitConverter.ToUInt16(R(2));
                var name = Encoding.ASCII.GetString(R(nameLen));
                if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[0-9a-f]{32}\.pcx$")) throw new InvalidDataException("The backup is damaged (name).");
                long len = BitConverter.ToInt64(R(8));
                if (len < 0 || fs.Position + len > body) throw new InvalidDataException("The backup is damaged (size).");
                FileStream? outFs = null;
                string? part = null;
                if (extractTo != null && !File.Exists(Path.Combine(extractTo, name)))
                {
                    part = Path.Combine(extractTo, name + ".restore");
                    outFs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
                    written.Add(part);
                }
                using (outFs)
                {
                    for (long left = len; left > 0;)
                    {
                        int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                        if (n <= 0) throw new InvalidDataException("The backup is incomplete.");
                        hash.AppendData(buf, 0, n);
                        outFs?.Write(buf, 0, n);
                        left -= n;
                    }
                    outFs?.Flush(true);
                }
                data += len;
            }
            if (fs.Position != body) throw new InvalidDataException("The backup has extra data at the end – damaged.");
            var stored = new byte[32];
            VaultCrypto.ReadFull(fs, stored);
            if (!hash.GetHashAndReset().SequenceEqual(stored)) throw new InvalidDataException("The backup's checksum doesn't match – it's damaged. Use an older backup.");
        }
        catch
        {
            foreach (var w in written) { try { File.Delete(w); } catch { } }
            throw;
        }
        // all checked: make the restored files real
        foreach (var w in written)
        {
            var final = w[..^".restore".Length];
            File.Move(w, final);
            VaultStore.AfterWrite?.Invoke(final);
        }
        return new PackInfo(created, VaultStore.ReadVaultId(key), count, data, key);
    }
}
