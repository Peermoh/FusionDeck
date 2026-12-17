using System.Net;
using System.Net.Mail;

namespace PCOptimizer.Services;

/// <summary>
/// Sends mail to the registered email: through the signed-in Google account (Gmail API, "Sign in with Google") when
/// there is one, otherwise – or if that fails – through the user's own SMTP account (e.g. Gmail with an App Password).
/// </summary>
public static class EmailService
{
    private static bool SmtpReady
    {
        get
        {
            var s = AppSettings.Current;
            return s.SmtpHost.Length > 0 && s.SmtpUser.Length > 0 && s.SmtpPassword.Length > 0;
        }
    }

    private static bool GoogleReady => AppSettings.Current.EmailViaGoogle && GoogleAccount.CanSendMail;

    public static bool IsConfigured => AppSettings.Current.RegisteredEmail.Contains('@') && (GoogleReady || SmtpReady);

    /// <summary>"via Google (name@gmail.com)" / "via SMTP" – shown in Settings.</summary>
    public static string Route => GoogleReady ? $"via your Google account {GoogleAccount.Acc.Email}" + (SmtpReady ? " (SMTP as fallback)" : "") : SmtpReady ? "via SMTP" : "not set up";

    public static async Task<(bool ok, string message)> SendAsync(string subject, string body)
    {
        var s = AppSettings.Current;
        if (!IsConfigured) return (false, "Email is not set up yet (Settings → Registered email: sign in with Google, or fill in SMTP).");
        string? googleError = null;
        if (GoogleReady)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                await GoogleAccount.SendMailAsync(s.RegisteredEmail, subject, body, cts.Token);
                ActivityLog.Add("Email", $"Sent \"{subject}\" to the registered email via Google");
                return (true, "Email sent.");
            }
            catch (Exception ex)
            {
                googleError = ex.Message;
                ActivityLog.Add("Email", "Google send failed: " + ex.Message);
                if (!SmtpReady) return (false, "Google: " + ex.Message);
            }
        }
        try
        {
            using var client = new SmtpClient(s.SmtpHost, s.SmtpPort)
            {
                EnableSsl = true, // STARTTLS on port 587
                Credentials = new NetworkCredential(s.SmtpUser, s.SmtpPassword),
                Timeout = 30_000,
            };
            using var msg = new MailMessage(s.SmtpUser.Contains('@') ? s.SmtpUser : s.RegisteredEmail, s.RegisteredEmail, subject, body);
            await client.SendMailAsync(msg);
            ActivityLog.Add("Email", $"Sent \"{subject}\" to the registered email via SMTP");
            return (true, googleError == null ? "Email sent." : "Email sent via SMTP (Google failed: " + googleError + ")");
        }
        catch (Exception ex)
        {
            ActivityLog.Add("Email", "Send failed: " + ex.Message);
            return (false, (googleError != null ? "Google: " + googleError + " · SMTP: " : "") + ex.Message + (ex.InnerException != null ? " – " + ex.InnerException.Message : ""));
        }
    }

    /// <summary>The "I forgot everything" email: hotkeys + vault recovery key.</summary>
    public static async Task<(bool ok, string message)> SendRecoveryDetailsAsync()
    {
        var s = AppSettings.Current;
        var recovery = VaultService.StoredRecoveryKey();
        var body =
$@"PC Optimizer – your recovery details
Computer: {Environment.MachineName}   User: {Environment.UserName}   Sent: {DateTime.Now:f}

HOTKEYS
  Show / hide the vault menu : {s.HotkeyVault}
  Show / hide the gadget     : {s.HotkeyGadget}
  Open PC Optimizer          : {s.HotkeyOpen}
  Gadget click-through on/off: {s.HotkeyClickThrough}
  (You can also open the app from the tray icon next to the clock.)

VAULT RECOVERY KEY
  {(recovery ?? "(no vault set up, or email recovery was turned off)")}

To regain access: press the vault hotkey, choose ""Forgot password?"", enter the recovery key above,
then pick a new password.

Anyone who reads this email can open your vault. Delete it once you have stored the key somewhere safe,
and keep this email account protected with 2-step verification.";
        return await SendAsync("PC Optimizer – recovery details", body);
    }
}
