using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using PCOptimizer.Helpers;

namespace PCOptimizer.Controls;

/// <summary>Little packets travelling along a line: faster and more of them when more data flows. Down = left to right.</summary>
public sealed class PacketFlow : Canvas
{
    private readonly Ellipse[] _dots = new Ellipse[3];
    private double _speed = -1;

    public PacketFlow()
    {
        Width = 34; Height = 8; ClipToBounds = true; VerticalAlignment = VerticalAlignment.Center;
        var line = new Rectangle { Width = 34, Height = 1, Opacity = 0.35 };
        line.SetResourceReference(Shape.FillProperty, "SubTextBrush");
        SetTop(line, 3.5);
        Children.Add(line);
        for (int i = 0; i < _dots.Length; i++)
        {
            var d = new Ellipse { Width = 4, Height = 4, RenderTransform = new TranslateTransform(-6, 0), Opacity = 0 };
            d.SetResourceReference(Shape.FillProperty, "AccentLightBrush");
            SetTop(d, 2);
            Children.Add(d);
            _dots[i] = d;
        }
    }

    /// <summary>Bytes per second flowing now.</summary>
    public void SetRate(double bytesPerSecond)
    {
        // 0 → still; 10 KB/s slow; 10 MB/s and up fast
        double speed = bytesPerSecond < 512 || !Motion.Enabled ? 0 : Math.Clamp(Math.Log10(bytesPerSecond / 512) / 4, 0.15, 1);
        if (Math.Abs(speed - _speed) < 0.08) return;
        _speed = speed;
        int active = speed == 0 ? 0 : speed < 0.4 ? 1 : speed < 0.7 ? 2 : 3;
        double secs = 1.6 - 1.2 * speed; // one trip across
        for (int i = 0; i < _dots.Length; i++)
        {
            var tt = (TranslateTransform)_dots[i].RenderTransform;
            if (i >= active) { tt.BeginAnimation(TranslateTransform.XProperty, null); _dots[i].Opacity = 0; continue; }
            _dots[i].Opacity = 1;
            tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-6, Width + 2, TimeSpan.FromSeconds(secs))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                BeginTime = TimeSpan.FromSeconds(secs * i / Math.Max(1, active)),
            });
        }
    }
}
