using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using PCOptimizer.Helpers;

namespace PCOptimizer.Controls;

/// <summary>
/// A round "water level" gauge: the circle fills with coloured liquid up to <see cref="Value"/> (0–100), with a
/// gently moving two-layer wave on top. Green/teal when healthy, amber in the middle, red/pink when low (or the
/// other way round with <see cref="HighIsGood"/> = false, e.g. disk space used). Colours come from the skin's
/// GoodBrush / WarnBrush / BadBrush / TextBrush, so light and dark skins both work.
/// Motion follows the app's Animation choice (<see cref="Motion.Amount"/>): Off / low resource mode / window in the
/// background = a still picture and no per-frame hook; Minimal = the water rises once, no continuous wave;
/// Balanced and Cinematic = rise plus a slow wave at about 30 frames a second, only while the gauge is on screen.
/// A NaN value means "not known yet": an empty gauge with a dash.
/// </summary>
public sealed class LiquidGauge : FrameworkElement
{
    // ---------- public properties ----------

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(LiquidGauge),
        new PropertyMetadata(double.NaN, (d, _) => ((LiquidGauge)d).ValueChanged()));
    /// <summary>0–100; NaN = not known yet.</summary>
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(LiquidGauge),
        new PropertyMetadata("", (d, _) => ((LiquidGauge)d).TextChanged()));
    /// <summary>Small caption under the number ("PC HEALTH"). Empty = none.</summary>
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    public static readonly DependencyProperty ShowNumberProperty = DependencyProperty.Register(nameof(ShowNumber), typeof(bool), typeof(LiquidGauge),
        new PropertyMetadata(true, (d, _) => ((LiquidGauge)d).TextChanged()));
    public bool ShowNumber { get => (bool)GetValue(ShowNumberProperty); set => SetValue(ShowNumberProperty, value); }

    public static readonly DependencyProperty SuffixProperty = DependencyProperty.Register(nameof(Suffix), typeof(string), typeof(LiquidGauge),
        new PropertyMetadata("", (d, _) => ((LiquidGauge)d).TextChanged()));
    /// <summary>Text after the number, e.g. "%".</summary>
    public string Suffix { get => (string)GetValue(SuffixProperty); set => SetValue(SuffixProperty, value); }

    public static readonly DependencyProperty HighIsGoodProperty = DependencyProperty.Register(nameof(HighIsGood), typeof(bool), typeof(LiquidGauge),
        new PropertyMetadata(true, (d, _) => ((LiquidGauge)d).ColoursChanged()));
    /// <summary>True: high values are green (health). False: high values are red (space used).</summary>
    public bool HighIsGood { get => (bool)GetValue(HighIsGoodProperty); set => SetValue(HighIsGoodProperty, value); }

    public static readonly DependencyProperty GoodAtProperty = DependencyProperty.Register(nameof(GoodAt), typeof(double), typeof(LiquidGauge),
        new PropertyMetadata(80.0, (d, _) => ((LiquidGauge)d).ColoursChanged()));
    /// <summary>Green from here up (or, with HighIsGood = false, below here).</summary>
    public double GoodAt { get => (double)GetValue(GoodAtProperty); set => SetValue(GoodAtProperty, value); }

    public static readonly DependencyProperty WarnAtProperty = DependencyProperty.Register(nameof(WarnAt), typeof(double), typeof(LiquidGauge),
        new PropertyMetadata(50.0, (d, _) => ((LiquidGauge)d).ColoursChanged()));
    /// <summary>Amber from here up to GoodAt (or, with HighIsGood = false, from GoodAt up to here); red beyond.</summary>
    public double WarnAt { get => (double)GetValue(WarnAtProperty); set => SetValue(WarnAtProperty, value); }

    public static readonly DependencyProperty WavesProperty = DependencyProperty.Register(nameof(Waves), typeof(bool), typeof(LiquidGauge),
        new PropertyMetadata(true, (d, _) => ((LiquidGauge)d).UpdateHook()));
    /// <summary>False: only the rise animation, never a continuous wave (for small gauges).</summary>
    public bool Waves { get => (bool)GetValue(WavesProperty); set => SetValue(WavesProperty, value); }

    public static readonly DependencyProperty SpokenNameProperty = DependencyProperty.Register(nameof(SpokenName), typeof(string), typeof(LiquidGauge),
        new PropertyMetadata("Gauge", (d, _) => ((LiquidGauge)d).UpdateName()));
    /// <summary>What a screen reader calls it ("PC health" → "PC health 80 out of 100").</summary>
    public string SpokenName { get => (string)GetValue(SpokenNameProperty); set => SetValue(SpokenNameProperty, value); }

    // ---------- skin colours (DynamicResource, so a skin change repaints) ----------

    static readonly DependencyProperty GoodResProperty = Res("GoodRes");
    static readonly DependencyProperty WarnResProperty = Res("WarnRes");
    static readonly DependencyProperty BadResProperty = Res("BadRes");
    static readonly DependencyProperty TextResProperty = Res("TextRes");
    static readonly DependencyProperty SubResProperty = Res("SubRes");
    static DependencyProperty Res(string name) => DependencyProperty.Register(name, typeof(object), typeof(LiquidGauge),
        new PropertyMetadata(null, (d, _) => ((LiquidGauge)d).ColoursChanged()));

    // ---------- state ----------

    double shown;                 // the water level being drawn, 0..1
    double riseFrom, riseTo;      // current rise animation
    TimeSpan? riseStart;
    bool rising, hooked;
    TimeSpan lastFrame, lastTick;
    double phase = 1.3;           // wave position; stays put when nothing moves
    Window? window;

    static readonly TimeSpan RiseTime = TimeSpan.FromMilliseconds(1200);
    static readonly TimeSpan FrameGap = TimeSpan.FromMilliseconds(32); // ~30 fps

    // cached drawing resources (rebuilt only when size, colour band, text or skin changes)
    bool coloursDirty = true, textDirty = true;
    int band = -1;
    Brush? frontFill, backFill, dryFill, rimPen0;
    Pen? rimPen;
    Brush? wetText;
    FormattedText? numDry, numWet, labDry, labWet;
    double textSize = -1, dip = -1;
    EllipseGeometry? inner;
    Size innerFor;
    readonly Point[] front = new Point[49], back = new Point[49];

    static readonly Brush Gloss = MakeGloss();
    static Brush MakeGloss()
    {
        var b = new RadialGradientBrush(Color.FromArgb(0x55, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))
        { Center = new Point(.35, .25), GradientOrigin = new Point(.32, .2), RadiusX = .55, RadiusY = .45 };
        b.Freeze(); return b;
    }

    public LiquidGauge()
    {
        SetResourceReference(GoodResProperty, "GoodBrush");
        SetResourceReference(WarnResProperty, "WarnBrush");
        SetResourceReference(BadResProperty, "BadBrush");
        SetResourceReference(TextResProperty, "TextBrush");
        SetResourceReference(SubResProperty, "SubTextBrush");
        SnapsToDevicePixels = false;
        Loaded += (_, _) => { AttachWindow(); Restart(); };
        Unloaded += (_, _) => { Unhook(); DetachWindow(); watch?.Stop(); };
        IsVisibleChanged += (_, _) => UpdateHook();
        UpdateName();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    // ---------- value and animation ----------

    double Target => double.IsNaN(Value) ? 0 : Math.Clamp(Value, 0, 100) / 100.0;

    void ValueChanged()
    {
        UpdateName();
        coloursDirty = textDirty = true;
        double to = Target;
        if (Motion.Amount == 0) { rising = false; shown = to; Unhook(); UpdateWatch(); InvalidateVisual(); return; }
        if (!IsLoaded) { rising = false; InvalidateVisual(); return; } // rises from where it is once shown (see Restart)
        riseFrom = shown; riseTo = to; riseStart = null; rising = Math.Abs(to - shown) > .001;
        UpdateHook();
        InvalidateVisual();
    }

    /// <summary>On show: the water rises from where it was (empty the first time) to the current value.</summary>
    void Restart()
    {
        if (Motion.Amount == 0) { rising = false; shown = Target; }
        else if (Math.Abs(shown - Target) > .001) { riseFrom = shown; riseTo = Target; riseStart = null; rising = true; }
        UpdateHook();
        InvalidateVisual();
    }

    void UpdateName() => AutomationProperties.SetName(this,
        double.IsNaN(Value) ? SpokenName + " not known yet" : $"{SpokenName} {Math.Round(Math.Clamp(Value, 0, 100)):0} out of 100");

    void TextChanged() { textDirty = true; InvalidateVisual(); }
    void ColoursChanged() { coloursDirty = textDirty = true; InvalidateVisual(); UpdateHook(); }

    bool CanMove => IsLoaded && IsVisible && Motion.Amount > 0 && window is not { WindowState: WindowState.Minimized };
    bool WantWave => Waves && Motion.Amount >= 2 && !double.IsNaN(Value) && Target > 0;

    void UpdateHook()
    {
        if (CanMove && (rising || WantWave)) Hook();
        else
        {
            if (rising) { rising = false; shown = riseTo; InvalidateVisual(); }
            Unhook();
        }
        UpdateWatch();
    }

    // The Animation choice (and low resource mode, battery, focus sessions) has no change event, so while the gauge is
    // on screen, in front and still, it looks again every few seconds whether the wave may start. One property read;
    // no timer while the wave runs, the gauge is hidden or unloaded, or FusionDeck is in the background (Activated restarts it).
    System.Windows.Threading.DispatcherTimer? watch;
    void UpdateWatch()
    {
        bool want = !hooked && Waves && IsLoaded && IsVisible && Motion.AppActive && window is not { WindowState: WindowState.Minimized }
                    && !double.IsNaN(Value) && Target > 0;
        if (want)
        {
            if (watch == null)
            {
                watch = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
                watch.Tick += (_, _) => { if (WantWave && CanMove) Hook(); UpdateWatch(); };
            }
            if (!watch.IsEnabled) watch.Start();
        }
        else watch?.Stop();
    }

    void Hook()
    {
        if (hooked) return;
        hooked = true; lastFrame = lastTick = TimeSpan.Zero; watch?.Stop();
        CompositionTarget.Rendering += OnFrame;
    }

    void Unhook()
    {
        if (!hooked) return;
        hooked = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs r) return;
        var now = r.RenderingTime;
        if (now == lastFrame) return; // Rendering can fire twice per frame
        lastFrame = now;
        if (lastTick != TimeSpan.Zero && now - lastTick < FrameGap) return;
        double dt = lastTick == TimeSpan.Zero ? 0 : Math.Min(.1, (now - lastTick).TotalSeconds);
        lastTick = now;

        if (!CanMove) { UpdateHook(); return; }
        if (rising)
        {
            riseStart ??= now;
            double p = Math.Clamp((now - riseStart.Value).TotalMilliseconds / (RiseTime.TotalMilliseconds / Speed), 0, 1);
            double eased = 1 - Math.Pow(1 - p, 3);
            shown = riseFrom + (riseTo - riseFrom) * eased;
            if (p >= 1) { rising = false; shown = riseTo; }
        }
        if (WantWave) phase = (phase + dt * 1.9) % (Math.PI * 200);
        InvalidateVisual();
        if (!rising && !WantWave) UpdateHook(); // unhooks and leaves the slow watch running
    }

    static double Speed { get { try { var v = Services.Aurora.Style.Speed; return double.IsFinite(v) && v is >= .5 and <= 2 ? v : 1; } catch { return 1; } } }

    // ---------- window: stop while minimised, start again when it comes back ----------

    void AttachWindow()
    {
        var w = Window.GetWindow(this);
        if (ReferenceEquals(w, window)) return;
        DetachWindow();
        window = w;
        if (window == null) return;
        window.Activated += WindowChanged;
        window.StateChanged += WindowChanged;
    }

    void DetachWindow()
    {
        if (window == null) return;
        window.Activated -= WindowChanged;
        window.StateChanged -= WindowChanged;
        window = null;
    }

    // Motion.AppActive is set by the application's own Activated handler, which may run after this one
    void WindowChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(new Action(UpdateHook), System.Windows.Threading.DispatcherPriority.Background);

    // ---------- drawing ----------

    int Band()
    {
        if (double.IsNaN(Value)) return 3;
        double v = Math.Clamp(Value, 0, 100);
        // the two limits may be given in either order
        double lo = Math.Min(GoodAt, WarnAt), hi = Math.Max(GoodAt, WarnAt);
        if (HighIsGood) return v >= hi ? 0 : v >= lo ? 1 : 2;
        return v < lo ? 0 : v < hi ? 1 : 2;
    }

    static Color ColourOf(object? res, Color fallback) => res is SolidColorBrush b ? b.Color : fallback;

    static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    static Color Alpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    static double Luminance(Color c)
    {
        static double L(byte v) { double s = v / 255.0; return s <= .03928 ? s / 12.92 : Math.Pow((s + .055) / 1.055, 2.4); }
        return .2126 * L(c.R) + .7152 * L(c.G) + .0722 * L(c.B);
    }

    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    void BuildColours()
    {
        band = Band();
        var good = ColourOf(GetValue(GoodResProperty), Color.FromRgb(0x4A, 0xDE, 0x80));
        var warn = ColourOf(GetValue(WarnResProperty), Color.FromRgb(0xF5, 0xB0, 0x4A));
        var bad = ColourOf(GetValue(BadResProperty), Color.FromRgb(0xF8, 0x71, 0x71));
        var sub = ColourOf(GetValue(SubResProperty), Color.FromRgb(0x94, 0xA3, 0xB8));
        var (baseC, second) = band switch
        {
            0 => (good, Color.FromRgb(0x14, 0xB8, 0xA6)),  // green → teal
            1 => (warn, Color.FromRgb(0xF9, 0x73, 0x16)),  // amber → orange
            2 => (bad, Color.FromRgb(0xEC, 0x48, 0x99)),   // red → pink
            _ => (sub, sub),
        };
        var top = baseC;
        var bottom = Mix(Mix(baseC, second, .6), Colors.Black, .18);
        frontFill = Frozen(new LinearGradientBrush(Alpha(top, 0xF0), Alpha(bottom, 0xF5), 90));
        backFill = Frozen(new SolidColorBrush(Alpha(Mix(top, second, .5), 0x70)));
        dryFill = Frozen(new SolidColorBrush(Alpha(baseC, 0x1C)));
        rimPen0 = Frozen(new SolidColorBrush(Alpha(baseC, 0x80)));
        rimPen = null;
        // dark text on bright water, white text on deep water: pick whichever reads better on the middle colour
        var mid = Mix(top, bottom, .45);
        wetText = Luminance(mid) > .3 ? Frozen(new SolidColorBrush(Color.FromRgb(0x0B, 0x10, 0x20))) : Brushes.White;
        coloursDirty = false; textDirty = true;
    }

    void BuildText(double d)
    {
        double px = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dip = px; textSize = d; textDirty = false;
        numDry = numWet = labDry = labWet = null;
        var dryBrush = GetValue(TextResProperty) as Brush ?? Brushes.White;
        var face = new Typeface(TextElementFont, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var labelFace = new Typeface(TextElementFont, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        if (ShowNumber)
        {
            string s = double.IsNaN(Value) ? "\u2014" : Math.Round(Math.Clamp(Value, 0, 100)).ToString("0", CultureInfo.CurrentCulture) + Suffix;
            double size = d * (Label.Length > 0 ? .27 : .3) * (s.Length > 3 ? .8 : 1);
            numDry = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection, face, size, dryBrush, px);
            numWet = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection, face, size, wetText ?? Brushes.White, px);
        }
        if (Label.Length > 0 && d >= 90)
        {
            double size = Math.Max(10, d * .062);
            labDry = new FormattedText(Label, CultureInfo.CurrentCulture, FlowDirection, labelFace, size, dryBrush, px);
            labWet = new FormattedText(Label, CultureInfo.CurrentCulture, FlowDirection, labelFace, size, wetText ?? Brushes.White, px);
        }
    }

    FontFamily TextElementFont => GetValue(System.Windows.Documents.TextElement.FontFamilyProperty) as FontFamily ?? SystemFonts.MessageFontFamily;

    protected override Size MeasureOverride(Size available)
    {
        double w = double.IsInfinity(available.Width) ? 120 : available.Width;
        double h = double.IsInfinity(available.Height) ? 120 : available.Height;
        double d = Math.Min(w, h);
        return new Size(d, d);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double d = Math.Min(ActualWidth, ActualHeight);
        if (d < 8) return;
        if (coloursDirty || band != Band()) BuildColours();
        if (textDirty || d != textSize || VisualTreeHelper.GetDpi(this).PixelsPerDip != dip) BuildText(d);

        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double rimW = Math.Max(1.5, d * .014);
        double r = d / 2 - rimW / 2;
        if (rimPen == null || rimPen.Thickness != rimW) rimPen = Frozen(new Pen(rimPen0, rimW));
        dc.DrawEllipse(null, rimPen, c, r, r);

        double ri = d / 2 - rimW - Math.Max(2, d * .035);
        var size = new Size(ActualWidth, ActualHeight);
        if (inner == null || innerFor != size || inner.RadiusX != ri)
        { inner = Frozen(new EllipseGeometry(c, ri, ri)); innerFor = size; }

        dc.DrawGeometry(dryFill, null, inner);
        dc.PushClip(inner);
        StreamGeometry? water = null;
        if (shown > .002)
        {
            double top = c.Y - ri, h = ri * 2, left = c.X - ri;
            double level = top + (1 - shown) * h;
            // smaller waves when nearly empty or nearly full, so they never poke out of the circle
            double amp = ri * .07 * (.35 + .65 * Math.Sin(Math.PI * Math.Clamp(shown, 0, 1)));
            var backG = Wave(back, left, h, level, amp * .8, 2 * Math.PI / h * 1.15, -phase * .7 + 2.1, top + h + 2);
            dc.DrawGeometry(backFill, null, backG);
            water = Wave(front, left, h, level, amp, 2 * Math.PI / h * 1.6, phase, top + h + 2);
            dc.DrawGeometry(frontFill, null, water);
        }
        dc.DrawEllipse(Gloss, null, new Point(c.X - ri * .25, c.Y - ri * .35), ri * .62, ri * .42);
        dc.Pop();

        // text: skin colour over the dry part, then (clipped to the water) a colour that reads on the water
        if (numDry == null && labDry == null) return;
        double gap = labDry != null ? d * .01 : 0;
        double total = (numDry?.Height ?? 0) + (labDry != null ? gap + labDry.Height : 0);
        double y = c.Y - total / 2;
        var numAt = numDry != null ? new Point(c.X - numDry.WidthIncludingTrailingWhitespace / 2, y) : default;
        var labAt = labDry != null ? new Point(c.X - labDry.WidthIncludingTrailingWhitespace / 2, y + (numDry?.Height ?? 0) + gap) : default;
        if (numDry != null) dc.DrawText(numDry, numAt);
        if (labDry != null) dc.DrawText(labDry, labAt);
        if (water != null)
        {
            dc.PushClip(water);
            if (numWet != null) dc.DrawText(numWet, numAt);
            if (labWet != null) dc.DrawText(labWet, labAt);
            dc.Pop();
        }
    }

    /// <summary>A filled wave shape: a sine curve across the circle at <paramref name="level"/>, closed below.</summary>
    static StreamGeometry Wave(Point[] pts, double left, double width, double level, double amp, double k, double ph, double bottom)
    {
        int n = pts.Length;
        double step = width / (n - 1);
        for (int i = 0; i < n; i++)
        {
            double x = left + i * step;
            pts[i] = new Point(x, level + amp * Math.Sin(k * (x - left) + ph));
        }
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(left, bottom), true, true);
            ctx.PolyLineTo(pts, false, false);
            ctx.LineTo(new Point(left + width, bottom), false, false);
        }
        g.Freeze();
        return g;
    }
}
