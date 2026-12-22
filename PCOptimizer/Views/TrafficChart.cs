using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>
/// Download / upload speed over a chosen time range, with a speed scale on the left, clock times underneath,
/// gaps where nothing was recorded, and a hover readout. Clicking pins the readout and raises <see cref="Picked"/>.
/// </summary>
public sealed class TrafficChart : FrameworkElement
{
    IReadOnlyList<TrafficHistory.Point> points = [];
    DateTime from, to;
    TimeSpan gap = TimeSpan.FromSeconds(6);
    double scale = 1;
    int hover = -1, pinned = -1;
    const double Left = 74, Bottom = 24, TopPad = 30, RightPad = 10;

    /// <summary>Raised with the time of the clicked point.</summary>
    internal event Action<DateTime>? Picked;

    public TrafficChart()
    {
        Cursor = Cursors.Cross;
        Focusable = false;
        MinHeight = 140;
        System.Windows.Automation.AutomationProperties.SetName(this, "Traffic chart");
    }

    /// <param name="maxGap">Two points further apart than this are not joined (missing samples).</param>
    internal void Show(IReadOnlyList<TrafficHistory.Point> data, DateTime rangeFrom, DateTime rangeTo, TimeSpan maxGap)
    {
        points = data; from = rangeFrom; to = rangeTo; gap = maxGap;
        hover = pinned = -1;
        scale = NiceMax(data.SelectMany(p => new[] { p.Down, p.Up }).OfType<double>());
        InvalidateVisual();
    }

    static double NiceMax(IEnumerable<double> values)
    {
        var v = values.Where(x => x > 0).Order().ToArray();
        if (v.Length == 0) return 1;
        double max = v[^1], p95 = v[(int)Math.Floor((v.Length - 1) * 0.95)];
        // one huge spike would flatten everything else; scale to the typical peak and let the spike touch the top
        double top = max > 8 * p95 && p95 > 0 ? p95 * 1.25 : max;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(top)));
        foreach (var m in new[] { 1, 2, 2.5, 5, 10 }) if (m * mag >= top) return m * mag;
        return 10 * mag;
    }

    double X(DateTime t, double w) => Left + w * Math.Clamp((t - from).TotalSeconds / Math.Max(1, (to - from).TotalSeconds), 0, 1);
    double Y(double v, double h) => TopPad + h * (1 - Math.Clamp(v / scale, 0, 1));

    Brush Res(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    FormattedText Text(string s, double size, Brush brush, bool bold = false) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    static TimeSpan Step(TimeSpan span)
    {
        TimeSpan[] steps = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(15),
            TimeSpan.FromMinutes(30), TimeSpan.FromHours(1), TimeSpan.FromHours(2), TimeSpan.FromHours(3), TimeSpan.FromHours(6), TimeSpan.FromHours(12), TimeSpan.FromDays(1)];
        foreach (var s in steps) if (span.TotalMinutes / s.TotalMinutes <= 7) return s;
        return TimeSpan.FromDays(1);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // hit-testable
        double w = ActualWidth - Left - RightPad, h = ActualHeight - TopPad - Bottom;
        if (w <= 10 || h <= 10 || to <= from) return;
        var sub = Res("SubTextBrush", Brushes.Gray);
        var text = Res("TextBrush", Brushes.White);
        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(55, 126, 148, 173)), 1);
        // speed scale
        for (int i = 0; i <= 4; i++)
        {
            double y = TopPad + h * i / 4;
            dc.DrawLine(gridPen, new Point(Left, y), new Point(Left + w, y));
            var label = Text(TrafficHistory.Speed(scale * (4 - i) / 4), 11, sub);
            dc.DrawText(label, new Point(Left - 8 - label.Width, y - label.Height / 2));
        }
        // clock times
        var span = to - from;
        var step = Step(span);
        var first = new DateTime(from.Ticks - from.Ticks % step.Ticks + (from.Ticks % step.Ticks == 0 ? 0 : step.Ticks), from.Kind);
        if (step >= TimeSpan.FromDays(1)) first = from.Date.AddDays(from.TimeOfDay > TimeSpan.Zero ? 1 : 0);
        string fmt = step >= TimeSpan.FromDays(1) ? "ddd d MMM" : span > TimeSpan.FromHours(24) ? "ddd HH:mm" : "HH:mm";
        for (var t = first; t <= to; t += step)
        {
            double x = X(t, w);
            dc.DrawLine(gridPen, new Point(x, TopPad + h), new Point(x, TopPad + h + 4));
            var label = Text(t.ToString(fmt, CultureInfo.CurrentCulture), 11, sub);
            double lx = Math.Clamp(x - label.Width / 2, Left, Math.Max(Left, Left + w - label.Width));
            dc.DrawText(label, new Point(lx, TopPad + h + 6));
        }
        if (points.Count == 0)
        {
            var none = Text("Nothing recorded in this time range", 13, sub);
            dc.DrawText(none, new Point(Left + (w - none.Width) / 2, TopPad + (h - none.Height) / 2));
            return;
        }
        var accent = Res("AccentLightBrush", Brushes.SkyBlue);
        var warn = Res("WarnBrush", Brushes.Orange);
        Plot(dc, p => p.Down, accent, w, h, fill: true);
        Plot(dc, p => p.Up, warn, w, h, fill: false);
        // readout for the hovered (or pinned) point
        int idx = hover >= 0 ? hover : pinned;
        if (idx >= 0 && idx < points.Count && points[idx].Down is not null)
        {
            var p = points[idx];
            double x = X(p.At, w);
            dc.DrawLine(new Pen(sub, 1) { DashStyle = DashStyles.Dash }, new Point(x, TopPad), new Point(x, TopPad + h));
            dc.DrawEllipse(accent, null, new Point(x, Y(p.Down ?? 0, h)), 4, 4);
            dc.DrawEllipse(warn, null, new Point(x, Y(p.Up ?? 0, h)), 4, 4);
            string when = p.At.ToString(span > TimeSpan.FromHours(24) ? "ddd HH:mm" : span > TimeSpan.FromHours(1) ? "HH:mm" : "HH:mm:ss", CultureInfo.CurrentCulture);
            var readout = Text($"{when}   ↓ {TrafficHistory.Speed(p.Down ?? 0)}   ↑ {TrafficHistory.Speed(p.Up ?? 0)}" + (idx == pinned && hover < 0 ? "   (pinned)" : ""), 12, text, bold: true);
            double bx = Math.Clamp(x - readout.Width / 2 - 8, Left, Math.Max(Left, Left + w - readout.Width - 16));
            var box = new Rect(bx, 2, readout.Width + 16, readout.Height + 6);
            dc.DrawRoundedRectangle(Res("PopupBrush", Res("CardBrush", Brushes.Black)), new Pen(Res("BorderBrush", Brushes.Gray), 1), box, 7, 7);
            dc.DrawText(readout, new Point(bx + 8, 5));
        }
    }

    void Plot(DrawingContext dc, Func<TrafficHistory.Point, double?> value, Brush brush, double w, double h, bool fill)
    {
        var pen = new Pen(brush, 2) { LineJoin = PenLineJoin.Round };
        var run = new List<Point>();
        DateTime? prevAt = null;
        void Flush()
        {
            if (run.Count == 0) return;
            if (run.Count == 1) dc.DrawEllipse(brush, null, run[0], 2.5, 2.5);
            else
            {
                var line = new StreamGeometry();
                using (var g = line.Open()) { g.BeginFigure(run[0], false, false); g.PolyLineTo(run.Skip(1).ToList(), true, true); }
                line.Freeze();
                if (fill && brush is SolidColorBrush sb)
                {
                    var area = new StreamGeometry();
                    using (var g = area.Open())
                    {
                        g.BeginFigure(new Point(run[0].X, TopPad + h), true, true);
                        g.PolyLineTo(run.Append(new Point(run[^1].X, TopPad + h)).ToList(), false, false);
                    }
                    area.Freeze();
                    dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(40, sb.Color.R, sb.Color.G, sb.Color.B)), null, area);
                }
                dc.DrawGeometry(null, pen, line);
            }
            run.Clear();
        }
        foreach (var p in points)
        {
            if (value(p) is not double v) { Flush(); prevAt = null; continue; }
            if (prevAt is { } pa && p.At - pa > gap) Flush();
            run.Add(new Point(X(p.At, w), Y(v, h)));
            prevAt = p.At;
        }
        Flush();
    }

    int Nearest(Point pos)
    {
        double w = ActualWidth - Left - RightPad;
        if (points.Count == 0 || w <= 10) return -1;
        int best = -1; double dist = double.MaxValue;
        for (int i = 0; i < points.Count; i++)
        {
            if (points[i].Down is null) continue;
            double d = Math.Abs(X(points[i].At, w) - pos.X);
            if (d < dist) { dist = d; best = i; }
        }
        return dist <= 40 ? best : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int i = Nearest(e.GetPosition(this));
        if (i != hover) { hover = i; InvalidateVisual(); }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (hover != -1) { hover = -1; InvalidateVisual(); }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        int i = Nearest(e.GetPosition(this));
        if (i < 0) return;
        pinned = i; hover = -1; InvalidateVisual();
        Picked?.Invoke(points[i].At);
    }
}
