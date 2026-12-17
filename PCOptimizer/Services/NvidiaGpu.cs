using System.IO;
using PCOptimizer.Helpers;

namespace PCOptimizer.Services;

/// <summary>
/// NVIDIA GPU temperature via nvidia-smi (installed with the NVIDIA driver).
/// On Optimus laptops the GPU switches fully off when no game / 3D app uses it, and then has no
/// temperature to read. Asking nvidia-smi wakes it up (costs battery), so it's only used on request
/// or when "keep reading" is switched on.
/// </summary>
public static class NvidiaGpu
{
    public static string? SmiPath
    {
        get
        {
            var sys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");
            if (File.Exists(sys)) return sys;
            var old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvidia-smi.exe");
            return File.Exists(old) ? old : null;
        }
    }

    /// <summary>(temperature °C, GPU name) or null. Wakes the GPU if it was asleep.</summary>
    public static async Task<(int temp, string name)?> ReadAsync()
    {
        if (SmiPath is not { } smi) return null;
        var r = await ProcessRunner.RunAsync(smi, "--query-gpu=temperature.gpu,name --format=csv,noheader,nounits", 8000);
        if (r.ExitCode != 0) return null;
        var parts = r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0].Split(',', 2);
        return parts.Length == 2 && int.TryParse(parts[0].Trim(), out int t) && t is > 0 and < 120 ? (t, parts[1].Trim()) : null;
    }
}
