using System.IO;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace PCOptimizer.Services;

public record SyncedFolder(string Service, string Path);

/// <summary>
/// Cloud apps that keep a folder on this PC in sync (OneDrive, Google Drive for desktop, Dropbox, iCloud, MEGA, pCloud, Box).
/// A backup written there is uploaded by that app – no sign-in needed in PC Optimizer.
/// </summary>
public static class CloudFolders
{
    public static List<SyncedFolder> Detect()
    {
        var found = new List<SyncedFolder>();
        void Add(string service, string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                path = Path.GetFullPath(path.TrimEnd('\\'));
                if (Directory.Exists(path) && found.All(f => !f.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) found.Add(new SyncedFolder(service, path));
            }
            catch { }
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        // OneDrive (personal + work/school)
        Add("OneDrive", Environment.GetEnvironmentVariable("OneDriveConsumer"));
        Add("OneDrive (work or school)", Environment.GetEnvironmentVariable("OneDriveCommercial"));
        Add("OneDrive", Environment.GetEnvironmentVariable("OneDrive"));
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var acc = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts");
                foreach (var n in acc?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    using var k = acc!.OpenSubKey(n);
                    Add(n.StartsWith("Business", StringComparison.OrdinalIgnoreCase) ? "OneDrive (work or school)" : "OneDrive", k?.GetValue("UserFolder") as string);
                }
            }
            catch { }
        }

        // Google Drive for desktop: a virtual drive labelled "Google Drive" with "My Drive" inside; older Backup & Sync used a folder
        foreach (var d in SafeDrives())
        {
            try
            {
                if (d.VolumeLabel.Contains("Google Drive", StringComparison.OrdinalIgnoreCase))
                {
                    Add("Google Drive", Path.Combine(d.Name, "My Drive"));
                    Add("Google Drive", Path.Combine(d.Name, "Meine Ablage"));
                }
                if (d.VolumeLabel.Contains("pCloud", StringComparison.OrdinalIgnoreCase)) Add("pCloud", d.Name);
            }
            catch { }
        }
        Add("Google Drive", Path.Combine(home, "Google Drive"));
        Add("Google Drive", Path.Combine(home, "My Drive"));

        // Dropbox: info.json names the folder(s)
        foreach (var info in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) }
                     .Select(b => Path.Combine(b, "Dropbox", "info.json")))
        {
            try
            {
                if (!File.Exists(info)) continue;
                var j = JsonNode.Parse(File.ReadAllText(info)) as JsonObject;
                foreach (var kv in j ?? new JsonObject())
                    Add(kv.Key == "business" ? "Dropbox (business)" : "Dropbox", kv.Value?["path"]?.ToString());
            }
            catch { }
        }
        Add("Dropbox", Path.Combine(home, "Dropbox"));

        Add("iCloud Drive", Path.Combine(home, "iCloudDrive"));
        Add("MEGA", Path.Combine(home, "MEGA"));
        Add("MEGA", Path.Combine(docs, "MEGAsync"));
        Add("MEGA", Path.Combine(home, "MEGAsync"));
        Add("pCloud", Path.Combine(home, "pCloud Drive"));
        Add("Box", Path.Combine(home, "Box"));
        Add("Proton Drive", Path.Combine(home, "Proton Drive"));
        Add("Sync.com", Path.Combine(home, "Sync"));
        return found;
    }

    private static IEnumerable<DriveInfo> SafeDrives()
    {
        foreach (var d in DriveInfo.GetDrives())
        {
            bool ok;
            try { ok = d.IsReady; } catch { ok = false; }
            if (ok) yield return d;
        }
    }
}
