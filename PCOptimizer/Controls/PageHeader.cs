using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCOptimizer.Helpers;

namespace PCOptimizer.Controls;

/// <summary>
/// The header band at the top of every page (approved mockup): a glass picture, the page title, one line saying
/// what the page is for, an optional status chip and "Reset to defaults", on a card tinted with the picture's colour.
/// </summary>
public class PageHeader : Border
{
    private readonly Image _art = new() { Width = 64, Height = 64, Margin = new Thickness(-4, -4, 12, -4), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new() { FontSize = 26, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _subtitle = new() { FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
    private readonly TextBlock _chipText = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _chip = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly StackPanel _right = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _tint = new() { IsHitTestVisible = false };
    private readonly HelpTip _help = new();
    private string _glyph = "";

    /// <summary>
    /// Extra explanation for the page or tool, shown in a (?) beside the title instead of as more text on the page.
    /// Empty hides the (?). Text identical to the one-line subtitle is not repeated.
    /// </summary>
    public string Help
    {
        get => _help.Text;
        set => _help.Text = string.Equals((value ?? "").Trim().TrimEnd('.'), _subtitle.Text.Trim().TrimEnd('.'), StringComparison.OrdinalIgnoreCase) ? "" : value ?? "";
    }
    private string _raw = "";

    public PageHeader()
    {
        Margin = new Thickness(0, 0, 0, 16);
        Padding = new Thickness(18, 14, 18, 14);
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "CardBrush");
        SetResourceReference(BorderBrushProperty, "BorderBrush");
        SetResourceReference(CornerRadiusProperty, "CardRadius");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _subtitle.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        _chipText.SetResourceReference(TextBlock.ForegroundProperty, "AccentLightBrush");
        _chip.SetResourceReference(Border.BackgroundProperty, "SelectedBrush");
        _chip.Child = _chipText;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        // title, then a small (?) with the longer explanation (shown on hover / keyboard focus)
        var titleRow = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(_title, Dock.Left);
        DockPanel.SetDock(_help, Dock.Left);
        _help.Margin = new Thickness(10, 4, 0, 0);
        titleRow.Children.Add(_title);
        titleRow.Children.Add(_help);
        text.Children.Add(titleRow);
        text.Children.Add(_subtitle);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(_right, 2);
        _right.Children.Add(_chip);
        grid.Children.Add(_art);
        grid.Children.Add(text);
        grid.Children.Add(_right);
        // the colour glow sits behind the content, inside the card's rounded corners
        _tint.Margin = new Thickness(-18, -14, -18, -14);
        Grid.SetColumnSpan(_tint, 3);
        _tint.SetBinding(Border.CornerRadiusProperty, new System.Windows.Data.Binding("CornerRadius") { Source = this });
        grid.Children.Insert(0, _tint);
        Child = grid;
        Loaded += (_, _) => { Paint(); Chip = StateChip(_raw); };
    }

    /// <summary>Symbol-font glyph, drawn on the glass tile when the page has no picture of its own.</summary>
    public string Glyph { get => _glyph; set { _glyph = value ?? ""; Paint(); } }

    public string Title
    {
        get => _title.Text;
        set
        {
            _raw = value ?? "";
            _title.Text = Services.SkinService.Case(_raw);
            var words = ToolText.For(_raw);
            _subtitle.Text = words?.Description ?? "";
            _subtitle.Visibility = _subtitle.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            // "Reset to defaults" only where there's something of yours to reset (not on read-only tools).
            foreach (var r in Resets) r.Visibility = NoReset.Contains(_raw) ? Visibility.Collapsed : Visibility.Visible;
            Paint();
            Chip = StateChip(_raw);
            TitleChanged?.Invoke(this, _raw);
        }
    }

    /// <summary>Raised when the page switches to another tool (so the side column can follow).</summary>
    public event EventHandler<string>? TitleChanged;

    /// <summary>A short status shown at the right of the band (e.g. "Turbo · set by FusionDeck"); empty hides it.</summary>
    public string Chip
    {
        get => _chipText.Text;
        set { _chipText.Text = value ?? ""; _chip.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible; }
    }

    /// <summary>Re-reads the state shown at the right of the band (after the page changed it).</summary>
    public void RefreshChip() => Chip = StateChip(_raw);

    /// <summary>A short state for tools whose setting FusionDeck keeps itself (no hardware read needed).</summary>
    static string StateChip(string title)
    {
        var s = Services.AppSettings.Current;
        try
        {
            return title switch
            {
                "Fan mode" when s.AsusFanMode is >= 0 and <= 2 => "\u2713 " + Services.AsusAcpi.ModeName(s.AsusFanMode) + " · set by FusionDeck",
                "Temperature limit" or "Temperature threshold" => s.ThermalGuardEnabled ? $"\u2713 Guard on · {s.ThermalThreshold} °C" : "Guard off",
                _ => ""
            };
        }
        catch { return ""; }
    }

    /// <summary>The page's "Reset to defaults" buttons.</summary>
    public IEnumerable<ResetButton> Resets => _right.Children.OfType<ResetButton>();

    private void Paint()
    {
        string? name = GlassArt.NameFor(_raw, "");
        FontFamily font;
        try { font = (FontFamily)Application.Current.FindResource("IconFont"); } catch { font = new FontFamily("Segoe MDL2 Assets"); }
        _art.Source = GlassArt.Tile(name, null, _glyph, font);
        var (a, b) = GlassArt.ColorsOf(name);
        // same look as the section bands: the picture's colour across the card and a coloured edge
        _tint.Background = new LinearGradientBrush(
            new GradientStopCollection { new(Color.FromArgb(80, b.R, b.G, b.B), 0), new(Color.FromArgb(22, b.R, b.G, b.B), 0.55), new(Color.FromArgb(70, b.R, b.G, b.B), 1) },
            new Point(0, 0), new Point(1, 1));
        BorderBrush = new SolidColorBrush(Color.FromArgb(110, a.R, a.G, a.B));
    }

    /// <summary>Tools that only show information or run one-off actions: nothing there to reset.</summary>
    static readonly HashSet<string> NoReset=new(StringComparer.OrdinalIgnoreCase){
        "About FusionDeck","Quick fixes","Session reports","Game history","Battery history","CPU and RAM before and after","Game FPS",
        "System Restore","Top memory users","Hardware overview","CPU stress test","Live app traffic","Connection quality","Live connections",
        "Connection log","Uninstaller","Large files","Duplicate files","Optimize drives","Privacy eraser","File shredder","Password generator",
        "Registered email (recovery)","Component updates","Reset everything","Psiphon","Windows VPNs",
        "Memory usage","Live sensors","Stress test","Live traffic","Ping & jitter","Performance comparison","Activity log","Self-test","System report","Full report"};

    /// <summary>Page key for ResetService – adds a "Reset to defaults" button at the right of the band.</summary>
    public string Reset
    {
        get => _reset;
        set { _reset = value; _right.Children.Add(new ResetButton { Section = value, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = NoReset.Contains(_raw) ? Visibility.Collapsed : Visibility.Visible }); }
    }
    private string _reset = "";
}
