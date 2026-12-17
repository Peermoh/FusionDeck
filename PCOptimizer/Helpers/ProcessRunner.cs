using System.Diagnostics;
using System.Text;

namespace PCOptimizer.Helpers;

public record CommandResult(int ExitCode, string Output);

/// <summary>Runs a console tool hidden and captures its output.</summary>
public static class ProcessRunner
{
    public static async Task<CommandResult> RunAsync(string file, string args, int timeoutMs = 120_000)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = new Process { StartInfo = psi };
        var sb = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null && !IsClixml(e.Data)) lock (sb) sb.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null && !IsClixml(e.Data)) lock (sb) sb.AppendLine(e.Data); };
        try
        {
            p.Start();
        }
        catch (Exception ex)
        {
            return new CommandResult(-1, ex.Message);
        }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using var cts = new CancellationTokenSource(timeoutMs);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            return new CommandResult(-1, sb + "\n(timed out)");
        }
        return new CommandResult(p.ExitCode, sb.ToString().Trim());
    }

    /// <summary>
    /// PowerShell started with redirected output writes its progress bars ("Preparing modules for first use…") as
    /// serialized CLIXML on stderr. That's not output – without this filter it was read as results (e.g. a fake
    /// "drive health warning" in Smart Scan).
    /// </summary>
    public static bool IsClixml(string line)
    {
        var t = line.TrimStart();
        return t.StartsWith("#< CLIXML", StringComparison.Ordinal) || t.StartsWith("<Objs ", StringComparison.Ordinal) || t.StartsWith("<Obj S=", StringComparison.Ordinal);
    }
}
