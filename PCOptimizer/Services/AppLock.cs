using System.Security.Cryptography;

namespace PCOptimizer.Services;

/// <summary>
/// Optional password for opening PC Optimizer's window (Settings → App lock).
/// It's a privacy screen against other people at this PC, not encryption: the vault keeps its own, separate password.
/// Only a salted PBKDF2-SHA256 hash is stored, never the password.
/// </summary>
public static class AppLock
{
    private const int Iterations = 210_000;

    public static bool Enabled => !string.IsNullOrEmpty(AppSettings.Current.AppLockHash);

    /// <summary>True until the right password is typed; set again when the window goes to the tray.</summary>
    public static bool Locked { get; set; } = true;

    private static byte[] Derive(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);

    public static void SetPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        AppSettings.Current.AppLockSalt = Convert.ToBase64String(salt);
        AppSettings.Current.AppLockHash = Convert.ToBase64String(Derive(password, salt));
        AppSettings.Current.Save();
        Locked = false;
        ActivityLog.Add("App lock", "Password set");
    }

    public static void Remove()
    {
        AppSettings.Current.AppLockHash = AppSettings.Current.AppLockSalt = "";
        AppSettings.Current.Save();
        Locked = false;
        ActivityLog.Add("App lock", "Password removed");
    }

    public static bool Check(string password)
    {
        try
        {
            var salt = Convert.FromBase64String(AppSettings.Current.AppLockSalt);
            var want = Convert.FromBase64String(AppSettings.Current.AppLockHash);
            return CryptographicOperations.FixedTimeEquals(Derive(password, salt), want);
        }
        catch { return false; }
    }

    private static int _failures;

    /// <summary>Asks for the password when the lock is on. Returns true when the window may open.</summary>
    public static bool Unlock()
    {
        if (!Enabled || !Locked) return true;
        for (int i = 0; i < 3; i++)
        {
            var pw = Windows.InputDialog.Ask(null, "PC Optimizer is locked", i == 0 ? "Enter the app password to open PC Optimizer:" : "Wrong password – try again:", topmost: true);
            if (pw == null) return false;
            if (Check(pw)) { Locked = false; _failures = 0; return true; }
            _failures++;
            Thread.Sleep(Math.Min(4000, 400 * _failures)); // slows guessing down
        }
        ActivityLog.Add("App lock", "Three wrong passwords – window stayed locked");
        return false;
    }
}
