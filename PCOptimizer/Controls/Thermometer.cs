using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using PCOptimizer.Helpers;

namespace PCOptimizer.Controls;

/// <summary>
/// A glass thermometer: the liquid rises with the temperature (30–100 °C) and changes colour
/// (cool blue → green → amber → red). Bubbles drift up through it – faster when it is hotter –
/// and it glows and breathes when it is past 85 °C.
/// </summary>
public sealed class Thermometer : Viewbox
{
    private const double W = 44, H = 128, TubeTop = 6, TubeBottom = 98, LiqX = 17, LiqW = 10;
    private readonly Rectangle _liquid;
    private readonly Ellipse _bulb;
    private readonly SolidColorBrush _brush = new(Color.FromRgb(0x38, 0xBD, 0xF8));
    private readonly DropShadowEffect _glow = new() { BlurRadius = 0, ShadowDepth = 0, Opacity = 0.9 };
    private readonly Ellipse[] _bubbles = new Ellipse[3];
    private double _level = -1, _rate = -1, _bubbleLevel = -1;
    private bool _hot;

    public Thermometer() : this(110) { }

    public Thermometer(double height)
    {
        Height = height; Width = height * W / H;
        var c = new Canvas { Width = W, Height = H };
        // glass tube + bulb
        var tube = new Rectangle { Width = 18, Height = TubeBottom - TubeTop + 8, RadiusX = 9, RadiusY = 9, StrokeThickness = 2 };
        tube.SetResourceReference(Shape.FillProperty, "PanelBrush");
        tube.SetResourceReference(Shape.StrokeProperty, "BorderBrush");
        Canvas.SetLeft(tube, 13); Canvas.SetTop(tube, TubeTop);
        var bulbGlass = new Ellipse { Width = 32, Height = 32, StrokeThickness = 2 };
        bulbGlass.SetResourceReference(Shape.FillProperty, "PanelBrush");
        bulbGlass.SetResourceReference(Shape.StrokeProperty, "BorderBrush");
        Canvas.SetLeft(bulbGlass, 6); Canvas.SetTop(bulbGlass, 92);
        c.Children.Add(tube); c.Children.Add(bulbGlass);
        // scale ticks every 10 °C (40 … 100)
        for (int t = 40; t <= 100; t += 10)
        {
            double y = Y(t);
            var tick = new Line { X1 = 33, X2 = t % 20 == 0 ? 40 : 37, Y1 = y, Y2 = y, StrokeThickness = 1.2, Opacity = 0.6 };
            tick.SetResourceReference(Shape.StrokeProperty, "SubTextBrush");
            c.Children.Add(tick);
        }
        // liquid
        _liquid = new Rectangle { Width = LiqW, RadiusX = 5, RadiusY = 5, Fill = _brush, Height = 4 };
        Canvas.SetLeft(_liquid, LiqX); Canvas.SetBottom(_liquid, H - 100);
        _bulb = new Ellipse { Width = 24, Height = 24, Fill = _brush };
        Canvas.SetLeft(_bulb, 10); Canvas.SetTop(_bulb, 96);
        c.Children.Add(_liquid); c.Children.Add(_bulb);
        // bubbles inside the liquid
        for (int i = 0; i < _bubbles.Length; i++)
        {
            _bubbles[i] = new Ellipse { Width = 3 + i % 2, Height = 3 + i % 2, Fill = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)), Opacity = 0 };
            Canvas.SetLeft(_bubbles[i], LiqX + 2 + i * 2);
            Canvas.SetTop(_bubbles[i], 104);
            c.Children.Add(_bubbles[i]);
        }
        // a highlight down the glass makes it look round
        var shine = new Rectangle { Width = 3, Height = 70, RadiusX = 1.5, RadiusY = 1.5, Fill = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), IsHitTestVisible = false };
        Canvas.SetLeft(shine, 16); Canvas.SetTop(shine, 12);
        c.Children.Add(shine);
        _liquid.Effect = _glow;
        Child = c;
    }

    private static double Y(double celsius) => 100 - (Math.Clamp(celsius, 30, 100) - 30) / 70 * (100 - TubeTop - 4);

    public static Color ColorFor(double celsius) => celsius switch
    {
        < 50 => Color.FromRgb(0x38, 0xBD, 0xF8),
        < 70 => Color.FromRgb(0x22, 0xC5, 0x5E),
        < 85 => Color.FromRgb(0xF5, 0x9E, 0x0B),
        _ => Color.FromRgb(0xEF, 0x44, 0x44),
    };

    /// <summary>New reading in °C (null = no sensor: the liquid sinks and goes grey).</summary>
    public void Set(double? celsius)
    {
        var dur = TimeSpan.FromMilliseconds(Motion.Enabled ? 900 : 0);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        double level = celsius is { } v ? 100 - Y(v) : 4;
        var col = celsius is { } cv ? ColorFor(cv) : Color.FromRgb(0x80, 0x80, 0x80);
        _brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(col, dur));
        _glow.Color = col;
        if (Math.Abs(level - _level) > 0.5)
        {
            _level = level;
            _liquid.BeginAnimation(HeightProperty, new DoubleAnimation(Math.Max(4, level), dur) { EasingFunction = ease });
        }
        bool hot = celsius >= 85;
        if (hot != _hot)
        {
            _hot = hot;
            _glow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, !hot || !Motion.Enabled ? null
                : new DoubleAnimation(4, 14, TimeSpan.FromSeconds(0.9)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            if (!hot) _glow.BlurRadius = 0;
        }
        // bubbles: about one every 3 s when cool, quick and many when hot
        double rate = celsius is { } r && Motion.Enabled ? Math.Clamp(3.2 - (r - 40) / 25, 0.8, 3.2) : 0;
        if (Math.Abs(rate - _rate) < 0.2 && Math.Abs(level - _bubbleLevel) < 6) return;
        _rate = rate; _bubbleLevel = level;
        for (int i = 0; i < _bubbles.Length; i++)
        {
            var b = _bubbles[i];
            if (rate == 0) { b.BeginAnimation(Canvas.TopProperty, null); b.BeginAnimation(OpacityProperty, null); b.Opacity = 0; continue; }
            double top = Math.Max(TubeTop + 6, 100 - level + 2);
            var begin = TimeSpan.FromSeconds(rate * i / _bubbles.Length);
            b.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(106, top, TimeSpan.FromSeconds(rate)) { BeginTime = begin, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } });
            var fade = new DoubleAnimationUsingKeyFrames { BeginTime = begin, RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(rate) };
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.9, KeyTime.FromPercent(0.2)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.9, KeyTime.FromPercent(0.8)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
            b.BeginAnimation(OpacityProperty, fade);
        }
    }
}
