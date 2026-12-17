using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Controls;

/// <summary>"Reset to defaults" for one page (Section = page key) or everything (Section = "all").
/// Always lists what will change and asks Yes/No first; then reloads the page(s).</summary>
public class ResetButton : Button
{
    public string Section { get; set; } = "";

    public ResetButton()
    {
        SetResourceReference(StyleProperty, typeof(Button)); // implicit styles don't apply to subclasses
        Content = "Reset to defaults";
        Icon.SetGlyph(this, "\uE777");
        ToolTip = "Put this page's settings back to their defaults (asks first)";
        Click += async (_, _) => await RunAsync();
    }

    private async Task RunAsync()
    {
        bool all = Section == "all";
        var sections = all ? ResetService.All : ResetService.Get(Section) is { } one ? new[] { one } : Array.Empty<ResetSection>();
        if (sections.Length == 0) return;

        var text = string.Join("\n\n", sections.Select(s => (all ? s.Title.ToUpperInvariant() + "\n" : "") + string.Join("\n", s.Describe().Select(l => "•  " + l))));
        var title = all ? "Reset all PC Optimizer changes" : $"Reset {sections[0].Title}";
        if (SkinDialog.Show(Window.GetWindow(this), $"This will:\n\n{text}\n\nYour vault and its files are never touched by a reset.\n\nContinue?",
                title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        IsEnabled = false;
        var results = new List<string>();
        foreach (var s in sections)
        {
            try { results.AddRange((await s.Run()).Select(r => (all ? s.Title + ": " : "") + r)); }
            catch (Exception ex) { results.Add($"{s.Title}: failed – {ex.Message}"); }
        }
        ActivityLog.Add("Reset", title + " – " + string.Join(" | ", results));
        IsEnabled = true;
        SkinDialog.Show(Window.GetWindow(this), "Done:\n\n" + string.Join("\n", results.Select(r => "•  " + r)), title);

        if (Window.GetWindow(this) is MainWindow mw) mw.ReloadPages(all ? null : sections[0].Key);
    }
}
