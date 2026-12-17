using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCOptimizer.Controls;

/// <summary>Page title with an icon badge, used at the top of every page.</summary>
public class PageHeader : StackPanel
{
    private readonly TextBlock _glyph = new() { FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new() { FontSize = 28, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _subtitle = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };

    // one line under each page title, saying what the page is for (Fluent: title + short description, then content)
    private static readonly Dictionary<string, string> Descriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Dashboard"] = "Your PC at a glance – health, live usage and one-click Smart Scan.",
        ["Junk Cleaner"] = "Free up space by removing caches, temporary files and leftovers.",
        ["Startup Apps"] = "Choose which apps start with Windows, grouped by maker.",
        ["Privacy"] = "Turn off tracking, ads and data collection you don't want.",
        ["Disk & Tools"] = "Find large and duplicate files, uninstall apps and tidy the right-click menu.",
        ["System Info"] = "Hardware details, drivers and updates for this PC.",
        ["Performance"] = "Power plans, visual effects and tweaks that make the PC faster.",
        ["Fans & Thermals"] = "Temperatures, fan curves and speed limits to keep the PC cool.",
        ["ASUS"] = "Performance modes, GPU mode, screen and battery – like G-Helper.",
        ["Network"] = "Speed, DNS, Wi-Fi and network fixes.",
        ["Tor & VPN"] = "Hide your traffic with Tor, WireGuard or Psiphon.",
        ["App Firewall"] = "Decide which apps may use the internet, and see where they connect.",
        ["Vault"] = "Encrypted storage for private files.",
        ["Passwords"] = "Your passwords, encrypted on this PC.",
        ["Activity Log"] = "Everything PC Optimizer has changed, with times.",
        ["Self-test"] = "Checks that every part of PC Optimizer works on this PC.",
        ["Settings"] = "Skins, gadget, hotkeys, app lock and more.",
    };

    public PageHeader()
    {
        Orientation = Orientation.Horizontal;
        Margin = new Thickness(0, 0, 0, 20);
        _glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        var accent=Services.ThemeService.GetColor("AccentBrush");
        static double Linear(byte channel)
        {
            double value=channel/255.0;
            return value<=0.04045 ? value/12.92 : Math.Pow((value+0.055)/1.055,2.4);
        }
        double light=0.2126*Linear(accent.R)+0.7152*Linear(accent.G)+0.0722*Linear(accent.B);
        _glyph.Foreground=light>0.179 ? Brushes.Black : Brushes.White;
        var badge = new Border
        {
            Width = 44, Height = 44, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top,
            Child = _glyph,
            Background = new SolidColorBrush(accent),
        };
        badge.SetResourceReference(Border.CornerRadiusProperty, "ButtonRadius");
        Children.Add(badge);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(_title);
        text.Children.Add(_subtitle);
        Children.Add(text);
        _subtitle.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
    }

    public string Glyph { get => _glyph.Text; set => _glyph.Text = value; }
    public string Title
    {
        get => _title.Text;
        set
        {
            _title.Text = Services.SkinService.Case(value);
            _subtitle.Text = Descriptions.TryGetValue(value, out var d) ? d : "";
            _subtitle.Visibility = _subtitle.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>Page key for ResetService – adds a "Reset to defaults" button next to the title.</summary>
    public string Reset
    {
        get => _reset;
        set { _reset = value; Children.Add(new ResetButton { Section = value, Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }); }
    }
    private string _reset = "";
}
