using System.IO;
using System.Net.Http;

namespace PCOptimizer.Services;

public record RemoteFile(string Id, string Name, long Size, DateTime Modified)
{
    public string Info => $"{Modified:g} · {Helpers.Format.Bytes(Size)}";
}

/// <summary>A place backups can be uploaded to, listed, downloaded from and deleted from.</summary>
public interface IRemoteStore
{
    /// <summary>Checks the connection; returns who/where it is (shown to the user).</summary>
    Task<string> TestAsync(CancellationToken ct);
    Task UploadAsync(string localFile, string name, Action<long>? progress, CancellationToken ct);
    Task<List<RemoteFile>> ListAsync(CancellationToken ct);
    Task DownloadAsync(RemoteFile f, string localFile, Action<long>? progress, CancellationToken ct);
    Task DeleteAsync(RemoteFile f, CancellationToken ct);
}

/// <summary>A file-system destination: USB drive, second disk, network share, or a synced cloud folder (OneDrive, Google Drive for desktop, Dropbox …).</summary>
public sealed class FolderStore(string folder) : IRemoteStore
{
    public string Folder => folder;

    public Task<string> TestAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var probe = Path.Combine(folder, ".pcopt-test-" + Guid.NewGuid().ToString("N")[..8]);
        File.WriteAllText(probe, "ok");
        File.Delete(probe);
        string fs = "";
        try { if (!folder.StartsWith(@"\\")) { var d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!); fs = $" · {d.DriveFormat}, {Helpers.Format.Bytes(d.AvailableFreeSpace)} free"; } } catch { }
        return Task.FromResult(folder + fs);
    }

    public async Task UploadAsync(string localFile, string name, Action<long>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var dest = Path.Combine(folder, name);
        await Task.Run(() => CopyVerified(localFile, dest, progress, ct), ct);
    }

    internal static void CopyVerified(string from, string dest, Action<long>? progress, CancellationToken ct)
    {
        var tmp = dest + ".tmp";
        try
        {
            using (var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
            using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                var buf = new byte[1 << 20];
                long done = 0; int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); dst.Write(buf, 0, n); done += n; progress?.Invoke(done); }
                dst.Flush(true);
            }
            byte[] a, b;
            using (var f = File.OpenRead(from)) a = System.Security.Cryptography.SHA256.HashData(f);
            using (var f = File.OpenRead(tmp)) b = System.Security.Cryptography.SHA256.HashData(f);
            if (!a.SequenceEqual(b)) throw new IOException("The copy didn't verify – the drive may be faulty.");
            File.Move(tmp, dest, overwrite: true);
        }
        catch { try { File.Delete(tmp); } catch { } throw; }
    }

    public Task<List<RemoteFile>> ListAsync(CancellationToken ct) => Task.FromResult(
        !Directory.Exists(folder) ? new List<RemoteFile>() :
        Directory.GetFiles(folder, "*.pcv").Select(f => new FileInfo(f)).Select(i => new RemoteFile(i.FullName, i.Name, i.Length, i.LastWriteTime)).ToList());

    public Task DownloadAsync(RemoteFile f, string localFile, Action<long>? progress, CancellationToken ct) =>
        Task.Run(() => CopyVerified(f.Id, localFile, progress, ct), ct);

    public Task DeleteAsync(RemoteFile f, CancellationToken ct) { File.Delete(f.Id); return Task.CompletedTask; }
}

/// <summary>Reads a file in chunks for uploads, reporting progress.</summary>
internal static class Chunks
{
    public static async Task<int> ReadChunk(Stream s, byte[] buf, int want, CancellationToken ct)
    {
        int got = 0;
        while (got < want)
        {
            int n = await s.ReadAsync(buf.AsMemory(got, want - got), ct);
            if (n <= 0) break;
            got += n;
        }
        return got;
    }

    public static async Task DownloadTo(HttpResponseMessage resp, string localFile, Action<long>? progress, CancellationToken ct)
    {
        if (!resp.IsSuccessStatusCode) throw new CloudException($"Download failed: {(int)resp.StatusCode} {resp.ReasonPhrase}");
        var tmp = localFile + ".part";
        try
        {
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                var buf = new byte[1 << 20];
                long done = 0; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0) { await dst.WriteAsync(buf.AsMemory(0, n), ct); done += n; progress?.Invoke(done); }
            }
            File.Move(tmp, localFile, overwrite: true);
        }
        catch { try { File.Delete(tmp); } catch { } throw; }
    }
}
