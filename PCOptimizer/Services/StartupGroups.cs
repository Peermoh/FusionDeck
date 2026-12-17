using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;

namespace PCOptimizer.Services;

/// <summary>Startup entries of one maker (e.g. every NVIDIA or Adobe entry), so they can be switched off together.</summary>
public sealed class StartupGroup : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public required List<StartupItem> Items { get; init; }
    public ImageSource? Icon { get; init; }
    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";
    public bool HasIcon => Icon != null;

    /// <summary>true = all on, false = all off, null = some on (the group switch shows half-way).</summary>
    public bool? AllState => Items.All(i => i.IsEnabled) ? true : Items.Any(i => i.IsEnabled) ? null : false;
    public string Summary => Items.Count == 1 ? (Items[0].IsEnabled ? "1 app · on" : "1 app · off")
        : $"{Items.Count} entries · {Items.Count(i => i.IsEnabled)} on";

    public void Refresh()
    {
        PropertyChanged?.Invoke(this, new(nameof(AllState)));
        PropertyChanged?.Invoke(this, new(nameof(Summary)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public static class StartupGrouping
{
    /// <summary>The program file in a startup command line ("C:\x\a.exe" --tray → C:\x\a.exe).</summary>
    public static string? ExePath(string command)
    {
        var c = Environment.ExpandEnvironmentVariables(command.Trim());
        string path;
        if (c.StartsWith('"')) { int e = c.IndexOf('"', 1); path = e > 0 ? c[1..e] : c.Trim('"'); }
        else
        {
            int e = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            path = e > 0 ? c[..(e + 4)] : c.Split(' ')[0];
        }
        return File.Exists(path) ? path : null;
    }

    private static readonly string[] Suffixes = { " Corporation", " Corp.", " Corp", " Incorporated", " Inc.", " Inc", " Ltd.", " Ltd", " LLC", " GmbH", " Co.,", " Co.", " Limited", ",", "." };

    /// <summary>Short maker name from the program's file details ("NVIDIA Corporation" → "NVIDIA").</summary>
    public static string Maker(StartupItem item)
    {
        string? company = null;
        try { if (ExePath(item.Command) is { } exe) company = FileVersionInfo.GetVersionInfo(exe).CompanyName; } catch { }
        company = company?.Trim();
        if (string.IsNullOrEmpty(company)) return "Other (maker not shown)";
        if (company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) return "Microsoft";
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var s in Suffixes)
                if (company.EndsWith(s, StringComparison.OrdinalIgnoreCase) && company.Length > s.Length + 1) { company = company[..^s.Length].TrimEnd(); changed = true; }
        }
        return company;
    }

    private static ImageSource? IconOf(StartupItem item)
    {
        try
        {
            if (ExePath(item.Command) is not { } exe) return null;
            using var ico = System.Drawing.Icon.ExtractAssociatedIcon(exe);
            if (ico == null) return null;
            var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(ico.Handle, System.Windows.Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(32, 32));
            src.Freeze(); // made on a worker thread, shown on the UI thread
            return src;
        }
        catch { return null; }
    }

    /// <summary>Groups by maker; biggest groups first, the "maker not shown" group last.</summary>
    public static List<StartupGroup> Build(List<StartupItem> items) =>
        items.GroupBy(Maker, StringComparer.OrdinalIgnoreCase)
             .Select(g => new StartupGroup { Name = g.Key, Items = g.OrderBy(i => i.Name).ToList(), Icon = g.Select(IconOf).FirstOrDefault(i => i != null) })
             .OrderBy(g => g.Name.StartsWith("Other (") ? 1 : 0).ThenByDescending(g => g.Items.Count(i => i.IsEnabled)).ThenBy(g => g.Name)
             .ToList();
}
