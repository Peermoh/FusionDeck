using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PCOptimizer.Helpers;

/// <summary>Small live animations: spinning fans, smoothly moving gauges. Off when Windows' "Animation effects" is off.</summary>
public static class Motion
{
    /// <summary>
    /// True while a FusionDeck window is in front. Animations and the moving background stop when it isn't:
    /// redrawing them keeps the CPU and graphics out of their deep idle states, which costs heat on a laptop
    /// that is otherwise idle (and you're not looking at them anyway).
    /// </summary>
    public static bool AppActive { get; internal set; } = true;
    public static bool Enabled => Services.Aurora.Level>0 && AppActive;
    /// <summary>
    /// How much motion the app shows, from the Animation choice in Appearance (and Windows' own setting):
    /// 0 = none (Off, or the window is in the background), 1 = short fades only (Minimal); low resource mode turns it off,
    /// 2 = fades and small slides (Balanced), 3 = full (Cinematic).
    /// </summary>
    public static int Amount
    {
        get
        {
            if (!AppActive) return 0;
            try { return Services.Aurora.Style.Economy ? 0 : Services.Aurora.Level; } catch { return 0; }
        }
    }

    /// <summary>Page change: the new page fades in and slides up a little (length and distance follow the Animation choice).</summary>
    public static void Enter(FrameworkElement host)
    {
        int level = Amount;
        if (level == 0) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (level == 1)
        {   // Minimal / low resource mode: a quick fade, nothing moves
            host.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(120)) { FillBehavior = FillBehavior.Stop });
            return;
        }
        bool full = level == 3;
        var duration = TimeSpan.FromMilliseconds(full ? 240 : 200) / Speed;
        var slide = new TranslateTransform();
        host.RenderTransform = slide;
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(full ? 16 : 8, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        host.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.2, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    static double Speed { get { try { var v = Services.Aurora.Style.Speed; return double.IsFinite(v) && v is >= .5 and <= 2 ? v : 1; } catch { return 1; } } }

    // ---------- whole-app motion (installed once at start-up) ----------

    static bool installed;
    /// <summary>
    /// App-wide motion that follows the Animation choice: buttons give a little when pressed and folded sections
    /// open smoothly. Pages, cards and list rows are animated by <see cref="Enter"/> and <see cref="Stagger"/>.
    /// </summary>
    public static void Install()
    {
        if (installed) return;
        installed = true;
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Button), UIElement.PreviewMouseLeftButtonDownEvent,
            new System.Windows.Input.MouseButtonEventHandler((s, _) => Press(s as FrameworkElement, true)), true);
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Button), UIElement.PreviewMouseLeftButtonUpEvent,
            new System.Windows.Input.MouseButtonEventHandler((s, _) => Press(s as FrameworkElement, false)), true);
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Button), UIElement.MouseLeaveEvent,
            new System.Windows.Input.MouseEventHandler((s, _) => Press(s as FrameworkElement, false)), true);
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Expander), System.Windows.Controls.Expander.ExpandedEvent,
            new RoutedEventHandler((s, e) => { if (ReferenceEquals(s, e.OriginalSource) && s is System.Windows.Controls.Expander x && x.Content is FrameworkElement body) Reveal(body); }));
    }

    static readonly DependencyProperty PressProperty =
        DependencyProperty.RegisterAttached("Press", typeof(ScaleTransform), typeof(Motion), new PropertyMetadata(null));

    /// <summary>Buttons shrink a touch while pressed (Balanced and Cinematic only).</summary>
    static void Press(FrameworkElement? button, bool down)
    {
        if (button == null) return;
        var scale = (ScaleTransform?)button.GetValue(PressProperty);
        if (scale == null)
        {
            if (!down || Amount < 2 || button.ActualWidth > 520 || button.ActualHeight > 320) return;
            // never replace a transform the button already uses for something else
            if (button.RenderTransform != null && button.RenderTransform != Transform.Identity && !(button.RenderTransform is MatrixTransform m && m.Matrix.IsIdentity)) return;
            scale = new ScaleTransform();
            button.RenderTransformOrigin = new Point(.5, .5);
            button.RenderTransform = scale;
            button.SetValue(PressProperty, scale);
        }
        else if (!ReferenceEquals(button.RenderTransform, scale)) return;
        double to = down && Amount >= 2 ? (button.ActualWidth > 200 ? .985 : .96) : 1;
        if (!down && scale.ScaleX == 1 && scale.HasAnimatedProperties == false) return;
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(down ? 70 : 140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    /// <summary>A section that has just opened fades in and drops into place.</summary>
    public static void Reveal(FrameworkElement body)
    {
        int level = Amount;
        if (level == 0) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var time = TimeSpan.FromMilliseconds(level == 1 ? 110 : 190) / Speed;
        body.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, body.Opacity, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        if (level < 2 || !(body.RenderTransform == null || body.RenderTransform == Transform.Identity || body.RenderTransform is TranslateTransform)) return;
        var slide = body.RenderTransform as TranslateTransform ?? new TranslateTransform();
        body.RenderTransform = slide;
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-8, 0, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    /// <summary>
    /// The first cards and list rows of a page that has just opened fade in one after another (at most
    /// <paramref name="max"/>, and only those on screen; Balanced and Cinematic only, Cinematic also slides them up).
    /// </summary>
    public static void Stagger(FrameworkElement page, int max = 12)
    {
        if (Amount < 2) return;
        page.Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                int level = Amount;
                if (level < 2 || !page.IsVisible) return;
                var items = new List<FrameworkElement>();
                var queue = new Queue<DependencyObject>();
                queue.Enqueue(page);
                int visited = 0;
                double bottom = page.ActualHeight > 0 ? page.ActualHeight : 2000;
                while (queue.Count > 0 && items.Count < max && visited++ < 3000)
                {
                    var node = queue.Dequeue();
                    if (node is FrameworkElement fe && !ReferenceEquals(fe, page) && IsStaggered(fe))
                    {
                        if (fe.IsVisible && fe.ActualHeight > 0)
                        {
                            double y;
                            try { y = fe.TranslatePoint(new Point(0, 0), page).Y; } catch { y = 0; }
                            if (y < bottom) items.Add(fe);
                        }
                        continue; // never animate something inside an animated card
                    }
                    int n = VisualTreeHelper.GetChildrenCount(node);
                    for (int i = 0; i < n; i++) queue.Enqueue(VisualTreeHelper.GetChild(node, i));
                }
                items.Sort((a, b) =>
                {
                    try { var pa = a.TranslatePoint(new Point(), page); var pb = b.TranslatePoint(new Point(), page); return pa.Y != pb.Y ? pa.Y.CompareTo(pb.Y) : pa.X.CompareTo(pb.X); }
                    catch { return 0; }
                });
                bool full = level == 3;
                var step = TimeSpan.FromMilliseconds(full ? 38 : 26) / Speed;
                var time = TimeSpan.FromMilliseconds(full ? 260 : 180) / Speed;
                for (int i = 0; i < items.Count; i++) FadeIn(items[i], TimeSpan.FromTicks(step.Ticks * i), time, full);
            }
            catch { /* motion is decoration only */ }
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    static bool IsStaggered(FrameworkElement fe) =>
        fe is System.Windows.Controls.ListBoxItem || fe is System.Windows.Controls.Expander || fe is Controls.PageHeader ||
        fe is System.Windows.Controls.Border b && (ReferenceEquals(b.Style, CardStyle) || b.Tag as string == "card") ||
        fe is System.Windows.Controls.Button { Tag: MainWindow.LaunchItem };

    static Style? cardStyle;
    static Style? CardStyle => cardStyle ??= Application.Current?.TryFindResource("Card") as Style;

    /// <summary>Fades one element in after a delay (it stays hidden until its turn, so nothing flashes).</summary>
    static void FadeIn(FrameworkElement el, TimeSpan delay, TimeSpan time, bool slide)
    {
        double target = el.Opacity;
        var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop, Duration = delay + time };
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(delay)));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(target, KeyTime.FromTimeSpan(delay + time), new CubicEase { EasingMode = EasingMode.EaseOut }));
        el.BeginAnimation(UIElement.OpacityProperty, fade);
        if (!slide || !(el.RenderTransform == null || el.RenderTransform == Transform.Identity || el.RenderTransform is TranslateTransform)) return;
        var move = el.RenderTransform as TranslateTransform ?? new TranslateTransform();
        el.RenderTransform = move;
        var up = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop, Duration = delay + time };
        up.KeyFrames.Add(new DiscreteDoubleKeyFrame(12, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        up.KeyFrames.Add(new DiscreteDoubleKeyFrame(12, KeyTime.FromTimeSpan(delay)));
        up.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(delay + time), new CubicEase { EasingMode = EasingMode.EaseOut }));
        move.BeginAnimation(TranslateTransform.YProperty, up);
    }

    /// <summary>
    /// Hover "lift" for a clickable card: it rises a few pixels (Balanced) and also grows a touch (Cinematic).
    /// The card's own template still draws the hover colour and border, so this is decoration only.
    /// </summary>
    public static void Lift(FrameworkElement card)
    {
        var move = new TranslateTransform();
        var grow = new ScaleTransform();
        var group = new TransformGroup();
        group.Children.Add(grow);
        group.Children.Add(move);
        card.RenderTransformOrigin = new Point(.5, .5);
        card.RenderTransform = group;
        void To(bool on)
        {
            int level = Amount;
            if (level < 2)
            {
                move.BeginAnimation(TranslateTransform.YProperty, null); grow.BeginAnimation(ScaleTransform.ScaleXProperty, null); grow.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                return;
            }
            var time = TimeSpan.FromMilliseconds(on ? 170 : 220);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(on ? -3 : 0, time) { EasingFunction = ease });
            double s = on && level == 3 ? 1.012 : 1;
            grow.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(s, time) { EasingFunction = ease });
            grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(s, time) { EasingFunction = ease });
        }
        card.MouseEnter += (_, _) => To(true);
        card.MouseLeave += (_, _) => To(false);
        card.IsKeyboardFocusWithinChanged += (_, _) => To(card.IsKeyboardFocusWithin || card.IsMouseOver);
    }

    /// <summary>
    /// "Take a look": a gentle glow that pulses twice around something that changed or needs checking, then goes
    /// away by itself (no endless animation). With animations off nothing moves (use the AttentionCard style or a
    /// warn pill to mark it instead).
    /// </summary>
    public static void Attention(FrameworkElement el, Color? colour = null)
    {
        int level = Amount;
        if (level == 0) return;
        var c = colour ?? (Application.Current?.TryFindResource("WarnBrush") is SolidColorBrush w ? w.Color : Color.FromRgb(0xF5, 0x9E, 0x0B));
        var previous = el.Effect;
        if (previous != null && level < 3) { Blink(el, level); return; }
        var glow = new System.Windows.Media.Effects.DropShadowEffect { Color = c, ShadowDepth = 0, BlurRadius = 18, Opacity = 0 };
        el.Effect = glow;
        var pulse = new DoubleAnimation(0, level == 1 ? .45 : .85, TimeSpan.FromMilliseconds(level == 1 ? 520 : 460))
        { AutoReverse = true, RepeatBehavior = new RepeatBehavior(2), EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        pulse.Completed += (_, _) => { if (ReferenceEquals(el.Effect, glow)) el.Effect = previous; };
        glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, pulse);
    }

    static void Blink(FrameworkElement el, int level)
    {
        double target = el.Opacity;
        el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(target, target * .55, TimeSpan.FromMilliseconds(level == 1 ? 380 : 320))
        { AutoReverse = true, RepeatBehavior = new RepeatBehavior(2), FillBehavior = FillBehavior.Stop });
    }

    // ---------- spinning (fans) ----------

    private static readonly DependencyProperty PeriodProperty =
        DependencyProperty.RegisterAttached("Period", typeof(double), typeof(Motion), new PropertyMetadata(0.0));

    /// <summary>Spins an element at a speed that follows the fan's rpm (0 = stopped).</summary>
    public static void Spin(UIElement el, double rpm, bool always = false)
    {
        if (el.RenderTransform is not RotateTransform rt)
        {
            rt = new RotateTransform();
            el.RenderTransform = rt;
            el.RenderTransformOrigin = new Point(0.5, 0.5);
        }
        // a real fan at 3000 rpm is a blur; show about one turn per second at 2500 rpm
        double period = !(Enabled || (always && Services.Aurora.Level > 0)) || rpm < 1 ? 0 : Math.Clamp(2500 / rpm, 0.35, 6)/Services.Aurora.Style.Speed;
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
        if (!on || Services.Aurora.Level<2) { el.BeginAnimation(UIElement.OpacityProperty, null); return; }
        el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.45, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
    }
}
