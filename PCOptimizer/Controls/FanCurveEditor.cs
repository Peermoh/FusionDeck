using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PCOptimizer.Services;

namespace PCOptimizer.Controls;

/// <summary>
/// Fan-curve graph: temperature across (20–105 °C), fan speed up (0–100 %), CPU and GPU curves.
/// Drag a point to change it. The same safety rules as <see cref="FanCurve.MakeSafe"/> are enforced live:
/// temperatures stay in order, speeds never drop as it gets hotter (dragging pushes neighbours along),
/// and nothing can go below the red "safety minimum" area.
/// </summary>
public class FanCurveEditor : Border
{
    private const double TMin = 20, TMax = 105, PadL = 40, PadR = 12, PadT = 10, PadB = 26;
    private static readonly Brush CpuBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)));
    private static readonly Brush GpuBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF4, 0x72, 0xB6)));
    // grid + labels follow the theme (light or dark)
    private static readonly Color TextC = Services.ThemeService.GetColor("TextBrush");
    private static readonly Brush GridBrush = Freeze(new SolidColorBrush(Color.FromArgb(40, TextC.R, TextC.G, TextC.B)));
    private static readonly Brush AxisText = Services.ThemeService.Get("SubTextBrush");
    private static readonly Brush LabelText = Services.ThemeService.Get("TextBrush");
    private static readonly Brush FloorBrush = Freeze(new SolidColorBrush(Color.FromArgb(45, 0xEF, 0x44, 0x44)));
    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    private readonly Canvas _c = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private int[] _cpu = FanCurve.Default(false), _gpu = FanCurve.Default(true);
    private bool _editGpu;
    private int _drag = -1;

    public FanCurveEditor()
    {
        Child = _c;
        Background = Services.ThemeService.Get("PanelBrush");
        BorderBrush = Services.ThemeService.Get("BorderBrush");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        MinHeight = 120;
        _c.SizeChanged += (_, _) => Redraw();
        _c.MouseLeftButtonDown += OnDown;
        _c.MouseMove += OnMove;
        _c.MouseLeftButtonUp += (_, _) => EndDrag();
        _c.LostMouseCapture += (_, _) => EndDrag();
    }

    /// <summary>Read-only: draws only (used on the Performance page).</summary>
    public bool IsReadOnly { get; set; }
    /// <summary>Current CPU temperature: drawn as a dashed line.</summary>
    public double? LiveTemp { get => _live; set { _live = value; Redraw(); } }
    private double? _live;

    public int[] Cpu { get => (int[])_cpu.Clone(); set { _cpu = Normalise(value, false); Redraw(); } }
    public int[] Gpu { get => (int[])_gpu.Clone(); set { _gpu = Normalise(value, true); Redraw(); } }
    public bool EditGpu { get => _editGpu; set { _editGpu = value; Redraw(); EditingChanged?.Invoke(); } }
    public bool ShowGpu { get; set; } = true;

    /// <summary>A point was moved (raised once when the drag ends).</summary>
    public event Action? Changed;
    public event Action? EditingChanged;

    private static int[] Normalise(int[]? c, bool gpu) => c is { Length: 16 } ? (int[])c.Clone() : FanCurve.Default(gpu);

    // ---------- coordinates ----------
    private double W => Math.Max(10, _c.ActualWidth - PadL - PadR);
    private double H => Math.Max(10, _c.ActualHeight - PadT - PadB);
    private double X(double t) => PadL + (t - TMin) / (TMax - TMin) * W;
    private double Y(double s) => PadT + H - s / 100.0 * H;
    private double T(double x) => TMin + (x - PadL) / W * (TMax - TMin);
    private double S(double y) => (PadT + H - y) / H * 100.0;

    // ---------- drawing ----------
    private void Redraw()
    {
        _c.Children.Clear();
        if (_c.ActualWidth < 40) return;

        // safety-minimum area (the floors MakeSafe enforces)
        var floor = new Polygon { Fill = FloorBrush, ToolTip = "Safety minimum – the curve can't go into the red area" };
        floor.Points.Add(new Point(X(TMin), Y(0)));
        foreach (var (t0, t1, s) in new[] { (70.0, 80.0, 40.0), (80.0, 90.0, 60.0), (90.0, TMax, 100.0) })
        {
            floor.Points.Add(new Point(X(t0), Y(0))); floor.Points.Add(new Point(X(t0), Y(s)));
            floor.Points.Add(new Point(X(t1), Y(s))); floor.Points.Add(new Point(X(t1), Y(0)));
        }
        _c.Children.Add(floor);

        for (int t = 20; t <= 100; t += 10)
        {
            _c.Children.Add(new Line { X1 = X(t), X2 = X(t), Y1 = PadT, Y2 = PadT + H, Stroke = GridBrush });
            Label($"{t}°", X(t) - 9, PadT + H + 5);
        }
        for (int s = 0; s <= 100; s += 25)
        {
            _c.Children.Add(new Line { X1 = PadL, X2 = PadL + W, Y1 = Y(s), Y2 = Y(s), Stroke = GridBrush });
            Label($"{s}%", 4, Y(s) - 8);
        }

        if (_live is { } lt && lt >= TMin && lt <= TMax)
        {
            _c.Children.Add(new Line { X1 = X(lt), X2 = X(lt), Y1 = PadT, Y2 = PadT + H, Stroke = Brushes.Orange, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 } });
            Label($"now {lt:0}°", X(lt) + 4, PadT + 2, Brushes.Orange);
        }

        // the fan being edited is drawn last (on top), the other one faded
        if (IsReadOnly) { Curve(_cpu, CpuBrush, true); if (ShowGpu) Curve(_gpu, GpuBrush, true); }
        else if (_editGpu) { Curve(_cpu, CpuBrush, false); Curve(_gpu, GpuBrush, true); }
        else { if (ShowGpu) Curve(_gpu, GpuBrush, false); Curve(_cpu, CpuBrush, true); }
    }

    private void Label(string text, double x, double y, Brush? b = null)
    {
        var tb = new TextBlock { Text = text, FontSize = 10, Foreground = b ?? AxisText, IsHitTestVisible = false };
        Canvas.SetLeft(tb, x); Canvas.SetTop(tb, y);
        _c.Children.Add(tb);
    }

    private void Curve(int[] c, Brush brush, bool active)
    {
        var line = new Polyline { Stroke = brush, StrokeThickness = active ? 2.5 : 1.5, Opacity = active ? 1 : 0.45, IsHitTestVisible = false };
        for (int i = 0; i < 8; i++) line.Points.Add(new Point(X(c[i]), Y(c[8 + i])));
        _c.Children.Add(line);
        for (int i = 0; i < 8; i++)
        {
            double r = active && !IsReadOnly ? 7 : 4;
            var dot = new Ellipse
            {
                Width = r * 2, Height = r * 2, Fill = brush, Opacity = active ? 1 : 0.45,
                Stroke = active && !IsReadOnly ? LabelText : null, StrokeThickness = 1.5, IsHitTestVisible = false,
            };
            Canvas.SetLeft(dot, X(c[i]) - r); Canvas.SetTop(dot, Y(c[8 + i]) - r);
            _c.Children.Add(dot);
            if (active && !IsReadOnly && i == _drag)
                Label($"{c[i]} °C → {c[8 + i]} %", Math.Min(X(c[i]) + 10, PadL + W - 80), Math.Max(Y(c[8 + i]) - 22, 0), LabelText);
        }
    }

    // ---------- dragging ----------
    private int Nearest(int[] c, Point p)
    {
        int best = -1; double bestD = 14 * 14;
        for (int i = 0; i < 8; i++)
        {
            double dx = X(c[i]) - p.X, dy = Y(c[8 + i]) - p.Y, d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (IsReadOnly) return;
        var p = e.GetPosition(_c);
        int i = Nearest(_editGpu ? _gpu : _cpu, p);
        if (i < 0 && ShowGpu)
        {
            // clicked a point of the other fan: switch to editing that fan
            int j = Nearest(_editGpu ? _cpu : _gpu, p);
            if (j >= 0) { EditGpu = !_editGpu; i = j; }
        }
        if (i < 0) return;
        _drag = i;
        _c.CaptureMouse();
        Redraw();
        e.Handled = true;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(_c);
        if (_drag < 0)
        {
            if (!IsReadOnly) _c.Cursor = Nearest(_editGpu ? _gpu : _cpu, p) >= 0 || (ShowGpu && Nearest(_editGpu ? _cpu : _gpu, p) >= 0) ? Cursors.Hand : null;
            return;
        }
        MovePoint(_editGpu ? _gpu : _cpu, _drag, (int)Math.Round(T(p.X)), (int)Math.Round(S(p.Y)));
        Redraw();
    }

    private void EndDrag()
    {
        if (_drag < 0) return;
        _drag = -1;
        if (_c.IsMouseCaptured) _c.ReleaseMouseCapture();
        Redraw();
        Changed?.Invoke();
    }

    public static void MovePoint(int[] c, int i, int t, int s) => FanCurve.MovePoint(c, i, t, s);
}
