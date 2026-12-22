using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>
/// The full report as a grid of spec cards (one glass picture, a title, a copy button and label / value rows per
/// part of the PC) instead of one long wall of text. Only the values the report really read are shown.
/// </summary>
public partial class SystemInfoView
{
    private int _columns;

    private void PaintIcons()
    {
        var font = Application.Current?.TryFindResource("IconFont") as FontFamily ?? new FontFamily("Segoe Fluent Icons");
        try { BatIcon.Source = GlassArt.Tile("battery", null, "", font); ChargeIcon.Source = GlassArt.Tile("plug", null, "", font); } catch { }
    }

    /// <summary>Glass picture for a report section.</summary>
    private static string GlassFor(string title) => title switch
    {
        "Processor" => "chip",
        "Graphics & displays" => "game",
        "Memory" => "gauge",
        "Storage" => "chart",
        "Battery" => "battery",
        "Windows" => "monitor",
        "Computer" => "home",
        "BIOS & motherboard" => "chip",
        "Network" => "wifi",
        "Audio" => "pulse",
        "Devices with problems" => "bolt",
        "Security" => "shield",
        "Software" => "spark",
        _ when title.StartsWith("Temperatures") => "therm",
        _ => "more",
    };

    /// <summary>Most-asked parts first; the saved and copied report keeps the service's own order.</summary>
    private static int Rank(string title) => title switch
    {
        "Processor" => 0, "Graphics & displays" => 1, "Memory" => 2, "Storage" => 3, "Battery" => 4, "Windows" => 5,
        "Computer" => 6, "BIOS & motherboard" => 7, "Security" => 8, "Devices with problems" => 9, _ => 20,
    };

    private void ReportScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ColumnsFor(e.NewSize.Width) != _columns) BuildCards();
    }

    private static int ColumnsFor(double width) => width >= 1150 ? 3 : width >= 720 ? 2 : 1;

    private void BuildCards()
    {
        _columns = ColumnsFor(ReportScroll.ActualWidth > 0 ? ReportScroll.ActualWidth : 1200);
        SpecGrid.Children.Clear();
        SpecGrid.ColumnDefinitions.Clear();
        var cols = new StackPanel[_columns];
        var height = new double[_columns];
        for (int i = 0; i < _columns; i++)
        {
            SpecGrid.ColumnDefinitions.Add(new ColumnDefinition());
            cols[i] = new StackPanel();
            Grid.SetColumn(cols[i], i);
            SpecGrid.Children.Add(cols[i]);
        }
        // simple masonry: each card goes into the shortest column (height estimated from its row count)
        foreach (var sec in _report.OrderBy(s => Rank(s.Title)))
        {
            int c = Array.IndexOf(height, height.Min());
            cols[c].Children.Add(SpecCard(sec));
            height[c] += 3 + sec.Items.Count;
        }
        ShowReportSummary();
    }

    private Border SpecCard(InfoSection sec)
    {
        var body = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var copy = new Button
        {
            Content = new TextBlock { Text = "\uE8C8", FontFamily = Application.Current?.TryFindResource("IconFont") as FontFamily, FontSize = 14 },
            Padding = new Thickness(8, 4, 8, 4), MinHeight = 0, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"Copy {sec.Title}",
        };
        System.Windows.Automation.AutomationProperties.SetName(copy, $"Copy {sec.Title}");
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(SystemInfoService.ToText(new List<InfoSection> { sec })); Status.Text = $"Copied {sec.Title}."; }
            catch (Exception ex) { Status.Text = "Couldn't copy: " + ex.Message; }
        };
        DockPanel.SetDock(copy, Dock.Right);
        head.Children.Add(copy);
        var img = ListUi.Glass(GlassFor(sec.Title), 46); img.Margin = new Thickness(-4, -4, 10, -4);
        head.Children.Add(img);
        var title = new TextBlock { Text = sec.Title, FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        head.Children.Add(title);
        body.Children.Add(head);

        bool first = true;
        foreach (var item in sec.Items)
        {
            if (!first) body.Children.Add(RowArt.Divider());
            first = false;
            body.Children.Add(SpecRow(item));
        }
        if (sec.Items.Count == 0)
        {
            var none = new TextBlock { Text = "Nothing reported.", Margin = new Thickness(0, 6, 0, 0) };
            none.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
            body.Children.Add(none);
        }
        var card = ListUi.Card(body, new Thickness(18, 16, 18, 12));
        card.Margin = new Thickness(0, 0, 16, 16);
        return card;
    }

    /// <summary>Label on the left, value on the right; the value stays selectable so it can be copied.</summary>
    private static Grid SpecRow(InfoItem item)
    {
        var g = new Grid { Margin = new Thickness(0, 6, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 90 });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        var l = new TextBlock { Text = item.Key, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        l.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        var v = new TextBox
        {
            Text = item.Value, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
            Padding = new Thickness(0), MinHeight = 0, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right,
            FontWeight = FontWeights.SemiBold, VerticalContentAlignment = VerticalAlignment.Top,
        };
        v.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        System.Windows.Automation.AutomationProperties.SetName(v, item.Key);
        Grid.SetColumn(v, 1);
        g.Children.Add(l); g.Children.Add(v);
        return g;
    }

    private void ShowReportSummary()
    {
        ReportSummary.Children.Clear();
        if (_report.Count == 0) return;
        void Add(string text, ListUi.Tone tone) { var p = ListUi.Pill(text, tone); p.Margin = new Thickness(0, 0, 8, 6); ReportSummary.Children.Add(p); }
        Add($"{_report.Count} parts", ListUi.Tone.Accent);
        Add($"{_report.Sum(x => x.Items.Count)} details", ListUi.Tone.Neutral);
        var bad = _report.FirstOrDefault(x => x.Title == "Devices with problems");
        if (bad != null)
        {
            int n = bad.Items.Count(i => i.Key != "All devices");
            Add(n == 0 ? "No device problems" : $"{n} device problem(s)", n == 0 ? ListUi.Tone.Good : ListUi.Tone.Bad);
        }
        Add("Contains serial numbers and addresses", ListUi.Tone.Warn);
    }
}
