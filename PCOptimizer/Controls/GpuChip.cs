using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using PCOptimizer.Helpers;

namespace PCOptimizer.Controls;

/// <summary>
/// A graphics chip: the die glows with the GPU temperature. When the NVIDIA GPU is switched off
/// (Optimus) it goes dark and little "z z Z" float up from it – it is asleep, which is normal.
/// </summary>
public sealed class GpuChip : Viewbox
{
    private readonly Rectangle _die;
    private readonly SolidColorBrush _dieBrush = new(Color.FromRgb(0x50, 0x50, 0x50));
    private readonly DropShadowEffect _glow = new() { BlurRadius = 0, ShadowDepth = 0, Opacity = 0.9 };
    private readonly TextBlock[] _z = new TextBlock[3];
    private bool? _asleep;

    public GpuChip() : this(100) { }

    public GpuChip(double size)
    {
        Width = Height = size;
        var c = new Canvas { Width = 100, Height = 100 };
        // pins on all four sides
        for (int i = 0; i < 6; i++)
        {
            double p = 30 + i * 8;
            foreach (var (x, y, w, h) in new[] { (p, 30.0, 3.0, 6.0), (p, 88.0, 3.0, 6.0), (16.0, p + 14, 6.0, 3.0), (78.0, p + 14, 6.0, 3.0) })
            {
                var pin = new Rectangle { Width = w, Height = h, Opacity = 0.7 };
                pin.SetResourceReference(Shape.FillProperty, "SubTextBrush");
                Canvas.SetLeft(pin, x); Canvas.SetTop(pin, y);
                c.Children.Add(pin);
            }
        }
        var package = new Rectangle { Width = 58, Height = 54, RadiusX = 6, RadiusY = 6, StrokeThickness = 2 };
        package.SetResourceReference(Shape.FillProperty, "CardBrush");
        package.SetResourceReference(Shape.StrokeProperty, "BorderBrush");
        Canvas.SetLeft(package, 21); Canvas.SetTop(package, 35);
        c.Children.Add(package);
        _die = new Rectangle { Width = 28, Height = 26, RadiusX = 3, RadiusY = 3, Fill = _dieBrush, Effect = _glow };
        Canvas.SetLeft(_die, 36); Canvas.SetTop(_die, 49);
        c.Children.Add(_die);
        var shine = new Rectangle { Width = 28, Height = 8, RadiusX = 3, RadiusY = 3, IsHitTestVisible = false,
            Fill = new LinearGradientBrush(Color.FromArgb(80, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90) };
        Canvas.SetLeft(shine, 36); Canvas.SetTop(shine, 49);
        c.Children.Add(shine);
        // the sleeping z's (only shown while the GPU is off)
        for (int i = 0; i < _z.Length; i++)
        {
            _z[i] = new TextBlock { Text = i == 2 ? "Z" : "z", FontSize = 11 + i * 4, FontWeight = FontWeights.Bold, Opacity = 0 };
            _z[i].SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            Canvas.SetLeft(_z[i], 62); Canvas.SetTop(_z[i], 34);
            c.Children.Add(_z[i]);
        }
        Child = c;
    }

    /// <summary>GPU temperature in °C, or null when it is asleep.</summary>
    public void Set(double? celsius)
    {
        bool asleep = celsius is null;
        var col = celsius is { } v ? Thermometer.ColorFor(v) : Color.FromRgb(0x4B, 0x55, 0x63);
        _dieBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(col, TimeSpan.FromMilliseconds(Motion.Enabled ? 800 : 0)));
        _glow.Color = col;
        _glow.BlurRadius = asleep ? 0 : 6 + Math.Clamp((celsius!.Value - 40) / 4, 0, 14);
        if (asleep == _asleep) return;
        _asleep = asleep;
        for (int i = 0; i < _z.Length; i++)
        {
            var z = _z[i];
            if (!asleep || !Motion.Enabled)
            {
                z.BeginAnimation(OpacityProperty, null); z.BeginAnimation(Canvas.TopProperty, null); z.BeginAnimation(Canvas.LeftProperty, null);
                z.Opacity = asleep ? 1 : 0;          // still: the three z's just sit there
                Canvas.SetLeft(z, 62 + i * 10); Canvas.SetTop(z, 26 - i * 12);
                continue;
            }
            var len = TimeSpan.FromSeconds(3);
            var begin = TimeSpan.FromSeconds(i);
            z.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(38, -4, len) { BeginTime = begin, RepeatBehavior = RepeatBehavior.Forever });
            z.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(60, 86, len) { BeginTime = begin, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
            z.Opacity = 1;

        }
    }
}
