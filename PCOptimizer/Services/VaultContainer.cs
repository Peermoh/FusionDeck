using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PCOptimizer.Services;

public class VaultFile
{
    public string RelativePath { get; set; } = ""; // "" for a single file
    public string Id { get; set; } = "";           // folder vault: the .pcx file name
    public long Offset { get; set; }
    public long Size { get; set; }
}

public class VaultEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string OriginalPath { get; set; } = "";
    public bool IsFolder { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.Now;
    public List<VaultFile> Files { get; set; } = new();
    /// <summary>Where the item is unlocked (decrypted copy on disk) right now, or empty while it's locked. Not stored in the index.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string OpenPath { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public bool IsOpen => OpenPath.Length > 0;
    public string Display => (IsOpen ? "🔓 " : "🔒 ") + (IsFolder ? "📁 " : "📄 ") + OriginalPath;
    public string Detail => $"{Files.Count} file(s), {Helpers.Format.Bytes(Files.Sum(f => f.Size))} · hidden {AddedAt:g}" +
                            (IsOpen ? $" · UNLOCKED – visible at {OpenPath} until you lock it again" : " · locked");
}

/// <summary>
/// A single encrypted container file (VeraCrypt-style). Without the password it is indistinguishable
/// from random bytes: no magic, no readable names, no visible structure.
///
/// Layout
///   [0,152)   header   : pwSalt(16) | pwWrapped(60) | recSalt(16) | recWrapped(60)   — DEK wrapped twice
///   [152,204) superblock: AES-GCM(DEK) of { indexOffset, indexLength, garbageBytes }
///   [204,…)   records  : maskedLength(8) | recordSalt(16) | chunks…
/// Each record is encrypted with its own subkey HMAC(DEK, recordSalt) in 1 MB AES-GCM chunks whose
/// associated data binds the chunk index and an is-last flag (detects truncation / reordering).
/// Record lengths are XOR-masked with HMAC(macKey, offset) so they look random too.
/// </summary>
public sealed class VaultContainer : IVaultBackend
{
    public const int Rounds = 600_000;
    private const int HeaderSize = 152, SuperOffset = 152, SuperSize = 52, DataStart = 204;
    private const int ChunkSize = VaultCrypto.ChunkSize;

    private readonly FileStream _fs;
    private readonly byte[] _dek, _macKey;
    private long _indexOffset, _indexLength, _garbage;
    public List<VaultEntry> Entries { get; private set; } = new();
    /// <summary>The recovery key, stored inside the encrypted index so a new Windows install can re-enable email recovery.</summary>
    public string RecoveryKey { get; private set; } = "";
    public string Path { get; }

    private class IndexDoc
    {
        public List<VaultEntry> Entries { get; set; } = new();
        public string RecoveryKey { get; set; } = "";
    }

    private VaultContainer(string path, FileStream fs, byte[] dek)
    {
        Path = path; _fs = fs; _dek = dek;
        _macKey = HMACSHA256.HashData(dek, "length-mask"u8);
    }

    // ---------- create / open ----------

    /// <summary>Creates a new container. Returns it unlocked plus the recovery key to show the user once.</summary>
    public static (VaultContainer vault, string recoveryKey) Create(string path, string password)
    {
        var dek = RandomNumberGenerator.GetBytes(32);
        var recovery = NewRecoveryKey();
        var header = BuildHeader(dek, password, recovery);
        var fs = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        fs.Write(header);
        fs.Write(new byte[SuperSize]);
        var v = new VaultContainer(path, fs, dek) { RecoveryKey = recovery };
        v.SaveIndex();
        return (v, recovery);
    }

    public static VaultContainer? OpenWithPassword(string path, string password) => Open(path, password, recovery: false);
    public static VaultContainer? OpenWithRecovery(string path, string recoveryKey) => Open(path, NormalizeRecovery(recoveryKey), recovery: true);

    private static VaultContainer? Open(string path, string secret, bool recovery)
    {
        var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var h = new byte[HeaderSize];
            if (VaultCrypto.ReadFull(fs, h) != HeaderSize) throw new CryptographicException("Vault file is damaged.");
            int at = recovery ? 76 : 0;
            var salt = h[at..(at + 16)];
            var wrapped = h[(at + 16)..(at + 76)];
            var dek = VaultCrypto.UnwrapRaw(VaultCrypto.Derive(secret, salt, Rounds), wrapped);
            if (dek == null) { fs.Dispose(); return null; }
            var v = new VaultContainer(path, fs, dek);
            v.LoadIndex();
            return v;
        }
        catch { fs.Dispose(); throw; }
    }

    private static byte[] BuildHeader(byte[] dek, string password, string recovery)
    {
        var pwSalt = RandomNumberGenerator.GetBytes(16);
        var recSalt = RandomNumberGenerator.GetBytes(16);
        return pwSalt
            .Concat(VaultCrypto.WrapRaw(VaultCrypto.Derive(password, pwSalt, Rounds), dek))
            .Concat(recSalt)
            .Concat(VaultCrypto.WrapRaw(VaultCrypto.Derive(recovery, recSalt, Rounds), dek))
            .ToArray();
    }

    /// <summary>Checks a password against the header without reopening (the file is held exclusively while unlocked).</summary>
    public bool CheckPassword(string password)
    {
        _fs.Position = 0;
        var h = new byte[76];
        VaultCrypto.ReadFull(_fs, h);
        var dek = VaultCrypto.UnwrapRaw(VaultCrypto.Derive(password, h[..16], Rounds), h[16..76]);
        bool ok = dek != null && CryptographicOperations.FixedTimeEquals(dek, _dek);
        if (dek != null) CryptographicOperations.ZeroMemory(dek);
        return ok;
    }

    public void ChangePassword(string newPassword)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var part = salt.Concat(VaultCrypto.WrapRaw(VaultCrypto.Derive(newPassword, salt, Rounds), _dek)).ToArray(); // 76 bytes
        _fs.Position = 0;
        _fs.Write(part);
        _fs.Flush(true);
    }

    /// <summary>Recovery key like ABCD-EFGH-JKLM-NPQR-STUV-WXYZ (no easily-confused characters).</summary>
    public static string NewRecoveryKey()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var chars = Enumerable.Range(0, 24).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray();
        return string.Join("-", Enumerable.Range(0, 6).Select(i => new string(chars, i * 4, 4)));
    }

    private static string NormalizeRecovery(string key)
    {
        var raw = new string(key.ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        return raw.Length == 24 ? string.Join("-", Enumerable.Range(0, 6).Select(i => raw.Substring(i * 4, 4))) : key.Trim().ToUpperInvariant();
    }

    // ---------- records ----------

    private byte[] Mask(long offset) => HMACSHA256.HashData(_macKey, BitConverter.GetBytes(offset))[..8];

    /// <summary>Appends an encrypted record at the end of the file and returns its offset.</summary>
    private long AppendRecord(Stream plain)
    {
        long offset = Math.Max(_fs.Length, DataStart);
        _fs.Position = offset + 8;
        VaultCrypto.EncryptRecord(_dek, plain, _fs);
        long len = _fs.Position - offset - 8;
        var m = Mask(offset);
        var lenBytes = BitConverter.GetBytes(len);
        for (int i = 0; i < 8; i++) lenBytes[i] ^= m[i];
        _fs.Position = offset;
        _fs.Write(lenBytes);
        _fs.Flush(true);
        return offset;
    }

    private long RecordLength(long offset)
    {
        _fs.Position = offset;
        var b = new byte[8];
        if (VaultCrypto.ReadFull(_fs, b) != 8) throw new CryptographicException("Vault file is damaged.");
        var m = Mask(offset);
        for (int i = 0; i < 8; i++) b[i] ^= m[i];
        long len = BitConverter.ToInt64(b);
        if (len < 32 || offset + 8 + len > _fs.Length) throw new CryptographicException("Vault file is damaged.");
        return len;
    }

    private void ReadRecord(long offset, Stream output)
    {
        long len = RecordLength(offset);
        VaultCrypto.DecryptRecord(_dek, _fs, len, output); // _fs is positioned right after the length
    }

    private long RecordTotalSize(long offset) => 8 + RecordLength(offset);

    // ---------- index + superblock ----------

    private void SaveIndex()
    {
        if (_indexLength > 0) _garbage += _indexLength;
        var json = JsonSerializer.SerializeToUtf8Bytes(new IndexDoc { Entries = Entries, RecoveryKey = RecoveryKey });
        long off = AppendRecord(new MemoryStream(json));
        _indexOffset = off;
        _indexLength = RecordTotalSize(off);
        WriteSuper();
    }

    private void WriteSuper()
    {
        var plain = BitConverter.GetBytes(_indexOffset).Concat(BitConverter.GetBytes(_indexLength)).Concat(BitConverter.GetBytes(_garbage)).ToArray();
        var sb = VaultCrypto.WrapRaw(_dek, plain); // 12 + 24 + 16 = 52
        _fs.Position = SuperOffset;
        _fs.Write(sb);
        _fs.Flush(true); // the superblock switch is the commit point
    }

    private void LoadIndex()
    {
        _fs.Position = SuperOffset;
        var sb = new byte[SuperSize];
        VaultCrypto.ReadFull(_fs, sb);
        var plain = VaultCrypto.UnwrapRaw(_dek, sb) ?? throw new CryptographicException("Vault file is damaged.");
        _indexOffset = BitConverter.ToInt64(plain, 0);
        _indexLength = BitConverter.ToInt64(plain, 8);
        _garbage = BitConverter.ToInt64(plain, 16);
        var ms = new MemoryStream();
        ReadRecord(_indexOffset, ms);
        var doc = JsonSerializer.Deserialize<IndexDoc>(ms.ToArray()) ?? new();
        Entries = doc.Entries;
        RecoveryKey = doc.RecoveryKey;
    }

    // ---------- public operations ----------

    /// <summary>Encrypts a file into the container and verifies it decrypts to identical bytes.</summary>
    public VaultFile Store(string sourceFile, string relative)
    {
        long start = _fs.Length;
        try
        {
            byte[] srcHash; long size;
            using (var src = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                size = src.Length;
                long off0 = AppendRecord(src);
                src.Position = 0;
                srcHash = SHA256.HashData(src);
                using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                ReadRecord(off0, new HashStream(h));
                if (!h.GetHashAndReset().SequenceEqual(srcHash))
                    throw new CryptographicException("Verification failed – original kept untouched.");
                return new VaultFile { RelativePath = relative, Offset = off0, Size = size };
            }
        }
        catch
        {
            _fs.SetLength(Math.Max(start, DataStart)); // drop the half-written record
            throw;
        }
    }

    public VaultFile Store(string sourceFile, string relative, VaultEntry entry, Action<long>? progress = null) => Store(sourceFile, relative);

    public void Commit(VaultEntry entry) { Entries.Add(entry); SaveIndex(); }

    public void Extract(VaultFile f, Stream output) => ReadRecord(f.Offset, output);
    public void Extract(VaultFile f, Stream output, Action<long>? progress = null) => ReadRecord(f.Offset, new ProgressStream(output, progress));

    /// <summary>For moving to the folder format: the key header (password + recovery wrappings) and the key itself.</summary>
    internal (byte[] header, byte[] dek) KeyMaterial()
    {
        _fs.Position = 0;
        var h = new byte[HeaderSize];
        VaultCrypto.ReadFull(_fs, h);
        return (h, (byte[])_dek.Clone());
    }

    /// <summary>Creates a single-file container that uses an existing key (backups of a folder vault open with the same password).</summary>
    internal static VaultContainer CreateWithKey(string path, byte[] header, byte[] dek, string recovery)
    {
        var fs = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        fs.Write(header);
        fs.Write(new byte[SuperSize]);
        var v = new VaultContainer(path, fs, (byte[])dek.Clone()) { RecoveryKey = recovery };
        v.SaveIndex();
        return v;
    }

    /// <summary>Adds a file read from a stream (backups/migration – no plain copy on disk).</summary>
    internal VaultFile StoreStream(Stream src, string relative, long size)
    {
        long start = _fs.Length;
        try
        {
            long off = AppendRecord(src);
            return new VaultFile { RelativePath = relative, Offset = off, Size = size };
        }
        catch { _fs.SetLength(Math.Max(start, DataStart)); throw; }
    }

    /// <summary>Re-reads every file record and checks it decrypts (GCM tags verify every 1 MB chunk).</summary>
    internal void VerifyAll(Action<string>? progress = null)
    {
        int i = 0, n = Entries.Sum(e => e.Files.Count);
        foreach (var f in Entries.SelectMany(e => e.Files))
        {
            progress?.Invoke($"Checking {++i}/{n}…");
            ReadRecord(f.Offset, Stream.Null);
        }
    }

    public void Remove(VaultEntry entry)
    {
        foreach (var f in entry.Files) _garbage += RecordTotalSize(f.Offset);
        Entries.Remove(entry);
        SaveIndex();
    }

    /// <summary>Releases records abandoned by a failed multi-file add (not yet in the index).</summary>
    public void Discard(IEnumerable<VaultFile> files)
    {
        foreach (var f in files) { try { _garbage += RecordTotalSize(f.Offset); } catch { } }
        WriteSuper();
    }

    /// <summary>Copies the (still encrypted) container to <paramref name="dest"/> and verifies the copy byte-for-byte.</summary>
    public void BackupTo(string dest)
    {
        _fs.Flush(true);
        var tmp = dest + ".tmp";
        using (var outFs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            _fs.Position = 0;
            _fs.CopyTo(outFs, 1 << 20);
            outFs.Flush(true);
        }
        _fs.Position = 0;
        var a = SHA256.HashData(_fs);
        byte[] b;
        using (var check = File.OpenRead(tmp)) b = SHA256.HashData(check);
        if (!a.SequenceEqual(b)) { File.Delete(tmp); throw new IOException("Backup copy didn't verify – the USB drive may be faulty. Nothing was replaced."); }
        File.Move(tmp, dest, overwrite: true);
    }

    public long FileSize => _fs.Length;
    public long GarbageBytes => _garbage;
    public bool ShouldCompact => _garbage > 32L * 1024 * 1024 && _garbage > _fs.Length / 2;

    /// <summary>Rewrites the container without freed space. Atomic: the old file is replaced only when the new one is complete.</summary>
    public VaultContainer Compact()
    {
        var tmp = Path + ".compact";
        if (File.Exists(tmp)) File.Delete(tmp);
        _fs.Position = 0;
        var header = new byte[HeaderSize];
        VaultCrypto.ReadFull(_fs, header);
        using (var outFs = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            outFs.Write(header);
            outFs.Write(new byte[SuperSize]);
            var nv = new VaultContainer(tmp, outFs, _dek) { RecoveryKey = RecoveryKey };
            var buf = new byte[1 << 20];
            foreach (var e in Entries)
            {
                var ne = new VaultEntry { Id = e.Id, OriginalPath = e.OriginalPath, IsFolder = e.IsFolder, AddedAt = e.AddedAt };
                foreach (var f in e.Files)
                {
                    // copy the record body as-is (it doesn't depend on its position), re-mask the length
                    long len = RecordLength(f.Offset);
                    long newOff = outFs.Length;
                    var lenBytes = BitConverter.GetBytes(len);
                    var m = nv.Mask(newOff);
                    for (int i = 0; i < 8; i++) lenBytes[i] ^= m[i];
                    outFs.Position = newOff;
                    outFs.Write(lenBytes);
                    _fs.Position = f.Offset + 8;
                    for (long left = len; left > 0;)
                    {
                        int n = _fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                        if (n <= 0) throw new CryptographicException("Vault file is damaged.");
                        outFs.Write(buf, 0, n); left -= n;
                    }
                    ne.Files.Add(new VaultFile { RelativePath = f.RelativePath, Offset = newOff, Size = f.Size });
                }
                nv.Entries.Add(ne);
            }
            nv.SaveIndex();
            nv._garbage = 0; nv.WriteSuper();
            outFs.Flush(true);
        }
        var dek = (byte[])_dek.Clone();
        _fs.Dispose();
        File.Move(tmp, Path, overwrite: true);
        var fs = new FileStream(Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var v = new VaultContainer(Path, fs, dek);
        v.LoadIndex();
        CryptographicOperations.ZeroMemory(_dek);
        return v;
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_dek);
        CryptographicOperations.ZeroMemory(_macKey);
        _fs.Dispose();
    }

    private sealed class HashStream(IncrementalHash h) : Stream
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
