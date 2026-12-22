using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using PCOptimizer.Helpers;
using PCOptimizer.Services;
using Tone = PCOptimizer.Helpers.ListUi.Tone;

namespace PCOptimizer.Windows;

/// <summary>
/// The Smart Scan report as a centred popup to review: stat tiles, "Worth a look" first, then "Safe to ignore",
/// a compact grid of what is fine and the junk breakdown. Review files / Fix selected issues use the Home page's own
/// handlers (which still ask first); Export… saves what is shown.
/// </summary>
internal sealed class ScanReportWindow : Window
{
    internal record Item(string Title, string Detail, string Level, string Verdict, string Picture, string ToolName, Action? Open);

    readonly StackPanel content = new() { Margin = new Thickness(20, 4, 20, 12) };

    internal ScanReportWindow(Window? owner, string when, string score, IReadOnlyList<Item> items, IEnumerable<(string Name, long Bytes)> junk,
        bool canFix, Action reviewFiles, Action fix)
    {
        Title = "Scan report";
        if (owner is { IsVisible: true, WindowState: not WindowState.Minimized }) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        else { WindowStartupLocation = WindowStartupLocation.CenterScreen; ShowInTaskbar = true; }
        Width = Math.Min(760, SystemParameters.WorkArea.Width - 40);
        Height = Math.Min(640, SystemParameters.WorkArea.Height - 40);
        MinWidth = 520; MinHeight = 400;
        ResizeMode = ResizeMode.CanResize;
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 36, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        // the colours chosen in Appearance live on the main window
        if ((owner as MainWindow ?? Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault()) is { } main)
            foreach (var key in main.Resources.Keys)
                if (main.Resources[key] is Brush or CornerRadius or System.Windows.Media.FontFamily or Thickness) Resources[key] = main.Resources[key];
        SetResourceReference(BackgroundProperty, "BgBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(FontFamilyProperty, "AppFont");
        FontSize = 13;
        BorderThickness = new Thickness(1);
        SetResourceReference(BorderBrushProperty, "BorderBrush");
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };

        // ---- title bar
        var bar = new DockPanel { Height = 36 };
        bar.SetResourceReference(Panel.BackgroundProperty, "BgBrush");
        var close = new Button { Content = "\uE8BB", ToolTip = "Close (Esc)" };
        close.SetResourceReference(StyleProperty, "CaptionClose");
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        AutomationProperties.SetName(close, "Close");
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right); bar.Children.Add(close);
        var logo = ListUi.Glass("pulse", 20); logo.Margin = new Thickness(12, 0, 8, 0); bar.Children.Add(logo);
        var caption = new TextBlock { Text = "FusionDeck · Scan report", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        bar.Children.Add(caption);

        // ---- body
        var look = items.Where(i => i.Level is "important" or "look").ToList();
        var ignore = items.Where(i => i.Level == "ignore").ToList();
        var fine = items.Where(i => i.Level == "ok").ToList();
        var junkList = junk.Where(j => j.Bytes > 0).OrderByDescending(j => j.Bytes).ToList();
        long junkTotal = junkList.Sum(j => j.Bytes);

        var title = new TextBlock { Text = "Smart Scan report", FontSize = 22, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        content.Children.Add(title);
        content.Children.Add(Sub(when.Length > 0 ? when + " · it only looked – nothing was changed" : "It only looked – nothing was changed"));
        var tiles = new UniformGrid { Rows = 1, Margin = new Thickness(0, 12, 0, 4) };
        tiles.Children.Add(Tile("To review", look.Count.ToString(), look.Any(i => i.Level == "important") ? Tone.Bad : look.Count > 0 ? Tone.Warn : Tone.Good));
        tiles.Children.Add(Tile("Safe to ignore", ignore.Count.ToString(), Tone.Neutral));
        tiles.Children.Add(Tile("Fine", fine.Count.ToString(), Tone.Good));
        tiles.Children.Add(Tile("Junk found", Format.Bytes(junkTotal), Tone.Neutral));
        tiles.Children.Add(Tile("Health", score.Length > 0 && score != "…" ? score : "—", Tone.Accent));
        content.Children.Add(tiles);

        if (look.Count > 0)
        {
            content.Children.Add(Section("Worth a look"));
            foreach (var i in look) content.Children.Add(Row(i, i.Level == "important" ? Tone.Bad : Tone.Warn));
        }
        if (ignore.Count > 0)
        {
            content.Children.Add(Section("Safe to ignore"));
            foreach (var i in ignore) content.Children.Add(Row(i, Tone.Neutral));
        }
        if (fine.Count > 0)
        {
            content.Children.Add(Section("All fine"));
            var grid = new UniformGrid { Columns = 3 };
            foreach (var i in fine)
            {
                var cell = new DockPanel { Margin = new Thickness(0, 3, 12, 3), ToolTip = i.Detail.Length > 0 ? i.Detail : null };
                var tick = new TextBlock { Text = "\u2713", FontWeight = FontWeights.Bold, Width = 18, Foreground = new SolidColorBrush(ToneOf(Tone.Good)) };
                DockPanel.SetDock(tick, Dock.Left); cell.Children.Add(tick);
                var t = new TextBlock { Text = Clean(i.Title), TextTrimming = TextTrimming.CharacterEllipsis };
                t.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
                cell.Children.Add(t);
                grid.Children.Add(cell);
            }
            content.Children.Add(grid);
        }
        if (junkList.Count > 0)
        {
            content.Children.Add(Section("Junk files"));
            var table = new Grid { Tag = "ReportTable" };
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int r = 0;
            void Put(string a, string b, bool head)
            {
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var x = head ? ListUi.ColumnTitle(a) : new TextBlock { Text = a, TextTrimming = TextTrimming.CharacterEllipsis };
                var y = head ? ListUi.ColumnTitle(b) : new TextBlock { Text = b, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Right };
                if (!head) { x.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush"); y.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush"); }
                y.HorizontalAlignment = HorizontalAlignment.Right;
                x.Margin = y.Margin = new Thickness(0, 4, 0, 4);
                Grid.SetRow(x, r); Grid.SetRow(y, r); Grid.SetColumn(y, 1);
                table.Children.Add(x); table.Children.Add(y); r++;
            }
            Put("Item", "Size", true);
            foreach (var (name, bytes) in junkList.Take(10)) Put(name, Format.Bytes(bytes), false);
            if (junkList.Count > 10) Put($"{junkList.Count - 10} more", Format.Bytes(junkList.Skip(10).Sum(j => j.Bytes)), false);
            content.Children.Add(table);
        }
        if (items.Count == 0) content.Children.Add(Sub("Run Smart scan first – the report appears here."));

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content };

        // ---- footer
        var foot = new DockPanel { Margin = new Thickness(20, 10, 20, 14) };
        var closeButton = new Button { Content = "Close", MinWidth = 86, Margin = new Thickness(6, 0, 0, 0), IsCancel = true };
        closeButton.Click += (_, _) => Close();
        DockPanel.SetDock(closeButton, Dock.Right); foot.Children.Add(closeButton);
        var fixButton = new Button { Content = "Fix selected issues", Margin = new Thickness(6, 0, 0, 0), IsEnabled = canFix,
            ToolTip = canFix ? "Shows what will change and asks first" : "Nothing the Fix button handles was found" };
        PCOptimizer.Helpers.Icon.SetGlyph(fixButton, "\uE73E");
        fixButton.SetResourceReference(StyleProperty, "Primary");
        fixButton.Click += (_, _) => { Close(); fix(); };
        DockPanel.SetDock(fixButton, Dock.Right); foot.Children.Add(fixButton);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        var review = new Button { Content = "Review files", Margin = new Thickness(0, 0, 6, 0) };
        PCOptimizer.Helpers.Icon.SetGlyph(review, "\uE8B7");
        review.Click += (_, _) => { Close(); reviewFiles(); };
        left.Children.Add(review);
        var export = ReportExport.Button("Scan report", () => content); export.Margin = new Thickness(0);
        left.Children.Add(export);
        foot.Children.Add(left);
        var line = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = foot };
        line.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top); root.Children.Add(bar);
        DockPanel.SetDock(line, Dock.Bottom); root.Children.Add(line);
        root.Children.Add(scroll);
        Content = root;
    }

    static string Clean(string title)
    {
        int space = title.IndexOf(' ');
        return space > 0 && !char.IsLetterOrDigit(title[0]) ? title[(space + 1)..] : title;
    }

    static Color ToneOf(Tone tone)
    {
        string key = tone switch { Tone.Good => "GoodBrush", Tone.Warn => "WarnBrush", Tone.Bad => "BadBrush", Tone.Accent => "AccentLightBrush", _ => "SubTextBrush" };
        return Application.Current?.TryFindResource(key) is SolidColorBrush b ? b.Color : tone switch
        {
            Tone.Good => Color.FromRgb(0x4A, 0xDE, 0x80), Tone.Warn => Color.FromRgb(0xF5, 0xB0, 0x4A), Tone.Bad => Color.FromRgb(0xF8, 0x71, 0x71),
            Tone.Accent => Color.FromRgb(0x9D, 0xA9, 0xFF), _ => Color.FromRgb(0x9A, 0x9E, 0xB0)
        };
    }

    static TextBlock Sub(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        return t;
    }

    static TextBlock Section(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 8) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "AccentLightBrush");
        return t;
    }

    static Border Tile(string label, string value, Tone tone)
    {
        var s = new StackPanel();
        var v = new TextBlock { Text = value, FontSize = 22, FontWeight = FontWeights.Bold };
        if (tone == Tone.Neutral) v.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush"); else v.Foreground = new SolidColorBrush(ToneOf(tone));
        s.Children.Add(v);
        var l = new TextBlock { Text = label, FontSize = 12 };
        l.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        s.Children.Add(l);
        var b = new Border { Child = s, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 0), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        b.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return b;
    }

    static Border Row(Item item, Tone tone)
    {
        var row = new DockPanel();
        var pic = ListUi.Glass(item.Picture ?? "bulb", 40); pic.Margin = new Thickness(-2, 0, 12, 0);
        DockPanel.SetDock(pic, Dock.Left); row.Children.Add(pic);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var pill = ListUi.Pill(item.Verdict, tone, 11.5); pill.Margin = new Thickness(8, 0, 8, 0); right.Children.Add(pill);
        if (item.Open is { } open)
        {
            var go = new Button { Content = "Open " + item.ToolName, Margin = new Thickness(0) };
            go.Click += (_, _) => { Window.GetWindow(go)?.Close(); open(); };
            right.Children.Add(go);
        }
        DockPanel.SetDock(right, Dock.Right); row.Children.Add(right);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var t = new TextBlock { Text = Clean(item.Title), FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        text.Children.Add(t);
        if (item.Detail.Length > 0)
        {
            var d = new TextBlock { Text = item.Detail, FontSize = 12.5, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = item.Detail };
            d.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
            text.Children.Add(d);
        }
        row.Children.Add(text);
        var box = new Border { Child = row, Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) };
        box.SetResourceReference(Border.BackgroundProperty, "InputBrush");
        box.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return box;
    }
}
