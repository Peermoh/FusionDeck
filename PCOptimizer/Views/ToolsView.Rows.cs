using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>
/// Row pictures for the list pages (Uninstaller, Large files, Duplicates, Junk cleaner).
/// ConverterParameter: "letter" (a program's first letter), "junk" (a junk category name), "file" (a found file),
/// "ctx" (a right-click entry) or "maker" (who added right-click entries).
/// </summary>
public sealed class ListIcon : IValueConverter
{
    public static readonly ListIcon Instance = new();

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var mode = parameter as string ?? "letter";
        try
        {
            return mode switch
            {
                "junk" when value is JunkCategory c => ListUi.Glass(JunkGlass(c), 36),
                "file" when value is FoundFile f => ListUi.Glass(FileGlass(f), 32),
                // right-click menu: Windows' own entries get the Windows picture, app entries their maker's letter
                "ctx" when value is CtxEntry e => e.IsWindows ? ListUi.Glass("monitor", 32) : ListUi.Letter(e.Publisher.Length > 0 ? e.Publisher : e.Name, 32),
                "maker" => value as string == "Windows" ? ListUi.Glass("monitor", 32) : ListUi.Letter(value as string ?? "", 32),
                _ => ListUi.Letter(value as string ?? "", 34),
            };
        }
        catch { return null; }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;

    internal static string JunkGlass(JunkCategory c)
    {
        if (c.IsRecycleBin) return "trash";
        var n = c.Name.ToLowerInvariant();
        if (n.Contains("chrome") || n.Contains("edge") || n.Contains("brave") || n.Contains("firefox") || n.Contains("delivery")) return "globe";
        if (n.Contains("update")) return "monitor";
        if (n.Contains("shader") || n.Contains("gpu")) return "game";
        if (n.Contains("thumbnail")) return "eye";
        if (n.Contains("crash") || n.Contains("error") || n.Contains("log")) return "chart";
        return "trash";
    }

    internal static string FileGlass(FoundFile f)
    {
        if (f.IsComponent) return "shield";
        return Path.GetExtension(f.Path).ToLowerInvariant() switch
        {
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".webm" or ".m4v" => "monitor",
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".heic" or ".raw" or ".cr2" or ".nef" or ".bmp" or ".webp" or ".psd" => "eye",
            ".mp3" or ".flac" or ".wav" or ".m4a" or ".aac" or ".ogg" => "pulse",
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => "chart",
            ".iso" or ".img" or ".vhd" or ".vhdx" or ".vmdk" => "chip",
            ".msi" or ".msix" or ".appx" => "rocket",
            ".pak" or ".bin" or ".dat" or ".cache" or ".bundle" => "game",
            _ => "trash",
        };
    }
}

/// <summary>"12 days", "3 weeks", "1 year +" from a file date (local or UTC). Unknown dates show a dash.</summary>
public sealed class AgeText : IValueConverter
{
    public static readonly AgeText Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DateTime d ? Age(d) : "—";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;

    internal static string Age(DateTime d)
    {
        if (d == default || d.Year < 1990) return "—";
        var then = d.Kind == DateTimeKind.Utc ? d.ToLocalTime() : d;
        var days = (DateTime.Now - then).TotalDays;
        return days switch
        {
            < 0 => then.ToString("d MMM yyyy"),
            < 1 => "Today",
            < 2 => "Yesterday",
            < 14 => $"{(int)days} days",
            < 60 => $"{(int)(days / 7)} weeks",
            < 365 => $"{(int)(days / 30)} months",
            < 730 => "1 year +",
            _ => $"{(int)(days / 365)} years +",
        };
    }
}

/// <summary>One program in the Uninstaller list, with a tick for "uninstall several in turn".</summary>
public sealed class ProgramRow : INotifyPropertyChanged
{
    public ProgramRow(InstalledProgram p) { Program = p; }
    public InstalledProgram Program { get; }
    public string Name => Program.Name;
    public string SubLine => string.Join(" · ", new[] { Program.Publisher, Program.Version, Program.Scope }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public string SizeText => Program.SizeBytes > 0 ? Program.SizeText : "—";
    public string DateText => string.IsNullOrWhiteSpace(Program.InstallDate) ? "—" : Program.InstallDate;
    public string LocationLabel => Program.LocationLabel;
    public string RegistryPath => string.IsNullOrWhiteSpace(Program.RegistryPath) ? "Not recorded" : Program.RegistryPath;
    internal DateTime Installed => DateTime.TryParse(Program.InstallDate, CultureInfo.CurrentCulture, DateTimeStyles.None, out var d) ? d : DateTime.MinValue;

    private bool _ticked;
    public bool IsTicked { get => _ticked; set { if (_ticked == value) return; _ticked = value; PropertyChanged?.Invoke(this, new(nameof(IsTicked))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class ToolsView
{
    /// <summary>
    /// The header band names the tab on screen ("Uninstaller", "Large files" …), so it shows that tool's own
    /// one-line description (Helpers/ToolText) and the side column's tips follow it.
    /// </summary>
    private void HeadingFollowsTab()
    {
        var tab = new[] { TUninst, TLarge, TDup, TDrives, TTimer, TCtx }.FirstOrDefault(t => t.IsChecked == true);
        if (tab?.Content is string name && ToolPageHeading.Title != name) ToolPageHeading.Title = name;
    }
}
