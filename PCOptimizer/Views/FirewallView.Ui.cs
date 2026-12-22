using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>First letter of a name, for the round letter badges in list rows (apps, connections, log entries, files).</summary>
public sealed class InitialConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => RowArt.Initial(value as string);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>The badge colour for a name (the same name always gets the same colour).</summary>
public sealed class InitialBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => RowArt.Badge(value as string);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>File name / folder of a path (shredder list rows). Parameter "dir" gives the folder.</summary>
public sealed class PathPartConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var s = value as string ?? "";
        if (s.StartsWith("⚠")) return parameter as string == "dir" ? "" : s;
        try { return parameter as string == "dir" ? System.IO.Path.GetDirectoryName(s) ?? "" : System.IO.Path.GetFileName(s); }
        catch { return s; }
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Letter badges and small shared row helpers for the firewall, privacy and system info pages.</summary>
internal static class RowArt
{
    static readonly Dictionary<string, Brush> Cache = new();
    static readonly string[] Names = ["gauge", "fan", "rocket", "shield", "game", "wifi", "chart", "battery", "bulb", "monitor"];

    internal static string Initial(string? name)
    {
        var n = (name ?? "").Trim();
        foreach (var ch in n) if (char.IsLetterOrDigit(ch)) return char.ToUpperInvariant(ch).ToString();
        return "?";
    }

    internal static Brush Badge(string? name)
    {
        name ??= "";
        lock (Cache)
        {
            if (Cache.TryGetValue(name, out var b)) return b;
            int h = 0; foreach (var ch in name) h = unchecked(h * 31 + ch);
            var (a, c) = GlassArt.ColorsOf(Names[Math.Abs(h % Names.Length)]);
            var brush = new LinearGradientBrush(a, c, 45); brush.Freeze();
            if (Cache.Count > 2000) Cache.Clear();
            Cache[name] = brush;
            return brush;
        }
    }

    /// <summary>"3 min ago" style text for a past time.</summary>
    internal static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalSeconds < 60) return "just now";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalHours < 24 && t.Date == DateTime.Today) return $"{(int)d.TotalHours} h ago";
        if (t.Date == DateTime.Today.AddDays(-1)) return "yesterday";
        return t.ToString("d MMM", CultureInfo.CurrentCulture);
    }

    /// <summary>Small bold heading with a glass picture, as used at the top of the side and spec cards.</summary>
    internal static DockPanel CardTitle(string glass, string text, double icon = 30)
    {
        var d = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
        var img = ListUi.Glass(glass, icon); img.Margin = new Thickness(-3, -3, 8, -3);
        d.Children.Add(img);
        var t = new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        d.Children.Add(t);
        return d;
    }

    /// <summary>A thin divider line between rows of a card.</summary>
    internal static Border Divider()
    {
        var b = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 0), Opacity = 0.7 };
        b.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
        return b;
    }
}

/// <summary>One app row of the firewall list (the app itself plus what the log says about it).</summary>
public sealed class FwAppRow
{
    public required NetApp App { get; init; }
    public string Name => App.Name;
    public string Initial => RowArt.Initial(App.Name);
    public Brush Badge => RowArt.Badge(App.Name);
    public required string Detail { get; init; }
    public required string Where { get; init; }
    public required string When { get; init; }
    public string StateText => !App.Allowed ? (App.TemporaryBlock ? "Blocked until restart" : "Blocked") : "Allowed";
    /// <summary>Good / Bad / Warn – colours the status pill.</summary>
    public string Tone => !App.Allowed ? (App.TemporaryBlock ? "Warn" : "Bad") : "Good";
    public string SwitchName => $"Allow {App.Name} to use the internet";
}

public partial class FirewallView
{
    private string _appQuery = "";

    private void AppSearch_Changed(object sender, TextChangedEventArgs e) { _appQuery = AppSearch.Text.Trim(); Reload(); }
    private void AppFilter_Changed(object sender, RoutedEventArgs e) => Reload();

    /// <summary>Rows for the apps list: search box and All / Allowed / Blocked applied; last connection taken from the log.</summary>
    private List<FwAppRow> AppRows(List<NetApp> apps)
    {
        var last = new Dictionary<string, ConnectionEvent>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in ConnectionLog.Entries) // newest first
            if (e.Path.Length > 0 && !last.ContainsKey(e.Path)) last[e.Path] = e;
        IEnumerable<NetApp> q = apps;
        if (FAllowed?.IsChecked == true) q = q.Where(a => a.Allowed);
        else if (FBlocked?.IsChecked == true) q = q.Where(a => !a.Allowed);
        if (_appQuery.Length > 0) q = q.Where(a => (a.Name + " " + a.Path + " " + a.Signer).Contains(_appQuery, StringComparison.OrdinalIgnoreCase));
        return q.Select(a =>
        {
            last.TryGetValue(a.Path, out var e);
            var countries = a.Countries.Concat(a.SeenCountries).Where(c => c.Length > 0 && c != "LAN").Distinct().ToList();
            string where = e is { Country.Length: > 0 } ? e.Country
                : countries.Count > 0 ? string.Join(", ", countries.Take(3).Select(c => GeoIp.Name(c) is { Length: > 0 } n ? n : c)) + (countries.Count > 3 ? $" +{countries.Count - 3}" : "")
                : e != null ? "Connected" : "No connection logged";
            string detail = (a.Signer.Length > 0 ? "Signed by " + a.Signer : SafeFolder(a.Path))
                + (a.FirstSeen.Date == DateTime.Today ? " · new today" : "");
            return new FwAppRow { App = a, Detail = detail, Where = where, When = e != null ? RowArt.Ago(e.Time) : (a.LastDestination.Length > 0 ? a.LastDestination : "") };
        }).ToList();
    }

    private static string SafeFolder(string path)
    {
        try { return System.IO.Path.GetDirectoryName(path) ?? path; } catch { return path; }
    }

    // ---------- summary strip ----------

    private void Summary(params (string text, ListUi.Tone tone)[] pills)
    {
        if (FwSummary == null) return;
        FwSummary.Children.Clear();
        foreach (var (text, tone) in pills)
        {
            var p = ListUi.Pill(text, tone); p.Margin = new Thickness(0, 0, 8, 6);
            FwSummary.Children.Add(p);
        }
    }

    // ---------- side cards ----------

    /// <summary>Countries of today's logged connections, as shares of all of today's connections with a known country.</summary>
    private void ShowCountries()
    {
        if (CountryRows == null) return;
        CountryRows.Children.Clear();
        var today = ConnectionLog.Entries.Where(e => e.Time.Date == DateTime.Today && e.Country.Length > 0).ToList();
        if (today.Count == 0)
        {
            var t = new TextBlock
            {
                Text = GeoIp.Downloaded ? "No connections with a known country logged today." : "Download the country database (Live connections or Connection log) to see countries here.",
                TextWrapping = TextWrapping.Wrap, FontSize = 12.5,
            };
            t.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
            CountryRows.Children.Add(t);
            return;
        }
        foreach (var g in today.GroupBy(e => e.Country).OrderByDescending(g => g.Count()).Take(6))
            CountryRows.Children.Add(ListUi.InfoRow(g.Key, $"{100.0 * g.Count() / today.Count:0} %", ListUi.Tone.Accent));
        var foot = new TextBlock { Text = $"From {today.Count} logged connection(s) today.", FontSize = 11.5, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        foot.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
        CountryRows.Children.Add(foot);
    }

    private void ShowDetails(string title, string glass, params (string label, string value)[] rows)
    {
        if (DetailRows == null) return;
        DetailRows.Children.Clear();
        DetailRows.Children.Add(RowArt.CardTitle(glass, title));
        foreach (var (label, value) in rows)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            DetailRows.Children.Add(ListUi.InfoRow(label, value));
            DetailRows.Children.Add(RowArt.Divider());
        }
        if (DetailRows.Children.Count > 1) DetailRows.Children.RemoveAt(DetailRows.Children.Count - 1);
        DetailCard.Visibility = Visibility.Visible;
    }

    private void HideDetails() { if (DetailCard != null) DetailCard.Visibility = Visibility.Collapsed; }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is not FwAppRow r) { HideDetails(); return; }
        var a = r.App;
        var countries = a.CountriesText.Replace("Connects to: ", "");
        ShowDetails(a.Name, a.IsWindows ? "shield" : "globe",
            ("Internet", r.StateText),
            ("Kind", a.IsWindows ? "Part of Windows" : "Other app"),
            ("Signed by", a.Signer),
            ("First seen", a.FirstSeen.ToString("g", CultureInfo.CurrentCulture)),
            ("Decision", a.Decided ? "Chosen by you" : "Learned automatically"),
            ("Last connection", r.When.Length > 0 ? r.Where + " · " + r.When : ""),
            ("Countries", countries),
            ("Program", a.Path));
    }

    private void LiveList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LiveList.SelectedItem is not LiveConn c) { HideDetails(); return; }
        ShowDetails(c.App, "globe",
            ("Protocol", c.Proto + (c.Service.Length > 0 ? " · " + c.Service : "")),
            ("To", c.Destination),
            ("Country", c.Country),
            ("From", c.Source),
            ("State", c.State),
            ("Process ID", c.Pid.ToString(CultureInfo.InvariantCulture)),
            ("Program", c.Path));
    }

    private void LogList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LogList.SelectedItem is not ConnectionEvent c) { HideDetails(); return; }
        ShowDetails(c.App, "chart",
            ("Time", c.TimeText),
            ("Event", c.Event),
            ("From", c.Source),
            ("To", c.Destination),
            ("Country", c.Country),
            ("Program", c.Path));
    }

    /// <summary>The side column only fits next to the list on a wide window.</summary>
    private void Body_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool wide = e.NewSize.Width >= 980;
        SidePanel.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        SideCol.Width = wide ? new GridLength(290) : new GridLength(0);
    }
}
