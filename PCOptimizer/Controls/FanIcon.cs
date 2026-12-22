using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using PCOptimizer.Helpers;

namespace PCOptimizer.Controls;

/// <summary>
/// A drawn PC fan that turns with the real rpm. Big sizes (40 px and up) get the full look:
/// seven swept gradient blades, a shroud ring, a shiny hub, a glow that grows with speed,
/// motion blur on the blades and a dashed "airflow" ring that races around the rim.
/// Small sizes (rows, chips) keep a simpler five-blade fan that still reads at 13–20 px.
/// </summary>
public sealed class FanIcon : Viewbox
{
    private const double U = 100; // drawn on a 100 × 100 canvas; the Viewbox scales it
    private readonly Canvas _rotor = new() { Width = U, Height = U };
    private readonly Ellipse? _glow, _air;
    private readonly BlurEffect? _blur;
    private readonly bool _big;
    private readonly string _key;
    private readonly List<Path> _blades = new();
    private double _speed = -1;

    public FanIcon() : this(104) { } // XAML: the big fan (set Width/Height to taste)

    public FanIcon(double size, string brushKey = "AccentLightBrush")
    {
        Width = Height = size;
        _big = size >= 40;
        _key = brushKey;
        var root = new Grid { Width = U, Height = U };

        if (_big)
        {   // soft glow behind the fan: brighter the faster it spins
            _glow = new Ellipse { Width = U, Height = U, Opacity = 0, IsHitTestVisible = false };
            root.Children.Add(_glow);
        }

        // shroud: the square-ish fan frame is drawn as a thick ring with a thin highlight inside
        var shroud = new Ellipse { Width = _big ? 94 : 96, Height = _big ? 94 : 96, StrokeThickness = _big ? 6 : 5 };
        shroud.SetResourceReference(Shape.StrokeProperty, "BorderBrush");
        shroud.SetResourceReference(Shape.FillProperty, "PanelBrush");
        root.Children.Add(shroud);
        if (_big)
        {
            var lip = new Ellipse { Width = 82, Height = 82, StrokeThickness = 1, Opacity = 0.35 };
            lip.SetResourceReference(Shape.StrokeProperty, "SubTextBrush");
            root.Children.Add(lip);
            // airflow: dashes that race around the rim, a bit faster than the blades
            _air = new Ellipse { Width = 88, Height = 88, StrokeThickness = 1.6, StrokeDashArray = new DoubleCollection { 1.5, 5 }, Opacity = 0,
                                 StrokeDashCap = PenLineCap.Round, IsHitTestVisible = false };
            _air.SetResourceReference(Shape.StrokeProperty, brushKey);
            root.Children.Add(_air);
        }

        // blades: swept, wider at the tip, each one turned around the centre
        int n = _big ? 7 : 5;
        var geo = Geometry.Parse(_big
            ? "M50,50 C46,40 40,27 43,12 C52,7 64,9 68,16 C66,28 58,40 50,50 Z"
            : "M50,50 C45,38 40,22 46,8 C58,6 70,12 70,20 C64,32 57,42 50,50 Z");
        for (int i = 0; i < n; i++)
        {
            var blade = new Path { Data = geo, RenderTransform = new RotateTransform(i * 360.0 / n, 50, 50), StrokeThickness = _big ? 0.8 : 0 };
            blade.SetResourceReference(Shape.FillProperty, brushKey);
            if (_big) blade.SetResourceReference(Shape.StrokeProperty, "PanelBrush");
            _rotor.Children.Add(blade);
            _blades.Add(blade);
        }
        if (_big) { _blur = new BlurEffect { Radius = 0, KernelType = KernelType.Gaussian }; _rotor.Effect = _blur; }
        root.Children.Add(_rotor);

        // hub: does not turn (like the sticker you see on a fast fan); a highlight makes it look round
        double hs = _big ? 28 : 30;
        var hub = new Ellipse { Width = hs, Height = hs, StrokeThickness = _big ? 2.5 : 6 };
        hub.SetResourceReference(Shape.StrokeProperty, brushKey);
        hub.SetResourceReference(Shape.FillProperty, "CardBrush");
        root.Children.Add(hub);
        if (_big)
        {
            var shine = new Ellipse { Width = 22, Height = 22, IsHitTestVisible = false,
                Fill = new RadialGradientBrush(Color.FromArgb(150, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)) { GradientOrigin = new Point(0.3, 0.25), Center = new Point(0.35, 0.3), RadiusX = 0.7, RadiusY = 0.7 } };
            root.Children.Add(shine);
            var dot = new Ellipse { Width = 7, Height = 7 };
            dot.SetResourceReference(Shape.FillProperty, brushKey);
            root.Children.Add(dot);
        }
        Child = root;
        Loaded += (_, _) => Paint();
        Unloaded += (_,_)=>Motion.Spin(_rotor,0);
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)Motion.Spin(_rotor,0);};
    }

    /// <summary>Gradient blades and the glow need real colours, so they are made once the fan is on screen (any skin).</summary>
    private void Paint()
    {
        if (!_big) return;
        var light = (TryFindResource(_key) as SolidColorBrush)?.Color ?? Colors.SkyBlue;
        var deep = (TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? Colors.SteelBlue;
        if (_key == "AccentBrush") (light, deep) = (deep, (TryFindResource("AccentLightBrush") as SolidColorBrush)?.Color ?? deep);
        var fill = new LinearGradientBrush(light, deep, new Point(0.5, 0), new Point(0.5, 1));
        fill.Freeze();
        foreach (var b in _blades) b.Fill = fill;
        if (_glow != null)
            _glow.Fill = new RadialGradientBrush(Color.FromArgb(150, light.R, light.G, light.B), Color.FromArgb(0, light.R, light.G, light.B)) { RadiusX = 0.5, RadiusY = 0.5 };
    }

    /// <summary>Keep spinning while another app is in front (the desktop gadget, when chosen).</summary>
    public bool AlwaysAnimate { get; set; }
    /// <summary>A still picture like the other gadget icons: never turns, so it can never look "stuck".</summary>
    public bool Static { get; set; }
    /// <summary>Current fan speed; 0 or null stops it.</summary>
    public void SetRpm(double? rpm)
    {
        if (Static) return;
        double r = rpm is >0 and <100000 ? rpm.Value : 0;
        Motion.Spin(_rotor,r,AlwaysAnimate);
        if (!_big) return;
        double s = r < 1 ? 0 : Math.Clamp(r / 5000, 0.15, 1); // 0 … 1, about 5000 rpm is flat out
        if (Math.Abs(s - _speed) < 0.04) return;
        _speed = s;
        var t = TimeSpan.FromMilliseconds(Motion.Enabled ? 700 : 0);
        _glow?.BeginAnimation(OpacityProperty, new DoubleAnimation(s == 0 ? 0 : 0.25 + 0.65 * s, t));
        _air?.BeginAnimation(OpacityProperty, new DoubleAnimation(s == 0 ? 0 : 0.2 + 0.6 * s, t));
    }
}
