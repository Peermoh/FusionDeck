using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PCOptimizer.Helpers;

/// <summary>Small live animations: spinning fans, smoothly moving gauges. Off when Windows' "Animation effects" is off.</summary>
public static class Motion
{
    public static bool Enabled => SystemParameters.ClientAreaAnimation && Services.AppSettings.Current.MotionMode != 0;
    public static void Enter(FrameworkElement host)
    {
        if (!Enabled) return;
        bool full = Services.AppSettings.Current.MotionMode == 2;
        var duration = TimeSpan.FromMilliseconds(full ? 245 : 145);
        var slide = new TranslateTransform();
        host.RenderTransform = slide;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(full ? 18 : 6, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        host.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.35, 1, duration) { FillBehavior = FillBehavior.Stop });
    }

    // ---------- spinning (fans) ----------

    private static readonly DependencyProperty PeriodProperty =
        DependencyProperty.RegisterAttached("Period", typeof(double), typeof(Motion), new PropertyMetadata(0.0));

    /// <summary>Spins an element at a speed that follows the fan's rpm (0 = stopped).</summary>
    public static void Spin(UIElement el, double rpm)
    {
        if (el.RenderTransform is not RotateTransform rt)
        {
            rt = new RotateTransform();
            el.RenderTransform = rt;
            el.RenderTransformOrigin = new Point(0.5, 0.5);
        }
        // a real fan at 3000 rpm is a blur; show about one turn per second at 2500 rpm
        double period = !Enabled || rpm < 1 ? 0 : Math.Clamp(2500 / rpm, 0.35, 6);
        double old = (double)el.GetValue(PeriodProperty);
        if (period == 0) { if (old != 0) { rt.BeginAnimation(RotateTransform.AngleProperty, null); el.SetValue(PeriodProperty, 0.0); } return; }
        if (old > 0 && Math.Abs(old - period) / old < 0.15) return; // close enough: keep turning smoothly
        el.SetValue(PeriodProperty, period);
        double from = rt.Angle % 360;
        rt.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(from, from + 360, TimeSpan.FromSeconds(period)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    // ---------- gauges ----------

    public static readonly DependencyProperty PctProperty =
        DependencyProperty.RegisterAttached("Pct", typeof(double), typeof(Motion), new PropertyMetadata(0.0, (d, e) => Draw((Shape)d, (double)e.NewValue)));

    private static void Draw(Shape arc, double pct)
    {
        double size = !double.IsNaN(arc.Width) ? arc.Width : arc.ActualWidth;
        if (size <= 0 && arc.Parent is FrameworkElement p) size = !double.IsNaN(p.Width) ? p.Width : p.ActualWidth;
        double t = Math.Max(1, arc.StrokeThickness);
        if (size <= t) return;
        double units = Math.PI * (size - t) / t;
        arc.StrokeDashArray = new DoubleCollection { units * Math.Clamp(pct, 0, 100) / 100.0, 1000 };
    }

    /// <summary>Moves a ring gauge (an Ellipse drawn as an arc) to a new percentage, gliding there.</summary>
    public static void Gauge(Shape arc, double pct)
    {
        pct = Math.Clamp(pct, 0, 100);
        if (!Enabled) { arc.BeginAnimation(PctProperty, null); arc.SetValue(PctProperty, pct); Draw(arc, pct); return; }
        arc.BeginAnimation(PctProperty, new DoubleAnimation(pct, TimeSpan.FromMilliseconds(700))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>A soft pulse (opacity), e.g. for the hot-temperature banner or a running scan.</summary>
    public static void Pulse(UIElement el, bool on)
    {
        if (!on || !Enabled) { el.BeginAnimation(UIElement.OpacityProperty, null); return; }
        el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.45, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
    }
}
