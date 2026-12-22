using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

// Driver updates: stat tiles for the summary and a large message in the empty list area
// (before the first check, while checking, and when everything is up to date).
public partial class SystemInfoView
{
    private DateTime? _drvCheckedAt;
    private List<string> _drvNotes = new();
    private bool _drvChecking;
    /// <summary>Reason the last check failed; null when it finished (or never ran). A failed check never shows "up to date".</summary>
    private string? _drvFailed;

    private static string DriverSources() => "Windows Update · NVIDIA" + (DeviceInfo.IsAsus ? " · ASUS" : "");

    private static Border StatTile(string label, int value, ListUi.Tone tone)
    {
        var p = new StackPanel();
        var v = new TextBlock { Text = value.ToString("N0"), FontSize = 26, FontWeight = FontWeights.SemiBold };
        v.SetResourceReference(TextBlock.ForegroundProperty, tone switch
        {
            ListUi.Tone.Warn => "WarnBrush", ListUi.Tone.Accent => "AccentLightBrush", ListUi.Tone.Good => "GoodBrush", ListUi.Tone.Bad => "BadBrush", _ => "TextBrush",
        });
        var l = new TextBlock { Text = label, FontSize = 12.5 };
        l.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        p.Children.Add(v); p.Children.Add(l);
        var b = new Border { Child = p, CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 10, 0), BorderThickness = new Thickness(1) };
        b.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        b.SetResourceReference(Border.BorderBrushProperty, tone == ListUi.Tone.Warn ? "WarnBrush" : "BorderBrush");
        return b;
    }

    private void ShowDriverTiles()
    {
        int devices = _rows.Count(r => r.Hw != null), updates = _rows.Count(r => r.CanInstall && !r.IsAddOn),
            addons = _rows.Count(r => r.CanInstall && r.IsAddOn), issues = _rows.Count(r => r.HasProblem);
        var g = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 4) };
        g.Children.Add(StatTile("Devices checked", devices, ListUi.Tone.Neutral));
        g.Children.Add(StatTile("Driver updates", updates, updates > 0 ? ListUi.Tone.Accent : ListUi.Tone.Good));
        g.Children.Add(StatTile("Optional add-ons", addons, ListUi.Tone.Neutral));
        g.Children.Add(StatTile("Device issues", issues, issues > 0 ? ListUi.Tone.Warn : ListUi.Tone.Good));
        DriverSummary.Content = g;
        if (issues > 0 && g.Children[3] is FrameworkElement tile) ListUi.Attention(tile);
    }

    /// <summary>Fills the list area when it has nothing to show.</summary>
    private void ShowDriverEmpty()
    {
        bool listEmpty = DrvList.Items.Count == 0;
        if (!listEmpty && !_drvChecking) { DrvEmpty.Content = null; DrvEmpty.Visibility = Visibility.Collapsed; return; }
        DrvEmpty.Visibility = Visibility.Visible;
        var p = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520 };
        TextBlock Line(string text, double size, string brush, FontWeight weight, double top = 0)
        {
            var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            p.Children.Add(t);
            return t;
        }
        FrameworkElement Badge(string glass, string mark, string brush)
        {
            var host = new Grid { Width = 104, Height = 104, HorizontalAlignment = HorizontalAlignment.Center };
            host.Children.Add(ListUi.Glass(glass, 96));
            if (mark.Length > 0)
            {
                var dot = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(19), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, BorderThickness = new Thickness(3) };
                dot.SetResourceReference(Border.BackgroundProperty, brush);
                dot.SetResourceReference(Border.BorderBrushProperty, "CardBrush");
                dot.Child = new TextBlock { Text = mark, FontSize = 19, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                host.Children.Add(dot);
            }
            p.Children.Add(host);
            return host;
        }
        if (_drvChecking)
        {
            Badge("chip", "", "AccentBrush");
            Line("Checking your drivers…", 20, "TextBrush", FontWeights.SemiBold, 14);
            Line("Reading your hardware and asking " + DriverSources() + ". This takes a minute or two.", 13, "SubTextBrush", FontWeights.Normal, 6);
            var bar = new ProgressBar { IsIndeterminate = true, Height = 6, Width = 260, Margin = new Thickness(0, 14, 0, 0) };
            p.Children.Add(bar);
        }
        else if (_drvFailed != null)
        {
            var badge = Badge("chip", "!", "WarnBrush");
            Line("Check didn't finish – " + _drvFailed, 20, "WarnBrush", FontWeights.SemiBold, 14);
            Line("Driver status is unknown. Nothing was installed. Check your internet connection and try again.", 13, "SubTextBrush", FontWeights.Normal, 6);
            var again = new Button { Content = "Check again", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) };
            again.SetResourceReference(StyleProperty, "Primary");
            Icon.SetGlyph(again, "\uE72C");
            again.Click += DrvScan_Click;
            p.Children.Add(again);
            ListUi.Attention(badge);
        }
        else if (_drvCheckedAt is not { } at)
        {
            Badge("chip", "", "AccentBrush");
            Line("Check my drivers", 22, "TextBrush", FontWeights.SemiBold, 14);
            Line("FusionDeck reads the devices in this PC and asks " + DriverSources() + " for newer drivers. Nothing is installed without asking you.", 13, "SubTextBrush", FontWeights.Normal, 6);
            var go = new Button { Content = "Check my drivers", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) };
            go.SetResourceReference(StyleProperty, "Primary");
            Icon.SetGlyph(go, "\uE721");
            go.Click += DrvScan_Click;
            p.Children.Add(go);
        }
        else
        {
            int devices = _rows.Count(r => r.Hw != null);
            bool incomplete = _drvNotes.Count > 0;
            bool hasRows = _rows.Any(r => r.NeedsAttention);
            if (hasRows)
            {
                // the list is filtered to "needs attention" and nothing matches the filter (should not happen); keep it simple
                Badge("chip", "", "AccentBrush");
                Line("Nothing to show with the current filter", 18, "TextBrush", FontWeights.SemiBold, 14);
            }
            else
            {
                var badge = Badge("shield", incomplete ? "!" : "\u2713", incomplete ? "WarnBrush" : "GoodBrush");
                Line(incomplete ? "No updates found, but the check was incomplete" : "Your drivers are up to date", 22, incomplete ? "WarnBrush" : "TextBrush", FontWeights.SemiBold, 14);
                Line($"{devices} devices checked  ·  last checked {at:HH:mm}", 14, "TextBrush", FontWeights.SemiBold, 6);
                Line("Sources checked: " + DriverSources(), 12.5, "SubTextBrush", FontWeights.Normal, 4);
                if (incomplete) Line(string.Join(" ", _drvNotes), 12.5, "WarnBrush", FontWeights.Normal, 6);
                Line("Turn on \"Show all devices\" to see every device and its driver.", 12.5, "SubTextBrush", FontWeights.Normal, 10);
                if (incomplete) ListUi.Attention(badge);
            }
        }
        DrvEmpty.Content = p;
    }
}
