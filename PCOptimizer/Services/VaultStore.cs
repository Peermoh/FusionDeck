using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PCOptimizer.Services;

/// <summary>What the vault page needs from a vault, whichever way it is stored on disk.</summary>
public interface IVaultBackend : IDisposable
{
    List<VaultEntry> Entries { get; }
    string RecoveryKey { get; }
    bool CheckPassword(string password);
    void ChangePassword(string newPassword);
    /// <summary>Encrypts and verifies one file. Not visible as part of <paramref name="entry"/> until <see cref="Commit"/>.</summary>
    VaultFile Store(string sourceFile, string relative, VaultEntry entry, Action<long>? progress = null);
    void Commit(VaultEntry entry);
    void Extract(VaultFile f, Stream output, Action<long>? progress = null);
    void Remove(VaultEntry entry);
    void Discard(IEnumerable<VaultFile> files);
}

/// <summary>Counts bytes as they pass, for progress on big files.</summary>
internal sealed class ProgressStream(Stream inner, Action<long>? progress) : Stream
{
    private long _done, _last;
    private void Tick(int n) { _done += n; if (progress != null && (_done - _last >= 4 << 20)) { _last = _done; progress(_done); } }
    public override int Read(byte[] buffer, int offset, int count) { int n = inner.Read(buffer, offset, count); Tick(n); return n; }
    public override void Write(byte[] buffer, int offset, int count) { inner.Write(buffer, offset, count); Tick(count); }
    public override void Write(ReadOnlySpan<byte> buffer) { inner.Write(buffer); Tick(buffer.Length); }
    public override bool CanRead => inner.CanRead; public override bool CanSeek => false; public override bool CanWrite => inner.CanWrite;
    public override long Length => inner.Length; public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush();
    public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
    public override void SetLength(long v) => throw new NotSupportedException();
}

/// <summary>
/// The vault as a folder of separately encrypted files (2.14+). Losing or damaging one file loses only that file.
///
///   vault.key      "PCOVKEY1" | vaultId(16) | header(152, same as the old container: the key wrapped by the
///                  password and by the recovery key) | len(4) | AES-GCM(key, recovery key)
///   &lt;random&gt;.pcx   metaLength(8) | encrypted metadata record | encrypted content record
///                  metadata = real name, original folder, size, SHA-256 … – only readable with the key.
/// Records use the same 1 MB AES-GCM chunk format as the container (<see cref="VaultCrypto"/>).
/// A file is written as .part and becomes .pcx only when its whole item is committed, so a crash never
/// leaves a half-added item in the list (and the originals are only deleted after that).
/// </summary>
public sealed class VaultStore : IVaultBackend
{
    public const string KeyFileName = "vault.key";
    public const string Ext = ".pcx";
    private static readonly byte[] Magic = "PCOVKEY1"u8.ToArray();
    private const int HeaderSize = 152;

    public string Folder { get; }
    public string KeyPath => System.IO.Path.Combine(Folder, KeyFileName);
    public byte[] VaultId { get; }
    public List<VaultEntry> Entries { get; private set; } = new();
    public string RecoveryKey { get; private set; } = "";
    /// <summary>Files that couldn't be read (damaged, or from another vault) – shown as a warning, never deleted automatically.</summary>
    public List<string> Damaged { get; } = new();

    /// <summary>Called for every file written or about to be deleted – the Windows side uses it for the delete lock and hidden attribute.</summary>
    public static Action<string>? AfterWrite;
    public static Action<string>? BeforeDelete;

    private readonly byte[] _dek;
    private byte[] _header;

    private class Meta
    {
        public int V { get; set; } = 1;
        public string Entry { get; set; } = "";
        public string Path { get; set; } = "";
        public bool Folder { get; set; }
        public DateTime Added { get; set; }
        public string Rel { get; set; } = "";
        public long Size { get; set; }
        public string Sha { get; set; } = "";
    }

    private VaultStore(string folder, byte[] id, byte[] header, byte[] dek, string recovery)
    {
        Folder = folder; VaultId = id; _header = header; _dek = dek; RecoveryKey = recovery;
    }

    // ---------- key file ----------

    public static bool IsKeyFile(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            var m = new byte[8];
            return VaultCrypto.ReadFull(f, m) == 8 && m.SequenceEqual(Magic);
        }
        catch { return false; }
    }

    private byte[] KeyBytes()
    {
        var rec = VaultCrypto.WrapRaw(_dek, Encoding.UTF8.GetBytes(RecoveryKey));
        return Magic.Concat(VaultId).Concat(_header).Concat(BitConverter.GetBytes(rec.Length)).Concat(rec).ToArray();
    }

    public static byte[] ReadVaultId(byte[] keyBytes) => keyBytes.Length >= 24 && keyBytes.AsSpan(0, 8).SequenceEqual(Magic) ? keyBytes[8..24] : Array.Empty<byte>();

    private void WriteKeyFile()
    {
        var tmp = KeyPath + ".tmp";
        BeforeDelete?.Invoke(KeyPath);
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) { f.Write(KeyBytes()); f.Flush(true); }
        File.Move(tmp, KeyPath, overwrite: true);
        AfterWrite?.Invoke(KeyPath);
    }

    /// <summary>The key file's bytes (useless without the password or recovery key) – packed into every backup.</summary>
    public byte[] KeyFileBytes() => File.ReadAllBytes(KeyPath);

    // ---------- create / open ----------

    public static (VaultStore store, string recoveryKey) Create(string folder, string password)
    {
        Directory.CreateDirectory(folder);
        var dek = RandomNumberGenerator.GetBytes(32);
        var recovery = VaultContainer.NewRecoveryKey();
        var header = BuildHeader(dek, password, recovery);
        var s = new VaultStore(folder, RandomNumberGenerator.GetBytes(16), header, dek, recovery);
        if (File.Exists(s.KeyPath)) throw new InvalidOperationException("A vault already exists in " + folder);
        s.WriteKeyFile();
        return (s, recovery);
    }

    /// <summary>A new folder vault with the same key, password and recovery key as an old single-file vault.</summary>
    internal static VaultStore CreateFromContainer(string folder, byte[] header, byte[] dek, string recovery)
    {
        Directory.CreateDirectory(folder);
        var s = new VaultStore(folder, RandomNumberGenerator.GetBytes(16), header, (byte[])dek.Clone(), recovery);
        if (File.Exists(s.KeyPath)) throw new InvalidOperationException("A vault already exists in " + folder);
        s.WriteKeyFile();
        return s;
    }

    /// <summary>Re-opens a half-finished upgrade: the folder's key file must hold exactly this key header.</summary>
    internal static VaultStore? OpenWithKey(string folder, byte[] header, byte[] dek, string recovery)
    {
        var bytes = File.ReadAllBytes(System.IO.Path.Combine(folder, KeyFileName));
        if (bytes.Length < 24 + HeaderSize || !bytes.AsSpan(0, 8).SequenceEqual(Magic) || !bytes.AsSpan(24, HeaderSize).SequenceEqual(header)) return null;
        var s = new VaultStore(folder, bytes[8..24], header, (byte[])dek.Clone(), recovery);
        s.Load();
        return s;
    }

    /// <summary>Puts back a lost or damaged vault.key from a copy (the local copy or one inside a backup). Only a key of this same vault is accepted.</summary>
    public static void RestoreKeyFile(string folder, byte[] keyBytes)
    {
        if (ReadVaultId(keyBytes).Length != 16) throw new InvalidDataException("That isn't a vault key.");
        var path = System.IO.Path.Combine(folder, KeyFileName);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, keyBytes);
        BeforeDelete?.Invoke(path);
        File.Move(tmp, path, overwrite: true);
        AfterWrite?.Invoke(path);
    }

    private static byte[] BuildHeader(byte[] dek, string password, string recovery)
    {
        var pwSalt = RandomNumberGenerator.GetBytes(16);
        var recSalt = RandomNumberGenerator.GetBytes(16);
        return pwSalt.Concat(VaultCrypto.WrapRaw(VaultCrypto.Derive(password, pwSalt, VaultContainer.Rounds), dek))
            .Concat(recSalt).Concat(VaultCrypto.WrapRaw(VaultCrypto.Derive(recovery, recSalt, VaultContainer.Rounds), dek)).ToArray();
    }

    public static VaultStore? OpenWithPassword(string folder, string password) => Open(folder, password, false);
    public static VaultStore? OpenWithRecovery(string folder, string recovery) => Open(folder, NormalizeRecovery(recovery), true);

    public static string NormalizeRecovery(string key)
    {
        var raw = new string(key.ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        return raw.Length == 24 ? string.Join("-", Enumerable.Range(0, 6).Select(i => raw.Substring(i * 4, 4))) : key.Trim().ToUpperInvariant();
    }

    public static VaultStore? Open(string folder, string secret, bool recovery)
    {
        var bytes = File.ReadAllBytes(System.IO.Path.Combine(folder, KeyFileName));
        return OpenFromKeyBytes(folder, bytes, secret, recovery, load: true);
    }

    /// <summary>Unlocks using key-file bytes (also used to check a backup's password before restoring it).</summary>
    public static VaultStore? OpenFromKeyBytes(string folder, byte[] bytes, string secret, bool recovery, bool load)
    {
        if (bytes.Length < 8 + 16 + HeaderSize + 4 || !bytes.AsSpan(0, 8).SequenceEqual(Magic)) throw new CryptographicException("The vault key file is damaged.");
        var id = bytes[8..24];
        var header = bytes[24..(24 + HeaderSize)];
        int at = recovery ? 76 : 0;
        var dek = VaultCrypto.UnwrapRaw(VaultCrypto.Derive(secret, header[at..(at + 16)], VaultContainer.Rounds), header[(at + 16)..(at + 76)]);
        if (dek == null) return null;
        int recLen = BitConverter.ToInt32(bytes, 24 + HeaderSize);
        var recBlob = bytes.AsSpan(28 + HeaderSize).ToArray();
        string rec = recLen == recBlob.Length && VaultCrypto.UnwrapRaw(dek, recBlob) is { } r ? Encoding.UTF8.GetString(r) : "";
        var s = new VaultStore(folder, id, header, dek, rec);
        if (load) s.Load();
        return s;
    }

    public bool CheckPassword(string password)
    {
        var dek = VaultCrypto.UnwrapRaw(VaultCrypto.Derive(password, _header[..16], VaultContainer.Rounds), _header[16..76]);
        bool ok = dek != null && CryptographicOperations.FixedTimeEquals(dek, _dek);
        if (dek != null) CryptographicOperations.ZeroMemory(dek);
        return ok;
    }

    public void ChangePassword(string newPassword)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var part = salt.Concat(VaultCrypto.WrapRaw(VaultCrypto.Derive(newPassword, salt, VaultContainer.Rounds), _dek)).ToArray();
        var h = (byte[])_header.Clone();
        part.CopyTo(h, 0);
        _header = h;
        WriteKeyFile();
    }

    // ---------- files ----------

    public IEnumerable<string> DataFiles() => Directory.EnumerateFiles(Folder, "*" + Ext);

    private void Load()
    {
        // leftovers of an add that never finished: their originals were never deleted, so they're just removed
        foreach (var part in Directory.EnumerateFiles(Folder, "*.part")) { try { BeforeDelete?.Invoke(part); File.Delete(part); } catch { } }
        var map = new Dictionary<string, VaultEntry>();
        foreach (var file in DataFiles())
        {
            try
            {
                var m = ReadMeta(file);
                if (!map.TryGetValue(m.Entry, out var e))
                    map[m.Entry] = e = new VaultEntry { Id = m.Entry, OriginalPath = m.Path, IsFolder = m.Folder, AddedAt = m.Added };
                e.Files.Add(new VaultFile { RelativePath = m.Rel, Size = m.Size, Id = System.IO.Path.GetFileName(file) });
            }
            catch { Damaged.Add(System.IO.Path.GetFileName(file)); }
        }
        Entries = map.Values.OrderBy(e => e.AddedAt).ToList();
    }

    private Meta ReadMeta(string file)
    {
        using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var lb = new byte[8];
        if (VaultCrypto.ReadFull(f, lb) != 8) throw new CryptographicException("damaged");
        long len = BitConverter.ToInt64(lb);
        if (len < 32 || len > 1 << 20 || 8 + len > f.Length) throw new CryptographicException("damaged");
        var ms = new MemoryStream();
        VaultCrypto.DecryptRecord(_dek, f, len, ms);
        return JsonSerializer.Deserialize<Meta>(ms.ToArray()) ?? throw new CryptographicException("damaged");
    }

    private static string NewName() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant() + Ext;

    public VaultFile Store(string sourceFile, string relative, VaultEntry entry, Action<long>? progress = null)
    {
        using var src = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        return StoreStream(src, src.Length, relative, entry, progress, sha: null);
    }

    /// <summary>Encrypts a stream into a new .part file and checks it decrypts to the same bytes. <paramref name="sha"/>: expected SHA-256 if already known.</summary>
    internal VaultFile StoreStream(Stream src, long size, string relative, VaultEntry entry, Action<long>? progress, byte[]? sha)
    {
        var name = NewName();
        var part = System.IO.Path.Combine(Folder, name + ".part");
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var outFs = new FileStream(part, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20))
            {
                // the metadata (which holds the content's SHA-256) goes first, so the content is written after a fixed-size gap
                outFs.Position = 8 + MetaReserve;
                VaultCrypto.EncryptRecord(_dek, new HashingReadStream(new ProgressStream(src, progress), hash), outFs);
                var digest = hash.GetHashAndReset();
                if (sha != null && !digest.SequenceEqual(sha)) throw new CryptographicException("The data changed while it was being encrypted.");
                var meta = JsonSerializer.SerializeToUtf8Bytes(new Meta
                {
                    Entry = entry.Id, Path = entry.OriginalPath, Folder = entry.IsFolder, Added = entry.AddedAt,
                    Rel = relative, Size = size, Sha = Convert.ToHexString(digest),
                });
                var metaMs = new MemoryStream();
                VaultCrypto.EncryptRecord(_dek, new MemoryStream(Pad(meta)), metaMs);
                if (metaMs.Length != MetaReserve) throw new InvalidOperationException("metadata size");
                outFs.Position = 0;
                outFs.Write(BitConverter.GetBytes(metaMs.Length));
                outFs.Write(metaMs.ToArray());
                outFs.Flush(true);

                // verify: decrypt the content again and compare
                outFs.Position = 8 + MetaReserve;
                using var check = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                VaultCrypto.DecryptRecord(_dek, outFs, outFs.Length - 8 - MetaReserve, new HashSink(check));
                if (!check.GetHashAndReset().SequenceEqual(digest)) throw new CryptographicException("Verification failed – original kept untouched.");
            }
            return new VaultFile { RelativePath = relative, Size = size, Id = name };
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
    }

    // metadata is padded to a fixed size so every file's header looks the same (and the length is known up front)
    private const int MetaPlain = 4096;
    private const int MetaReserve = 16 + MetaPlain + 16; // salt + one chunk + tag
    private static byte[] Pad(byte[] json)
    {
        if (json.Length > MetaPlain - 4) throw new PathTooLongException("The file's name and folder are too long to store.");
        var b = new byte[MetaPlain];
        json.CopyTo(b, 0);
        for (int i = json.Length; i < b.Length; i++) b[i] = (byte)' '; // JSON allows trailing whitespace
        return b;
    }

    public void Commit(VaultEntry entry)
    {
        foreach (var f in entry.Files)
        {
            var part = System.IO.Path.Combine(Folder, f.Id + ".part");
            var final = System.IO.Path.Combine(Folder, f.Id);
            if (File.Exists(part)) { File.Move(part, final); AfterWrite?.Invoke(final); }
        }
        if (!Entries.Contains(entry)) Entries.Add(entry);
    }

    public void Extract(VaultFile f, Stream output, Action<long>? progress = null)
    {
        var path = System.IO.Path.Combine(Folder, f.Id);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        var lb = new byte[8];
        VaultCrypto.ReadFull(fs, lb);
        long metaLen = BitConverter.ToInt64(lb);
        if (metaLen < 32 || metaLen > 1 << 20) throw new CryptographicException("This vault file is damaged.");
        fs.Position = 8 + metaLen;
        VaultCrypto.DecryptRecord(_dek, fs, fs.Length - 8 - metaLen, new ProgressStream(output, progress));
    }

    public void Remove(VaultEntry entry)
    {
        foreach (var f in entry.Files) DeleteData(f.Id);
        Entries.Remove(entry);
    }

    public void Discard(IEnumerable<VaultFile> files)
    {
        foreach (var f in files)
        {
            try { File.Delete(System.IO.Path.Combine(Folder, f.Id + ".part")); } catch { }
        }
    }

    private void DeleteData(string id)
    {
        var p = System.IO.Path.Combine(Folder, id);
        if (!File.Exists(p)) return;
        BeforeDelete?.Invoke(p);
        File.Delete(p);
    }

    public void Dispose() => CryptographicOperations.ZeroMemory(_dek);

    private sealed class HashingReadStream(Stream inner, IncrementalHash h) : Stream
    {
        public override int Read(byte[] buffer, int offset, int count) { int n = inner.Read(buffer, offset, count); h.AppendData(buffer, offset, n); return n; }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get; set; }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    internal sealed class HashSink(IncrementalHash h) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count) => h.AppendData(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => h.AppendData(buffer);
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Length => 0; public override long Position { get; set; }
        public override void Flush() { }
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
    }
}
