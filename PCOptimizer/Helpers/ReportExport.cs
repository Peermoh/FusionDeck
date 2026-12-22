using System.Collections;
using System.Net;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;

namespace PCOptimizer.Helpers;

/// <summary>
/// Saves what a report shows on screen as a text file, a web page or a CSV table.
/// It reads the page's own labels in order (one table row = one line), so every report can be exported
/// without each page writing its own exporter. Buttons, switches and charts are left out; only the readings are saved.
/// Nothing leaves the PC: the file is written where the user chooses.
/// </summary>
internal static class ReportExport
{
    sealed record Line(string[] Cells, bool Heading);

    /// <summary>A ready "Export…" button that exports <paramref name="root"/> when clicked.</summary>
    internal static Button Button(string title, Func<FrameworkElement?> root, string text = "Export…")
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), ToolTip = "Save this report as a text file, a web page or a CSV table" };
        Icon.SetGlyph(b, "\uEDE1");
        System.Windows.Automation.AutomationProperties.SetName(b, "Export " + title);
        b.Click += (_, _) => Export(Window.GetWindow(b), title, root());
        return b;
    }

    internal static void Export(Window? owner, string title, FrameworkElement? root)
    {
        var lines = new List<Line>();
        if (root != null) Walk(root, lines, 0);
        lines = lines.Where(l => l.Cells.Any(c => c.Length > 0)).ToList();
        if (lines.Count == 0) { SkinDialog.Show(owner, "There is nothing to export yet. Run or refresh the report first.", "Export"); return; }

        var safe = string.Concat(title.Split(System.IO.Path.GetInvalidFileNameChars())).Replace(' ', '-');
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export " + title,
            FileName = $"FusionDeck-{safe}-{DateTime.Now:yyyyMMdd-HHmm}",
            Filter = "Web page (*.html)|*.html|Text report (*.txt)|*.txt|CSV table (*.csv)|*.csv",
        };
        if (dlg.ShowDialog(owner) != true) return;
        try
        {
            var ext = System.IO.Path.GetExtension(dlg.FileName).ToLowerInvariant();
            var content = ext switch { ".csv" => Csv(lines), ".txt" => Text(title, lines), _ => Html(title, lines) };
            System.IO.File.WriteAllText(dlg.FileName, content, new UTF8Encoding(ext == ".csv"));
            SkinDialog.Show(owner, "Saved to " + dlg.FileName, "Export");
        }
        catch (Exception ex) { SkinDialog.Show(owner, "Could not save the file. " + ex.Message, "Export"); }
    }

    // ---- reading the page -----------------------------------------------------------------------------------

    static void Walk(object node, List<Line> lines, int depth)
    {
        if (node is string str) { if (str.Trim().Length > 0) lines.Add(new([str.Trim()], false)); return; }
        if (depth > 60 || node is not DependencyObject d) return;
        if (d is UIElement { Visibility: not Visibility.Visible }) return;
        switch (d)
        {
            case ButtonBase and not ToggleButton: return;        // actions, not readings
            case ToggleButton t when t is not RadioButton:       // a switch: keep its label and state
                var label = Words(t.Content);
                if (label.Length > 0) lines.Add(new([label, t.IsChecked == true ? "On" : "Off"], false));
                return;
            case RadioButton: return;
            case TextBox tb: if (tb.Text.Length > 0 && tb.IsReadOnly) lines.Add(new([tb.Text], false)); return;
            case TextBlock tx:
                var s = Words(tx);
                if (s.Length > 0) lines.Add(new([s], tx.FontSize >= 16 || tx.Style == Application.Current?.TryFindResource("H2")));
                return;
            case ComboBox cb: if (cb.SelectedItem != null) lines.Add(new([Words(cb.SelectedItem)], false)); return;
            case ItemsControl ic when ic.ItemsSource != null || ic.Items.Count > 0:
                Items(ic, lines);
                return;
            case Grid g when g.ColumnDefinitions.Count > 1:
                foreach (var row in g.Children.OfType<UIElement>().Where(c => c.Visibility == Visibility.Visible)
                             .GroupBy(Grid.GetRow).OrderBy(x => x.Key))
                {
                    var cells = row.OrderBy(Grid.GetColumn).Select(c => { var sub = new List<Line>(); Walk(c, sub, depth + 1); return string.Join(" ", sub.SelectMany(l => l.Cells)); })
                                   .Where(c => c.Length > 0).ToArray();
                    if (cells.Length > 0) lines.Add(new(cells, false));
                }
                return;
        }
        foreach (var child in LogicalTreeHelper.GetChildren(d)) Walk(child, lines, depth + 1);
    }

    /// <summary>List rows: data objects give their simple properties as columns; built rows are read like the page.</summary>
    static void Items(ItemsControl ic, List<Line> lines)
    {
        bool header = false;
        foreach (var item in ic.Items)
        {
            if (item is DependencyObject ui) { Walk(ui, lines, 1); continue; }
            if (item is string or ValueType) { lines.Add(new([item.ToString() ?? ""], false)); continue; }
            var props = item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0 && Simple(p.PropertyType)).ToArray();
            if (props.Length == 0) { lines.Add(new([item.ToString() ?? ""], false)); continue; }
            if (!header) { lines.Add(new(props.Select(p => p.Name).ToArray(), true)); header = true; }
            lines.Add(new(props.Select(p => { try { return Words(p.GetValue(item)); } catch { return ""; } }).ToArray(), false));
        }
    }

    static bool Simple(Type t)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(DateTime) || t == typeof(TimeSpan);
    }

    static string Words(object? o) => o switch
    {
        null => "",
        TextBlock t => (t.Inlines.Count > 0 ? new TextRange(t.ContentStart, t.ContentEnd).Text : t.Text).Trim(),
        string s => s.Trim(),
        ContentControl c => Words(c.Content),
        DependencyObject d => string.Join(" ", LogicalTreeHelper.GetChildren(d).Cast<object>().Select(Words).Where(x => x.Length > 0)),
        _ => o.ToString()?.Trim() ?? "",
    };

    // ---- writing ----------------------------------------------------------------------------------------------

    static string Stamp(string title) => $"{title} – FusionDeck report, {DateTime.Now:dd MMM yyyy HH:mm}";

    static string Text(string title, List<Line> lines)
    {
        var sb = new StringBuilder().AppendLine(Stamp(title)).AppendLine();
        foreach (var l in lines)
        {
            if (l.Heading) sb.AppendLine().AppendLine(string.Join("  ", l.Cells).ToUpperInvariant());
            else sb.AppendLine(string.Join("   |   ", l.Cells));
        }
        return sb.ToString();
    }

    static string Csv(List<Line> lines)
    {
        static string Q(string s) => s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        // a leading = + - @ would be run as a formula by spreadsheet apps
        static string Safe(string s) => s.Length > 0 && "=+-@".Contains(s[0]) && !double.TryParse(s.Split(' ')[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out _) ? "'" + s : s;
        return string.Join("\r\n", lines.Select(l => string.Join(",", l.Cells.Select(c => Q(Safe(c))))));
    }

    static string Html(string title, List<Line> lines)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>").Append(E(title)).Append("</title><style>")
          .Append("body{font:14px Segoe UI,Arial,sans-serif;margin:32px;color:#1d2033;background:#f6f7fb}h1{font-size:22px}h2{font-size:16px;margin:22px 0 6px;color:#4b3fc4}")
          .Append("table{border-collapse:collapse;width:100%;background:#fff;border-radius:8px}td{padding:6px 10px;border-bottom:1px solid #e4e6f0;vertical-align:top}")
          .Append("p.s{color:#6b6e85}</style></head><body><h1>").Append(E(title)).Append("</h1><p class=\"s\">").Append(E(Stamp(title))).Append("</p>");
        bool open = false;
        foreach (var l in lines)
        {
            if (l.Heading && l.Cells.Length == 1)
            {
                if (open) { sb.Append("</table>"); open = false; }
                sb.Append("<h2>").Append(E(l.Cells[0])).Append("</h2>");
                continue;
            }
            if (!open) { sb.Append("<table>"); open = true; }
            sb.Append("<tr>");
            foreach (var c in l.Cells) sb.Append(l.Heading ? "<td><b>" : "<td>").Append(E(c)).Append(l.Heading ? "</b></td>" : "</td>");
            sb.Append("</tr>");
        }
        if (open) sb.Append("</table>");
        return sb.Append("</body></html>").ToString();
    }
}
