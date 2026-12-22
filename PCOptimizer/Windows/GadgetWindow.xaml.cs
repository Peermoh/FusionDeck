using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Windows;

/// <summary>Small always-on-top live monitor with one-click actions.</summary>
public partial class GadgetWindow : Window
{
    private readonly SystemMonitor _monitor = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private long _lastRx, _lastTx;
    private DateTime _lastNet;
    private int _tempTick;
    private bool _background, _sampling;

    internal void SetBackgroundMode(bool background)
    {
        if (_background == background) return;
        _background = background;
        if (background)
        {
            foreach (var flow in _flows) flow.SetRate(0);
        }
        _timer.Interval = TimeSpan.FromSeconds(background || AppSettings.Current.GadgetLite ? 3 : 1);
        _backdropTimer.Interval = TimeSpan.FromSeconds(background ? 10 : 2.5);
        _tempTick = 0;
    }

    /// <summary>Everything the gadget can show (Settings → Gadget picks which).</summary>
    public static readonly (string Id, string Label, string Name)[] AllItems =
    {
        ("cpu", "CPU", "CPU usage"), ("ram", "RAM", "Memory usage"), ("temp", "Temp", "CPU temperature"),
        ("net", "Net", "Network speed (down / up)"), ("disk", "Disk", "Drive space (every drive: C:, D:, …)"),
        ("gpu", "GPU", "GPU temperature (ASUS; never wakes a sleeping GPU)"), ("fans", "Fan", "Fan speed (ASUS)"),
        ("battery", "Battery", "Battery level and time left"), ("uptime", "Uptime", "Time since start-up"), ("clock", "Time", "Clock and date"),
        ("fps", "FPS", "Game FPS – frames per second, frame time and 1% low of the game in front"),
    };

    private sealed record Row(TextBlock Value, ProgressBar? Bar);
    private readonly Dictionary<string, Row> _rows = new();

    private readonly SkinService.Skin _skin = SkinService.GadgetSkin;

    public GadgetWindow()
    {
        // a gadget skin different from the app's: its own colours, font and corners, set before the XAML loads
        if (_skin != SkinService.Current)
            Resources = SkinService.BuildResources(_skin, AppSettings.Current.Theme, AppSettings.Current.Accent);
        InitializeComponent();
        QuickPopup.Closed+=(_,_)=>EndPreview();
        TitleText.Text = SkinService.Case(_skin, "FusionDeck");
        TabPass.ToolTip = $"Pass clicks through. Restore with {AppSettings.Current.HotkeyClickThrough} or the tray menu.";
        var s = AppSettings.Current;
        if (s.GadgetLeft != -1 && s.GadgetTop != -1 && new Rect(SystemParameters.VirtualScreenLeft,SystemParameters.VirtualScreenTop,SystemParameters.VirtualScreenWidth,SystemParameters.VirtualScreenHeight).Contains(s.GadgetLeft, s.GadgetTop))
        { Left = s.GadgetLeft; Top = s.GadgetTop; }
        else
        { Left = SystemParameters.WorkArea.Right - FullW - 16; Top = SystemParameters.WorkArea.Top + 16; }
        Frame.LayoutTransform = _st; // the one and only scale (see "size" below)
        _monitor.GetCpuUsage();
        ApplySettings();
        _timer.Tick += async (_, _) => await PCOptimizer.Helpers.SafeTick.Run("Gadget", Tick);
        var edgeLayout=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(160)};
        edgeLayout.Tick+=(_,_)=>{edgeLayout.Stop();(Application.Current?.MainWindow as PCOptimizer.MainWindow)?.FitEdgeTab();};
        void ScheduleLayout(){edgeLayout.Stop();edgeLayout.Start();}
        IsVisibleChanged+=(_,_)=>ScheduleLayout();
        LocationChanged+=(_,_)=>ScheduleLayout();
        SizeChanged+=(_,_)=>ScheduleLayout();
        Closed+=(_,_)=>{edgeLayout.Stop();(Application.Current?.MainWindow as PCOptimizer.MainWindow)?.FitEdgeTab();};
        IsVisibleChanged += (_, _) => { if (IsVisible) { _timer.Start(); Dispatcher.InvokeAsync(FitWindow); } else { QuickPopup.IsOpen = false; _timer.Stop(); } SyncFps(); };
        Closed += (_, _) => { if (_fpsOn) { _fpsOn = false; FpsMonitor.Release(); } };
        LocationChanged += (_, _) => { if (_sliding || _resizing) return; s.GadgetTop = Top; if (!Collapsed) s.GadgetLeft = Left; };
        LocationChanged += (_, _) => { if (Glass && !_resizing && !_sliding) { _backdropTimer.Stop(); _backdropTimer.Start(); } }; // re-check the backdrop after a move
        if (s.GadgetCollapsed) Loaded += (_, _) => Collapse(false, s.GadgetDockRight);
        PreviewMouseMove += Resize_PreviewMouseMove;
        PreviewMouseLeftButtonDown += Resize_PreviewMouseDown;
        PreviewMouseLeftButtonUp += Resize_PreviewMouseUp;
        LostMouseCapture += (_, _) => EndResize();
        // glass: blur behind once the window exists; tint follows the mouse; corners follow the size
        SourceInitialized += (_, _) => ApplyGlass();
        MouseEnter += (_, _) => Hover(true);
        MouseLeave += (_, _) => { if (!_resizing) Hover(false); };
        SizeChanged += (_, _) => { if (_resizing) return; if (Glass) ClipToCorners(); FitWindow(); };
        _backdropTimer.Tick += (_, _) => CheckBackdrop();
        IsVisibleChanged += (_, _) => { if (!IsVisible) _backdropTimer.Stop(); else if (Glass) _backdropTimer.Start(); };
        Closed += (_, _) => { _backdropTimer.Stop(); EndResize(); };
        // everything about the gadget is on the gadget: right-click it
        Frame.ContextMenu = new ContextMenu();
        Frame.ContextMenuOpening += (_, e) => { if (_resizing || QuickPopup.IsOpen) { e.Handled = true; return; } Frame.ContextMenu = BuildMenu(); };
    }

    // ---------- size ----------
    //
    // The whole gadget is drawn at its natural size and blown up by ONE ScaleTransform that never
    // gets replaced (only its ScaleX/ScaleY change). The window always sizes itself to the content
    // (SizeToContent), so the full gadget, the compact strip and the edge tab all follow the scale.

    private bool _sliding;
    public bool Collapsed { get; private set; }
    private const double TabWidth = 52, MinGadgetWidth = 200, MaxGadgetWidth = 460;
    private static double FullWidth => Math.Clamp(AppSettings.Current.GadgetWidth, MinGadgetWidth, MaxGadgetWidth);
    private const double MinScale = 0.7, MaxScale = 2.0, MaxTabScale = 2.4;
    private static double Sc => Math.Clamp(AppSettings.Current.GadgetScale, MinScale, MaxScale);
    private static double TabSc => Math.Clamp(AppSettings.Current.GadgetTabScale, MinScale, MaxTabScale);
    private static double FullW => FullWidth * Sc;
    private readonly System.Windows.Media.ScaleTransform _st = new(1, 1);

    /// <summary>Icon (Segoe Fluent) for each gadget row.</summary>
    private static string Glyph(string id) => id switch
    {
        "cpu" => "", "ram" => "", "temp" => "", "net" => "", "gpu" => "",
        "fans" => "", "battery" => "", "uptime" => "", "clock" => "", "fps" => "",
        "upload"=>"\uE74A", "hz"=>"\uE7F4", "disk"=>"\uEDA2", _ when id.StartsWith("disk:") => "", _ => "",
    };

    private void ShowScale(double s) { _st.ScaleX = s; _st.ScaleY = s; }

    /// <summary>Stores a new size for what is showing now (gadget or edge tab) and applies it.</summary>
    private void SetScale(double scale, bool save = true)
    {
        if (Collapsed) { AppSettings.Current.GadgetTabScale = Math.Round(Math.Clamp(scale, MinScale, MaxTabScale), 2); ApplyTabLayout(); }
        else { AppSettings.Current.GadgetScale = Math.Round(Math.Clamp(scale, MinScale, MaxScale), 2); ApplyLayout(); }
        if (save) AppSettings.Current.Save();
    }

    /// <summary>Size of the slid-away tab (its own size, so the gadget and the tab can differ).</summary>
    private void ApplyTabLayout()
    {
        if (!Collapsed || _resizing) return;
        TabSizer.MaxHeight = Math.Max(80,(ScreenArea().Height-30)/TabSc);
        ShowScale(TabSc);
        Frame.Width = TabWidth;
        SizeToContent = SizeToContent.WidthAndHeight;
        var area = ScreenArea();
        if (!_sliding) Left = _dockRight ? area.Right - TabWidth * TabSc : area.Left; // stay glued to the screen edge
    }

    // ---------- resize from any edge or corner ----------
    //
    // Smooth resizing: during the drag the window stops sizing itself; once per screen frame
    // (CompositionTarget.Rendering) the newest scale is applied and the window's position and size
    // are set together in ONE SetWindowPos call, so the opposite edge stays exactly where it was
    // (moving Left and Width separately is what made it jump before).

    private enum Edge { None, L, R, T, B, TL, TR, BL, BR }
    private Edge _edge;
    private bool _resizing;
    private Point _startCursor;          // device pixels
    private Rect _startRect;             // WPF units
    private double _startScale, _baseW, _baseH, _pending = -1, _applied = -1;

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    private const uint SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;

    private Point gripOrigin;
    private Point gripOffset;
    private bool movingGrip;
    private Point PointerPosition()
    {
        GetCursorPos(out var cursor);
        var transform = PresentationSource.FromVisual(this)!.CompositionTarget.TransformFromDevice;
        return transform.Transform(new Point(cursor.X, cursor.Y));
    }
    internal static bool PullOpen(bool right,double dx,double dy) =>
        (right ? -dx : dx)>=56 && Math.Abs(dx)>Math.Abs(dy);
    private Point gripStartWindow;
    private void GripStart(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e)
    {
        gripStartWindow=new Point(Left,Top);
        gripOrigin=PointerPosition();
        gripOffset=new Point(gripOrigin.X-Left,gripOrigin.Y-Top);
        movingGrip=true;
    }
    private void GripMove(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        if (!movingGrip || ClickThrough) return;
        var pointer=PointerPosition();
        Left=pointer.X-gripOffset.X; Top=pointer.Y-gripOffset.Y;
    }
    private void GripEnd(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        movingGrip = false;
        if(e?.Canceled==true){Left=gripStartWindow.X;Top=gripStartWindow.Y;return;}
        if(Collapsed && !ClickThrough && PullOpen(_dockRight,Left-gripStartWindow.X,Top-gripStartWindow.Y)){
            Expand();return;
        }
        if (Collapsed)
        {
            var area = ScreenArea();
            bool right = Left + ActualWidth / 2 >= area.Left + area.Width / 2;
            if (right != _dockRight) Collapse(false, right);
        }
        FitWindow();
        AppSettings.Current.Save();
    }

    private Edge HitEdge(Point p)
    {
        if (ClickThrough || _sliding || QuickPopup.IsOpen || movingGrip || FullGrip.IsMouseOver || CompactGrip.IsMouseOver || DockGrip.IsMouseOver) return Edge.None;
        double w = ActualWidth, h = ActualHeight, band = AppSettings.Current.GadgetCompact && !Collapsed ? 4 : 7, corner = 13;
        bool l = p.X <= band, r = p.X >= w - band, t = p.Y <= band, b = p.Y >= h - band;
        bool lc = p.X <= corner, rc = p.X >= w - corner, tc = p.Y <= corner, bc = p.Y >= h - corner;
        if ((b && rc) || (r && bc)) return Edge.BR;
        if ((b && lc) || (l && bc)) return Edge.BL;
        if ((t && rc) || (r && tc)) return Edge.TR;
        if ((t && lc) || (l && tc)) return Edge.TL;
        return l ? Edge.L : r ? Edge.R : t ? Edge.T : b ? Edge.B : Edge.None;
    }

    private static Cursor? CursorFor(Edge e) => e switch
    {
        Edge.L or Edge.R => Cursors.SizeWE, Edge.T or Edge.B => Cursors.SizeNS,
        Edge.TL or Edge.BR => Cursors.SizeNWSE, Edge.TR or Edge.BL => Cursors.SizeNESW, _ => null,
    };

    private void Resize_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || QuickPopup.IsOpen || ClickThrough) return;
        if (TabPass.IsMouseOver || TabEdit.IsMouseOver) return;
        if (e.OriginalSource is System.Windows.Media.Visual target && target != Frame && !Frame.IsAncestorOf(target)) return;
        var edge = HitEdge(e.GetPosition(this));
        if (edge == Edge.None) return;
        _edge = edge;
        _startScale = Collapsed ? TabSc : Sc;
        _baseW = ActualWidth / _startScale; _baseH = ActualHeight / _startScale; // natural size, scale 1
        _startRect = new Rect(Left, Top, ActualWidth, ActualHeight);
        GetCursorPos(out var c); _startCursor = new Point(c.X, c.Y);
        _pending = _applied = _startScale;
        _resizing = true;
        _backdropTimer.Stop();
        // Disable native acrylic during live sizing so only the WPF frame is drawn.
        if (Glass) SetBlur(false);
        Cursor=CursorFor(_edge);
        Corner.Visibility=Visibility.Collapsed;
        SizeToContent = SizeToContent.Manual;
        if (!CaptureMouse()) { EndResize(); return; }
        System.Windows.Media.CompositionTarget.Rendering += ResizeFrame;
        e.Handled = true;
    }

    private void Resize_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_resizing) { Cursor = CursorFor(HitEdge(e.GetPosition(this))); return; }
        GetCursorPos(out var c);
        var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
        var d = m.Transform(new Point(c.X - _startCursor.X, c.Y - _startCursor.Y));
        bool left = _edge is Edge.L or Edge.TL or Edge.BL, top = _edge is Edge.T or Edge.TL or Edge.TR;
        bool horiz = _edge is not (Edge.T or Edge.B), vert = _edge is not (Edge.L or Edge.R);
        // Project diagonal drags onto the original aspect ratio. A shallow strip follows horizontal movement.
        double fx = horiz ? (_startRect.Width + (left ? -d.X : d.X)) / _startRect.Width : 1;
        double fy = vert ? (_startRect.Height + (top ? -d.Y : d.Y)) / _startRect.Height : 1;
        double w2 = _startRect.Width * _startRect.Width, h2 = _startRect.Height * _startRect.Height;
        double f = horiz && vert ? (fx * w2 + fy * h2) / (w2 + h2) : horiz ? fx : fy;
        if (!horiz && _startRect.Height < 100) f = 1 + (f - 1) * _startRect.Height / 100;
        _pending = Math.Clamp(_startScale * f, MinScale, Collapsed ? MaxTabScale : MaxScale);
    }

    /// <summary>Once per frame: the newest size, applied in one go.</summary>
    private void ResizeFrame(object? sender, EventArgs e)
    {
        if (!_resizing || Math.Abs(_pending - _applied) < 0.002) return;
        _applied = _pending;
        ShowScale(_applied);
        double w = _baseW * _applied, h = _baseH * _applied;
        bool left = _edge is Edge.L or Edge.TL or Edge.BL, top = _edge is Edge.T or Edge.TL or Edge.TR;
        double x = Collapsed ? (_dockRight ? _startRect.Right - w : _startRect.Left)
                             : left ? _startRect.Right - w : _startRect.Left;
        double y = top ? _startRect.Bottom - h : _startRect.Top;
        var src = PresentationSource.FromVisual(this);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (src?.CompositionTarget == null || hwnd == IntPtr.Zero) { Width = w; Height = h; return; }
        var dev = src.CompositionTarget.TransformToDevice;
        SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(x * dev.M11), (int)Math.Round(y * dev.M22),
            (int)Math.Ceiling(w * dev.M11), (int)Math.Ceiling(h * dev.M22), SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | 0x0100); // SWP_NOCOPYBITS prevents stale frame copies
    }

    private void EndResize()
    {
        if (!_resizing) return;
        ResizeFrame(null, EventArgs.Empty);
        System.Windows.Media.CompositionTarget.Rendering -= ResizeFrame;
        _resizing = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        var s = AppSettings.Current;
        if (Collapsed) s.GadgetTabScale = Math.Round(_applied, 2); else s.GadgetScale = Math.Round(_applied, 2);
        SizeToContent = SizeToContent.WidthAndHeight; // back to sizing itself – same size, now exact
        if (Collapsed) ApplyTabLayout(); else ApplyLayout();
        UpdateLayout();
        if (Glass) { SetBlur(true); if (IsVisible) _backdropTimer.Start(); }
        Cursor=null;
        Dispatcher.InvokeAsync(FitWindow);
        s.GadgetTop = Top;
        if (!Collapsed) s.GadgetLeft = Left;
        s.Save();
        Hover(IsMouseOver); // the mouse may have been let go outside the gadget
    }

    private void Resize_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_resizing) return;
        EndResize();
        e.Handled = true;
    }

    private void Zoom_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (QuickPopup.IsOpen || _resizing) return;
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        SetScale((Collapsed ? TabSc : Sc) + (e.Delta > 0 ? 0.1 : -0.1));
        e.Handled = true;
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.GadgetExpanded = !AppSettings.Current.GadgetExpanded;
        AppSettings.Current.Save();
        ApplySettings();
    }

    private void EditDock(object sender, RoutedEventArgs e)
    {
        Editor.IsExpanded=true;
        Quick_Click(sender,e);
    }
    private void FillChoices()
    {
        var s=AppSettings.Current;
        PassHint.Text=$"To click the gadget again, press {s.HotkeyClickThrough} or use the tray menu.";
        TabPass.ToolTip="Pass clicks through the dock. "+PassHint.Text;
        void Add(Panel p,string id,string label,bool on)
        {
            p.Children.Add(new CheckBox { Tag=id, Content=label, IsChecked=on, Margin=new Thickness(0,3,3,3) });
        }
        EdgeChoices.Children.Clear(); FullChoices.Children.Clear();
        foreach(var item in TabChoices) Add(EdgeChoices,item.Id,item.Label,s.GadgetTabItems.Contains(item.Id));
        foreach(var item in AllItems) Add(FullChoices,item.Id,item.Label,s.GadgetItems.Contains(item.Id));
    }
    private void SaveReadings(object sender,RoutedEventArgs e)
    {
        var s=AppSettings.Current;
        static List<string> Updated(Panel panel,List<string> old)
        {
            var ids=panel.Children.OfType<CheckBox>().Where(b=>b.IsChecked==true).Select(b=>(string)b.Tag).ToList();
            return old.Where(ids.Contains).Union(ids).ToList();
        }
        s.GadgetTabItems=Updated(EdgeChoices,s.GadgetTabItems);
        s.GadgetItems=Updated(FullChoices,s.GadgetItems);
        s.GadgetExpanded=false;
        s.Save(); QuickPopup.IsOpen=false; ApplySettings();
        if (!ClickThrough) _=Tick();
    }
    private void Quick_Click(object? sender, RoutedEventArgs? e)
    {
        if (ClickThrough || _resizing) return;
        var area = ScreenArea();
        FillChoices();
        ShowMoodSelection();
        TintControls.Content=TransparencyControl(()=>QuickPopup.IsOpen=false);
        Drawer.MaxHeight = Math.Max(180, Math.Min(700, area.Height * .72));
        QuickPopup.PlacementTarget = Frame;
        QuickPopup.Placement = Left + ActualWidth / 2 > area.Left + area.Width / 2
            ? System.Windows.Controls.Primitives.PlacementMode.Left : System.Windows.Controls.Primitives.PlacementMode.Right;
        QuickPopup.IsOpen = true;
        Motion.Enter(Drawer);
    }
    private void CloseQuick(object sender, RoutedEventArgs e) => QuickPopup.IsOpen = false;

    private void FitWindow()
    {
        if (!IsVisible || _resizing || _sliding || movingGrip) return;
        if (Collapsed) {
            var area = ScreenArea();
            Left = _dockRight ? area.Right - TabWidth * TabSc : area.Left;
            Top = Math.Clamp(Top, area.Top, Math.Max(area.Top,area.Bottom - ActualHeight));
            return;
        }
        var r = ScreenArea();
        Left = Math.Clamp(Left, r.Left, Math.Max(r.Left, r.Right - ActualWidth));
        Top = Math.Clamp(Top, r.Top, Math.Max(r.Top, r.Bottom - ActualHeight));
    }

    private void Compact_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.GadgetCompact = !AppSettings.Current.GadgetCompact;
        AppSettings.Current.Save();
        ApplySettings();
    }

    /// <summary>Full or compact layout (not while slid to the edge).</summary>
    private void ApplyLayout()
    {
        if (Collapsed || _resizing) return;
        bool compact = AppSettings.Current.GadgetCompact;
        CompactBar.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        Full.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Corner.Visibility = ClickThrough ? Visibility.Collapsed : Visibility.Visible;
        Corner.Margin = compact ? new Thickness(0, 0, -7, -5) : new Thickness(0, 0, -10, -8);
        Frame.Padding = compact ? new Thickness(10, 6, 16, 6) : new Thickness(12, 10, 12, 10);
        Chips.MaxWidth = compact ? Math.Max(100, Math.Min(840, (IsLoaded ? ScreenArea() : SystemParameters.WorkArea).Width / Sc - 145)) : double.PositiveInfinity;
        Frame.Width = compact ? double.NaN : FullWidth;
        TitleText.Text = FullWidth < 225 ? "" : FullWidth < 265 ? "FD" : SkinService.Case(_skin, "FusionDeck");
        ShowScale(Sc);
        Frame.CornerRadius = new CornerRadius(Radius);
        SizeToContent = SizeToContent.WidthAndHeight;
    }

    private double Radius => Math.Min(_skin.Radii[0], AppSettings.Current.GadgetCompact ? 16 : 14);

    /// <summary>Work area (in WPF units) of the screen the gadget is on.</summary>
    private Rect ScreenArea()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            var wa = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
            var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
            var tl = m.Transform(new Point(wa.Left, wa.Top));
            var br = m.Transform(new Point(wa.Right, wa.Bottom));
            return new Rect(tl, br);
        }
        catch { return SystemParameters.WorkArea; }
    }

    private bool _dockRight;
    private void DockLeft(object sender, RoutedEventArgs e) => Collapse(true, false);
    private void DockRight(object sender, RoutedEventArgs e) => Collapse(true, true);
    private void Slide(double to, Action? done = null)
    {
        // Move the native window once. Animate its contents, never Window.Left.
        _sliding = true;
        try { Left = to; done?.Invoke(); }
        finally { _sliding = false; }
        Motion.Enter(Collapsed ? Mini : AppSettings.Current.GadgetCompact ? CompactBar : Full);
        if (Glass) ClipToCorners();
    }

    public void Collapse(bool animate = true, bool? rightSide = null)
    {
        EndResize();
        QuickPopup.IsOpen = false;
        var s = AppSettings.Current;
        var area = ScreenArea();
        if (!Collapsed) s.GadgetExpandedLeft = Left;
        _dockRight = rightSide ?? (Left + ActualWidth / 2 >= area.Left + area.Width / 2);
        Collapsed = s.GadgetCollapsed = true;
        SyncFps();
        Full.Visibility = CompactBar.Visibility = Corner.Visibility = Visibility.Collapsed;
        TabSizer.MaxHeight = Math.Max(80, (area.Height - 30)/TabSc);
        TabSizer.Visibility = Mini.Visibility = Visibility.Visible;
        MiniArrow.Text = _dockRight ? "\uE76B" : "\uE76C";
        Frame.Padding = new Thickness(3, 8, 3, 8);
        Frame.CornerRadius = _dockRight ? new CornerRadius(10, 0, 0, 10) : new CornerRadius(0, 10, 10, 0);
        Frame.Width = TabWidth;
        ShowScale(TabSc);
        SizeToContent = SizeToContent.WidthAndHeight;
        UpdateLayout();
        Top = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - ActualHeight));
        s.GadgetDockRight = _dockRight;
        double x = _dockRight ? area.Right - TabWidth * TabSc : area.Left;
        if (animate) Slide(x); else Left = x;
        s.Save();
    }

    public void Expand()
    {
        if (!Collapsed) return;
        QuickPopup.IsOpen = false;
        EndResize();
        var s = AppSettings.Current;
        var area = ScreenArea();
        Collapsed = s.GadgetCollapsed = false;
        bool wasCompact = s.GadgetCompact;
        s.GadgetCompact = false;
        SyncFps();
        TabSizer.Visibility = Mini.Visibility = Visibility.Collapsed;
        if (wasCompact) ApplySettings(); else ApplyLayout();
        UpdateLayout();
        var dest = Math.Clamp(s.GadgetExpandedLeft, area.Left, Math.Max(area.Left, area.Right - ActualWidth));
        Slide(dest);
        FitWindow();
        s.GadgetLeft = Left;
        s.Save();
    }

    // ---------- glass look (like the Xbox Game Bar widgets) ----------
    //
    // Windows blurs whatever is behind the gadget (acrylic on Windows 11, plain blur on 10). On top
    // of that sits a tint in the skin's panel colour whose strength adapts:
    //  · to the mouse – near see-through when you are not using it, firm when the pointer is on it;
    //  · to the wallpaper / window behind it – a busy bright backdrop behind a dark skin (or a dark
    //    one behind a light skin) gets more tint so the numbers stay readable.
    // The header and buttons fade away while the mouse is elsewhere and come back on hover.

    [StructLayout(LayoutKind.Sequential)] private struct AccentPolicy { public int State, Flags, Gradient, Animation; }
    [StructLayout(LayoutKind.Sequential)] private struct CompositionData { public int Attribute; public IntPtr Data; public int Size; }
    [DllImport("user32.dll")] private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref CompositionData data);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hWnd, IntPtr rgn, bool redraw);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private static bool Glass => AppSettings.Current.GadgetGlass;
    private double _backdropBoost;   // 0 … 0.35 extra tint from the backdrop check
    private bool _hover;
    private readonly DispatcherTimer _backdropTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private System.Windows.Media.Brush? _tint;

    private void SetBlur(bool on)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        bool win11 = Environment.OSVersion.Version.Build >= 22000;
        var c = ThemeService.GetColor("PanelBrush");
        // ACCENT_ENABLE_ACRYLICBLURBEHIND = 4 (Windows 11), ACCENT_ENABLE_BLURBEHIND = 3, off = 0; colour is AABBGGRR
        var policy = new AccentPolicy { State = !on ? 0 : win11 ? 4 : 3, Gradient = (0x18 << 24) | (c.B << 16) | (c.G << 8) | c.R };
        int size = Marshal.SizeOf(policy);
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, ptr, false);
            var data = new CompositionData { Attribute = 19, Data = ptr, Size = size }; // WCA_ACCENT_POLICY
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        catch { }
        finally { Marshal.FreeHGlobal(ptr); }
        try { int round = on ? 2 : 0; DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int)); } catch { } // Windows 11 rounded corners
        ClipToCorners();
    }

    /// <summary>The blur is square; cut the window to the gadget's rounded shape so no blurred corners stick out.</summary>
    private void ClipToCorners()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var src = PresentationSource.FromVisual(this)?.CompositionTarget;
        if (hwnd == IntPtr.Zero || src == null) return;
        try
        {
            if (_resizing || !Glass || ActualWidth < 4) { SetWindowRgn(hwnd, IntPtr.Zero, true); return; }
            var dev = src.TransformToDevice;
            int w = (int)Math.Ceiling(ActualWidth * dev.M11), h = (int)Math.Ceiling(ActualHeight * dev.M22);
            double scale = Collapsed ? TabSc : Sc;
            int d = (int)Math.Round(2 * (Collapsed ? 10 : Radius) * scale * dev.M11);
            if (Collapsed) // the tab is round only on the side facing the screen
            {
                bool right = Frame.CornerRadius.TopLeft > 0;
                SetWindowRgn(hwnd, right ? CreateRoundRectRgn(0, 0, w + d, h + 1, d, d) : CreateRoundRectRgn(-d, 0, w + 1, h + 1, d, d), true);
            }
            else SetWindowRgn(hwnd, CreateRoundRectRgn(0, 0, w + 1, h + 1, d, d), true);
        }
        catch { }
    }

    /// <summary>How strong the tint is right now (0 … 1).</summary>
    private double? tintPreview;
    private void EndPreview(){
        if(tintPreview==null)return;
        tintPreview=null;FadeTint();
    }
    private StackPanel TransparencyControl(Action close){
        var s=AppSettings.Current;
        var box=new StackPanel{MinWidth=202,Margin=new Thickness(2,6,2,8)};
        var label=new TextBlock{FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,6)};
        var slider=new Slider{Minimum=0,Maximum=90,TickFrequency=1,IsSnapToTickEnabled=true,SmallChange=1,LargeChange=10,
            Value=100-Math.Clamp(s.GadgetOpacity,10,100),Margin=new Thickness(0,4,0,8)};
        System.Windows.Automation.AutomationProperties.SetName(slider,"Background transparency percentage");
        var apply=new Button{Content="Apply",Padding=new Thickness(12,5,12,5)};
        var auto=new Button{Content="Adaptive",ToolTip="Automatically adjust glass tint for contrast",IsEnabled=Glass,Padding=new Thickness(10,5,10,5),Margin=new Thickness(6,0,0,0)};
        var actions=new WrapPanel();
        actions.Children.Add(apply);actions.Children.Add(auto);
        box.Children.Add(label);box.Children.Add(slider);box.Children.Add(actions);
        label.Text=Glass&&!s.GadgetFixedTint?"Transparency   ·   Adaptive":$"Transparency   ·   {slider.Value:0}%";
        slider.ValueChanged+=(_,_)=>{
            label.Text=$"Transparency   ·   {slider.Value:0}%";
            tintPreview=(100-slider.Value)/100.0;
            if(_tint!=null){_tint.BeginAnimation(System.Windows.Media.Brush.OpacityProperty,null);_tint.Opacity=tintPreview.Value;}
        };
        void Commit(bool adaptive){
            if(!adaptive)s.GadgetOpacity=100-(int)Math.Round(slider.Value);
            s.GadgetFixedTint=!adaptive;tintPreview=null;
            s.Save();FadeTint();close();
        }
        apply.Click+=(_,_)=>Commit(false);
        auto.Click+=(_,_)=>Commit(true);
        return box;
    }
    void ShowMoodSelection(){
        var s=AppSettings.Current;
        foreach(var button in MoodChoices.Children.OfType<Button>()){
            bool selected=Equals(button.Content,s.MoodRing?s.MoodSurface:"Off");
            button.SetResourceReference(StyleProperty,selected?"Primary":typeof(Button));
            PCOptimizer.Helpers.Icon.SetGlyph(button,selected?"\uE73E":"");
            System.Windows.Automation.AutomationProperties.SetItemStatus(button,selected?"Selected":"Off");
        }
    }
    private double TintOpacity()
    {
        if(tintPreview.HasValue)return tintPreview.Value;
        double op = Math.Clamp(AppSettings.Current.GadgetOpacity,10,100)/100.0;
        if(!Glass||AppSettings.Current.GadgetFixedTint)return op;
        if (_hover) return Math.Max(op, 0.88);
        return Math.Clamp(Math.Min(op, 0.5) + _backdropBoost, 0.15, 0.95);
    }

    private void FadeTint()
    {
        if (_tint == null) return;
        _tint.BeginAnimation(System.Windows.Media.Brush.OpacityProperty,
            new System.Windows.Media.Animation.DoubleAnimation(TintOpacity(), TimeSpan.FromMilliseconds(Motion.Enabled ? 260 : 0)));
        // the controls fade out when the gadget is just being looked at (glass only)
        double chrome = !Glass || _hover || _resizing ? 1 : 0;
        foreach (var el in new UIElement[] { HeaderButtons, Buttons, MoreBtn, Corner, CompactPinBtn, CompactBackBtn })
            el.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(el == Corner ? chrome * 0.6 : chrome, TimeSpan.FromMilliseconds(Motion.Enabled ? 220 : 0)));
        // text keeps a soft outline whenever the background is thin
        Rows.Effect = TitleText.Effect = Chips.Effect = Gauges.Effect = TintOpacity() < 0.8
            ? new System.Windows.Media.Effects.DropShadowEffect { Color = ThemeService.GetColor("PanelBrush"), BlurRadius = 5, ShadowDepth = 0, Opacity = 1 }
            : null;
    }

    /// <summary>Looks at what is behind the gadget (layered windows like this one are not captured)
    /// and adds tint when the backdrop is close in brightness to the text.</summary>
    private void CheckBackdrop()
    {
        if (!Glass || !IsVisible || _hover || _resizing) return;
        try
        {
            var src = PresentationSource.FromVisual(this)?.CompositionTarget;
            if (src == null) return;
            var dev = src.TransformToDevice;
            int x = (int)(Left * dev.M11), y = (int)(Top * dev.M22), w = Math.Max(8, (int)(ActualWidth * dev.M11)), h = Math.Max(8, (int)(ActualHeight * dev.M22));
            using var bmp = new System.Drawing.Bitmap(w, h);
            using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h));
            double sum = 0; int n = 0;
            for (int py = 2; py < h; py += Math.Max(2, h / 24))
                for (int px = 2; px < w; px += Math.Max(2, w / 16))
                { var p = bmp.GetPixel(px, py); sum += (0.2126 * p.R + 0.7152 * p.G + 0.0722 * p.B) / 255; n++; }
            if (n == 0) return;
            double back = sum / n;
            var pc = ThemeService.GetColor("PanelBrush");
            double panel = (0.2126 * pc.R + 0.7152 * pc.G + 0.0722 * pc.B) / 255;
            // text is the opposite of the panel; the closer the backdrop is to the text, the more tint we need
            double boost = Math.Clamp(0.55 - Math.Abs(back - panel), 0, 0.55) * 0.65;
            if (Math.Abs(boost - _backdropBoost) < 0.03) return;
            _backdropBoost = boost;
            FadeTint();
        }
        catch { }
    }

    private void Hover(bool on)
    {
        if (on == _hover) return;
        _hover = on;
        FadeTint();
    }

    private void ApplyGlass()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        SetBlur(Glass);
        if (Glass) { _backdropTimer.Start(); CheckBackdrop(); } else _backdropTimer.Stop();
        FadeTint();
    }

    // ---------- right-click menu: everything about the gadget, on the gadget ----------

    private ContextMenu BuildMenu()
    {
        var s = AppSettings.Current;
        var m = new ContextMenu();
        MenuItem Item(string header, string glyph, Action click, bool? check = null, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (check is { } c) { mi.IsCheckable = true; mi.IsChecked = c; }
            else mi.Icon = new TextBlock { Text = glyph, FontFamily = (System.Windows.Media.FontFamily)FindResource("IconFont"), FontSize = 13 };
            mi.Click += (_, _) => click();
            return mi;
        }
        void Save() { s.Save(); ApplySettings(); }

        m.Items.Add(Item("Quick controls", "\uE713", () => Dispatcher.InvokeAsync(() => Quick_Click(null, null))));
        m.Items.Add(new MenuItem { Header = "Drag any edge or corner to resize", IsEnabled = false });
        m.Items.Add(new Separator());
        m.Items.Add(Item("Glass look (blurred, see-through)", "", () => { s.GadgetGlass = !s.GadgetGlass; Save(); }, s.GadgetGlass));
        bool adaptive=Glass&&!s.GadgetFixedTint;
        var see = new MenuItem { Header = adaptive?"Transparency · Adaptive":$"Transparency · {100-Math.Clamp(s.GadgetOpacity,10,100)}%" };
        see.Items.Add(new MenuItem{Header=TransparencyControl(()=>m.IsOpen=false),StaysOpenOnClick=true});
        see.Items.Add(new Separator());
        see.SubmenuClosed+=(_,_)=>EndPreview();m.Closed+=(_,_)=>EndPreview();
        foreach (var (name, val) in new[] { ("Clear · 70%", 30), ("Light · 45%", 55), ("Medium · 25%", 75), ("Solid · 0%", 100) })
        {
            var mi = Item(name, "", () => { s.GadgetOpacity = val; s.GadgetFixedTint=true; Save(); }, !adaptive&&s.GadgetOpacity==val);
            see.Items.Add(mi);
        }
        m.Items.Add(see);
        m.Items.Add(new Separator());
        m.Items.Add(Item("Compact strip", "", () => Compact_Click(this, new RoutedEventArgs()), s.GadgetCompact, !Collapsed));
        m.Items.Add(Item("Show every reading", "", () => More_Click(this, new RoutedEventArgs()), s.GadgetExpanded, !Collapsed && !s.GadgetCompact));
        m.Items.Add(Item("Ring gauges", "", () => { s.GadgetGauges = !s.GadgetGauges; Save(); }, s.GadgetGauges, !s.GadgetCompact));
        m.Items.Add(Item("Spinning fans (a little more power)", "", () => { s.GadgetAnimatedFans = !s.GadgetAnimatedFans; Save(); }, s.GadgetAnimatedFans && !s.GadgetLite, !s.GadgetLite));
        if (DeviceCaps.GpuFanReading) m.Items.Add(Item("Show GPU fan", "", () => { s.GadgetShowGpuFan = !s.GadgetShowGpuFan; Save(); }, s.GadgetShowGpuFan));
        m.Items.Add(Item("Lightweight mode", "", () =>
        {
            s.GadgetLite = !s.GadgetLite;
            if (s.GadgetLite) { s.GadgetGlass = false; s.GadgetGauges = false; s.GadgetAnimatedFans = false; s.GadgetCompact = true; }
            _timer.Interval = TimeSpan.FromSeconds(_background || s.GadgetLite ? 3 : 1);
            Save();
        }, s.GadgetLite));
        var tab = new MenuItem { Header = $"Edge tab shows · {s.GadgetTabItems.Count}" };
        foreach (var (id, label) in TabChoices)
        {
            var mi = Item(label, "", () =>
            {
                if (!s.GadgetTabItems.Remove(id)) s.GadgetTabItems.Add(id);
                Save();
                tab.Header=$"Edge tab shows · {s.GadgetTabItems.Count}";
            }, s.GadgetTabItems.Contains(id));
            mi.StaysOpenOnClick = true;
            tab.Items.Add(mi);
        }
        m.Items.Add(tab);
        m.Items.Add(new Separator());
        var size = new MenuItem { Header = $"Size · {(Collapsed ? TabSc : Sc) * 100:0} %" };
        size.Items.Add(Item("Bigger   (Ctrl + wheel up)", "", () => SetScale((Collapsed ? TabSc : Sc) + 0.1)));
        size.Items.Add(Item("Smaller  (Ctrl + wheel down)", "", () => SetScale((Collapsed ? TabSc : Sc) - 0.1)));
        size.Items.Add(Item("Reset size", "", () => { s.GadgetWidth = 250; SetScale(1); }));
        m.Items.Add(size);
        m.Items.Add(new Separator());
        m.Items.Add(Collapsed ? Item("Bring back from the edge", "", Expand) : Item("Slide to the screen edge", "", () => Collapse()));
        m.Items.Add(Item("Click-through", "", () => App.Instance.SetGadgetClickThrough(!ClickThrough), ClickThrough));
        m.Items.Add(Item("Hide gadget", "", () => App.Instance.SetGadgetVisible(false)));
        m.Items.Add(Item("Open FusionDeck", "", App.Instance.ShowMainWindow));
        return m;
    }

    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        var m = BuildMenu();
        m.PlacementTarget = (UIElement)sender;
        m.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        m.IsOpen = true;
    }

    private void Collapse_Click(object sender, RoutedEventArgs e) => Collapse();
    private void Expand_Click(object sender, RoutedEventArgs e) => Expand();

    /// <summary>Rebuilds the rows and background from the settings (called when they change).</summary>
    public void ApplySettings()
    {
        var s = AppSettings.Current;
        var c = ((System.Windows.Media.SolidColorBrush)FindResource("PanelBrush")).Color;
        // the tint is drawn at full colour; how see-through it is lives in the brush's Opacity (animated by FadeTint)
        if (_skin.Window != null)
        {   // skins with a gradient background (Cockpit, Pastel…) carry it into the gadget
            var g = _skin.Window.CloneCurrentValue();
            g.Opacity = 1;
            _tint = g;
        }
        else _tint = new System.Windows.Media.SolidColorBrush(c);
        _tint.Opacity = TintOpacity(); // start where FadeTint would end (no flash on every settings change)
        Frame.Background = _tint;
        Rows.Children.Clear();
        _rows.Clear();
        var wanted = new List<(string id, string label)>();
        // expanded: every reading (FPS only when chosen – it hooks into games)
        var ids = s.GadgetExpanded && !s.GadgetCompact
            ? AllItems.Select(i => i.Id).Where(i => i != "fps" || s.GadgetItems.Contains("fps"))
            : s.GadgetItems.Distinct();
        MoreGlyph.Text = s.GadgetExpanded ? "\uE70E" : "\uE70D";
        MoreText.Text = s.GadgetExpanded ? "Show my list only" : "Show everything";
        foreach (var id in ids)
        {
            var item = AllItems.FirstOrDefault(i => i.Id == id);
            if (item.Id == null) continue;
            if (id == "disk")
                foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                    wanted.Add(("disk:" + d.Name[..1], "Disk " + d.Name[..2]));
            else wanted.Add((id, item.Label));
        }
        Chips.Children.Clear();
        _fans.Clear(); _flows.Clear();
        BuildMini();
        bool compact = s.GadgetCompact;
        BuildGauges(s.GadgetGauges && !compact);
        foreach (var (id, text) in wanted)
        {
            var icon = new TextBlock { Text = Glyph(id), FontFamily = (System.Windows.Media.FontFamily)FindResource("IconFont"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentLightBrush");
            var value = new TextBlock { Text = "…", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
            value.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            if (compact)
            {
                // icon + value only; long values (network, FPS, clock) keep their first line
                icon.Margin = new Thickness(0, 0, 4, 0);
                value.Width = id switch { "net" => 146, "fps" or "fans" => 112, "clock" => 86, "uptime" or "battery" => 74, _ => 48 };
                value.TextWrapping = TextWrapping.NoWrap;
                value.TextTrimming = TextTrimming.CharacterEllipsis;
                var chip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 9, 3), ToolTip = text };
                if (id == "fans") chip.Children.Add(FanPair(14));
                else chip.Children.Add(icon);
                chip.Children.Add(value);
                Chips.Children.Add(chip);
                _rows[id] = new Row(value, null);
                continue;
            }
            bool bar = id is "cpu" or "ram" or "battery" || id.StartsWith("disk:");
            var row = new DockPanel { Margin = new Thickness(0, _rows.Count == 0 ? 0 : 6, 0, 0) };
            icon.Width = 22;
            FrameworkElement lead = icon;
            if (id == "fans") lead=FanPair(15);
            DockPanel.SetDock(lead, Dock.Left);
            row.Children.Add(lead);
            var label = new TextBlock { Text = text, Width = 52, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
            label.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
            DockPanel.SetDock(label, Dock.Left);
            row.Children.Add(label);
            ProgressBar? pb = null;
            if (bar)
            {
                value.Width = id == "battery" ? 88 : 44; value.TextAlignment = TextAlignment.Right;
                DockPanel.SetDock(value, Dock.Right);
                row.Children.Add(value);
                pb = new ProgressBar { Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(pb);
            }
            else
            {
                if (id == "net")
                {   // little packets that move faster when more data flows
                    var fl = new Controls.PacketFlow { Margin = new Thickness(6, 0, 0, 0) };
                    DockPanel.SetDock(fl, Dock.Right);
                    row.Children.Add(fl); _flows.Add(fl);
                }
                value.TextTrimming = TextTrimming.CharacterEllipsis; row.Children.Add(value);
            }
            Rows.Children.Add(row);
            _rows[id] = new Row(value, pb);
        }
        if (compact && _rows.Count == 0) Chips.Children.Add(new TextBlock { Text = "Nothing chosen", Opacity = 0.7 });
        CompactBtn.Content = "\uE73F";
        ApplyLayout();
        ApplyTabLayout();
        ApplyGlass();
        if (_rows.Count == 0) Rows.Children.Add(new TextBlock { Text = "Nothing chosen – Settings → Gadget", Opacity = 0.7 });
        _tempTick = 0;
        SyncFps();
    }

    // ---------- edge tab (slid away) ----------

    public static readonly (string Id, string Label)[] TabChoices =
        { ("cpu", "CPU"), ("ram", "Memory"), ("temp", "CPU temp"), ("gpu", "GPU temp"), ("fans", "Fans"), ("net", "Network"), ("battery", "Battery"), ("clock", "Time"), ("uptime","Uptime"), ("disk","System drive"), ("upload","Upload"), ("hz","Display Hz"), ("fps","Game FPS") };

    private readonly Dictionary<string, TextBlock> _mini = new();
    private readonly List<(Controls.FanIcon Cpu,Controls.FanIcon Gpu)> _fans = new();
    private static bool ShowGpuFan=>AppSettings.Current.GadgetShowGpuFan&&DeviceCaps.GpuFanReading;
    private StackPanel FanPair(double size)
    {
        var pair=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        var s=AppSettings.Current;
        bool spin=s.GadgetAnimatedFans&&!s.GadgetLite; // default: a still fan picture, like the CPU / RAM / temperature icons
        var cpu=new Controls.FanIcon(size){Margin=new Thickness(0,0,2,0),ToolTip="Fan",AlwaysAnimate=spin,Static=!spin};
        var gpu=new Controls.FanIcon(size){ToolTip="GPU fan",AlwaysAnimate=spin,Static=!spin,
            Visibility=ShowGpuFan?Visibility.Visible:Visibility.Collapsed};
        pair.Children.Add(cpu);pair.Children.Add(gpu);
        _fans.Add((cpu,gpu));
        return pair;
    }
    private readonly List<Controls.PacketFlow> _flows = new();

    private void BuildMini()
    {
        MiniItems.Children.Clear();
        _mini.Clear();
        foreach (var id in AppSettings.Current.GadgetTabItems.Distinct())
        {
            if (!TabChoices.Any(c => c.Id == id)) continue;
            var box = new StackPanel { Margin = new Thickness(0, MiniItems.Children.Count == 0 ? 0 : 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            if (id == "fans") box.Children.Add(FanPair(13));
            else
            {
                var icon = new TextBlock { Text = Glyph(id), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, FontFamily = (System.Windows.Media.FontFamily)FindResource("IconFont") };
                icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentLightBrush");
                box.Children.Add(icon);
            }
            var v = new TextBlock { Text = "…", FontSize = 10, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
            v.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            box.Children.Add(v);
            MiniItems.Children.Add(box);
            _mini[id] = v;
        }
    }

    private void MiniSet(string id, string text) { if (_mini.TryGetValue(id, out var t)) t.Text = text; }

    /// <summary>A reading is needed when a row, the edge tab or an animation shows it.</summary>
    private bool Want(string id) => _rows.ContainsKey(id) || _mini.ContainsKey(id) || (id == "fans" && _fans.Count > 0);

    private static string Short(double bytesPerSec) => bytesPerSec >= 1e6 ? $"{bytesPerSec / 1e6:0.#}M" : bytesPerSec >= 1e3 ? $"{bytesPerSec / 1e3:0}K" : $"{bytesPerSec:0}B";

    // ---------- ring gauges ----------

    private const double GaugeSize = 58, GaugeThick = 6;
    private readonly Dictionary<string, (System.Windows.Shapes.Ellipse Arc, TextBlock Value)> _gauges = new();

    private void BuildGauges(bool on)
    {
        Gauges.Children.Clear();
        _gauges.Clear();
        Gauges.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        foreach (var (id, label) in new[] { ("cpu", "CPU"), ("ram", "RAM"), ("temp", "TEMP") })
        {
            var g = new Grid { Width = GaugeSize, Height = GaugeSize, HorizontalAlignment = HorizontalAlignment.Center };
            var track = new System.Windows.Shapes.Ellipse { StrokeThickness = GaugeThick, Opacity = 0.35 };
            track.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "BorderBrush");
            var arc = new System.Windows.Shapes.Ellipse
            {
                StrokeThickness = GaugeThick, StrokeDashCap = System.Windows.Media.PenLineCap.Round,
                StrokeDashArray = new System.Windows.Media.DoubleCollection { 0, 1000 },
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new System.Windows.Media.RotateTransform(-90),
            };
            arc.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, id == "temp" ? "AccentBrush" : id == "ram" ? "AccentLightBrush" : "GoodBrush");
            if (_skin.Glow is { } glow) arc.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = glow, BlurRadius = 8, ShadowDepth = 0, Opacity = 0.7 };
            var text = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var value = new TextBlock { Text = "…", FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            value.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            var cap = new TextBlock { Text = SkinService.Case(_skin, label), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center };
            cap.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
            text.Children.Add(value); text.Children.Add(cap);
            g.Children.Add(track); g.Children.Add(arc); g.Children.Add(text);
            Gauges.Children.Add(g);
            _gauges[id] = (arc, value);
        }
    }

    private void SetGauge(string id, string text, double pct, string? brushKey = null)
    {
        if (!_gauges.TryGetValue(id, out var g)) return;
        g.Value.Text = text;
        Helpers.Motion.Gauge(g.Arc, pct); // glides to the new value
        if (brushKey != null) g.Arc.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, brushKey);
    }

    private bool _fpsOn;

    /// <summary>The FPS counter only runs while the gadget is showing an FPS row.</summary>
    private void SyncFps()
    {
        bool want = IsVisible && (Collapsed ? _mini.ContainsKey("fps") : _rows.ContainsKey("fps"));
        if (want == _fpsOn) return;
        _fpsOn = want;
        if (want) FpsMonitor.Acquire(); else FpsMonitor.Release();
    }

    private void ShowFps()
    {
        if (!_rows.TryGetValue("fps", out var r)) return;
        if(AppSettings.Current.GadgetCompact) {
            r.Value.Text=FpsMonitor.Current is {} snap ? $"{snap.Fps:0} FPS" : "No game";
            return;
        }
        var f = FpsMonitor.Current;
        r.Value.Text = FpsMonitor.Problem != null ? "not available"
            : f == null ? "no game running"
            : $"{f.Fps:0}  ·  {f.FrameMs:0.0} ms" + (f.Low1 > 0 ? $"  ·  1% {f.Low1:0}" : "")
              + "\n" + (f.GpuPct is { } g ? $"GPU {g:0}%" : "GPU –") + "  ·  " + (f.CpuTemp is { } t ? $"CPU {t:0} °C" : "CPU –");
        r.Value.ToolTip = FpsMonitor.Problem ?? (f == null ? "Shows the FPS of the game or 3D program in front."
            : $"{f.Game} ({f.Api})\nFPS now: {f.Fps:0}   frame time: {f.FrameMs:0.0} ms\n1% low (last 10 s): {f.Low1:0}\nAverage {f.Avg:0} · min {f.Min:0} · max {f.Max:0} since it started\nGPU usage: {(f.GpuPct is { } gu ? $"{gu:0}%" : "not available")} (the card the game runs on)\nCPU temperature: {(f.CpuTemp is { } ct ? $"{ct:0} °C" : "not available")}");
        r.Value.Foreground = (System.Windows.Media.Brush)FindResource(f == null ? "SubTextBrush" : f.Fps < 30 ? "BadBrush" : f.Fps < 50 ? "WarnBrush" : "TextBrush");
    }

    private void Set(string id, string text, double? bar = null)
    {
        if (!_rows.TryGetValue(id, out var r)) return;
        r.Value.Text = AppSettings.Current.GadgetCompact ? text.Split('\n')[0].Trim() : text;
        r.Value.ToolTip = text;
        if (r.Bar != null && bar is { } b) r.Bar.Value = b;
    }

    private async Task Tick()
    {
        if (_resizing || _sampling || !IsVisible) return;
        _sampling = true;
        try { await SampleReadings(); }
        finally { _sampling = false; }
    }

    private async Task SampleReadings()
    {
        bool sensorsDue = _background || _tempTick++ % 3 == 0;
        var cpu = _monitor.GetCpuUsage();
        Set("cpu", $"{cpu:0}%", cpu);
        SetGauge("cpu", $"{cpu:0}%", cpu);
        MiniSet("cpu", $"{cpu:0}%");
        var (_, _, load) = _monitor.GetMemory();
        UpdateMood(cpu,load);
        Set("ram", $"{load}%", load);
        SetGauge("ram", $"{load}%", load);
        MiniSet("ram", $"{load}%");
        if (Want("clock")) { Set("clock", DateTime.Now.ToString("t") + "  ·  " + DateTime.Now.ToString("ddd d MMM")); MiniSet("clock", DateTime.Now.ToString("HH:mm")); }
        if (_rows.ContainsKey("uptime")) Set("uptime", Format.Duration(SystemMonitor.Uptime));
        if (!Collapsed) ShowFps();
        if (Collapsed)
        {
            var upTime=SystemMonitor.Uptime;
            MiniSet("uptime",upTime.TotalDays>=1 ? $"{upTime.Days}d {upTime.Hours}h" : $"{upTime.Hours}h {upTime.Minutes}m");
            if (_mini.ContainsKey("fps")) MiniSet("fps",FpsMonitor.Current is {} fps ? $"{fps.Fps:0}" : "–");
            if (sensorsDue)
            {
                if (_mini.ContainsKey("hz")) MiniSet("hz",DisplayRate.Current() is int rate && rate>0 ? $"{rate}Hz" : "–");
                if (_mini.ContainsKey("disk")) try {
                    var drive=SystemMonitor.SystemDrive();
                    MiniSet("disk",drive is {IsReady:true,TotalSize:>0} ? $"{100.0*(1-drive.AvailableFreeSpace/(double)drive.TotalSize):0}%" : "–");
                } catch { MiniSet("disk","–"); }
            }
        }

        if (Want("net") || Want("upload") || _flows.Count > 0) UpdateTraffic();

        if (sensorsDue) await SampleSensors();
    }

    private void UpdateTraffic()
    {
        long rx = 0, tx = 0;
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            try { var st = n.GetIPStatistics(); rx += st.BytesReceived; tx += st.BytesSent; } catch { }
        }
        var now = DateTime.UtcNow;
        if (_lastNet != default)
        {
            double sec = Math.Max(0.1, (now - _lastNet).TotalSeconds);
            double down = Math.Max(0, rx - _lastRx) / sec, up = Math.Max(0, tx - _lastTx) / sec;
            Set("net", $"↓ {Format.Bytes((long)down)}/s   ↑ {Format.Bytes((long)up)}/s");
            MiniSet("upload","↑"+Short(up));
            MiniSet("net", "↓" + Short(down));
            foreach (var fl in _flows) fl.SetRate(_background ? 0 : down + up);
        }
        _lastRx = rx; _lastTx = tx; _lastNet = now;

    }

    private async Task SampleSensors()
    {
        // Preserve the three-second temperature warning interval.
        var t = await Task.Run(TemperatureService.ReadCelsius);
        _moodTemp=t;
        if (_rows.TryGetValue("temp", out var tr))
        {
            tr.Value.Text = t is { } c ? $"{c:0} °C" : "not available";
            tr.Value.Foreground = (System.Windows.Media.Brush)FindResource(t is null ? "SubTextBrush" : t > 85 ? "BadBrush" : t > 70 ? "WarnBrush" : "TextBrush");
        }
        UpdateHotWarning(t);
        if (t is { } gt) SetGauge("temp", $"{gt:0}°", (gt - 30) / 70 * 100, gt > 85 ? "BadBrush" : gt > 70 ? "WarnBrush" : "AccentBrush");
        else SetGauge("temp", "–", 0);
        MiniSet("temp", t is { } mt ? $"{mt:0}°" : "–");

        if (Want("gpu") || Want("fans"))
        {
            // ASUS ACPI only: reading it never wakes the NVIDIA GPU (nvidia-smi would)
            var (gpu, f1, f2, asus) = await Task.Run(() =>
            {
                var a = AsusAcpi.Instance;
                return a == null ? ((int?)null, (int?)null, (int?)null, false) : (a.GpuTempC(), a.FanRpm(AsusAcpi.CpuFan), a.FanRpm(AsusAcpi.GpuFan), true);
            });
            Set("gpu", !asus ? "n/a on this PC" : gpu is { } g ? $"{g} °C" : "asleep (cool)");
            bool showGpu = ShowGpuFan && f2 != null;
            Set("fans", !asus ? "n/a on this PC" : showGpu ? $"CPU {f1?.ToString() ?? "–"} · GPU {f2} rpm" : $"{f1?.ToString() ?? "–"} rpm");
            MiniSet("gpu", !asus ? "n/a" : gpu is { } mg ? $"{mg}°" : "off");
            static string CompactRpm(int? speed)=>speed switch{
                null=>"-", >=1000=>$"{speed.Value/1000.0:0.0}k", _=>speed.Value.ToString()
            };
            MiniSet("fans",showGpu?$"C {CompactRpm(f1)}\nG {CompactRpm(f2)}":CompactRpm(f1));
            if(_mini.TryGetValue("fans",out var fanText))
                fanText.ToolTip=showGpu?$"CPU {f1?.ToString()??"unavailable"}   /   GPU {f2?.ToString()??"unavailable"}   RPM":$"Fan {f1?.ToString()??"unavailable"} RPM";
            foreach (var (cpuFan,gpuFan) in _fans)
            {
                cpuFan.SetRpm(cpuFan.IsVisible?f1:null);
                gpuFan.Visibility = showGpu ? Visibility.Visible : Visibility.Collapsed;
                gpuFan.SetRpm(gpuFan.IsVisible?f2:null);
                cpuFan.ToolTip=f1 is int cpuRpm?$"{(showGpu?"CPU fan":"Fan")} · {cpuRpm} RPM":"Fan · unavailable";
                gpuFan.ToolTip=f2 is int gpuRpm?$"GPU fan · {gpuRpm} RPM":"GPU fan · unavailable";
            }
            if (_rows.TryGetValue("fans", out var fr))
                fr.Value.ToolTip = showGpu?"Fan speeds in rotations per minute: the CPU fan, then the GPU fan. Higher = more cooling (and more noise). About 2000–3500 rpm is normal under load; 0 is a reported stop. A dash means the sensor did not respond.":"Fan speed in rotations per minute. Higher = more cooling (and more noise). About 2000–3500 rpm is normal under load; 0 is a reported stop. A dash means the sensor did not respond.";
        }
        if (Want("battery"))
        {
            var ps = System.Windows.Forms.SystemInformation.PowerStatus;
            if (ps.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)) { Set("battery", "no battery", 0); MiniSet("battery","n/a"); }
            else
            {
                double pct = Math.Round(ps.BatteryLifePercent * 100);
                string state = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online
                    ? (ps.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.Charging) ? " ⚡" : " 🔌")
                    : ps.BatteryLifeRemaining > 0 ? $" · {(int)TimeSpan.FromSeconds(ps.BatteryLifeRemaining).TotalHours}h{TimeSpan.FromSeconds(ps.BatteryLifeRemaining).Minutes:00}m" : "";
                Set("battery", $"{pct:0}%{state}", pct);
                MiniSet("battery", $"{pct:0}%");
            }
        }
        foreach (var key in _rows.Keys.Where(k => k.StartsWith("disk:")).ToList())
        {
            try
            {
                var d = new DriveInfo(key[5..]);
                if (!d.IsReady || d.TotalSize == 0) { Set(key, "–"); continue; }
                double used = 100.0 * (d.TotalSize - d.TotalFreeSpace) / d.TotalSize;
                Set(key, $"{used:0}%", used);
                var tip = $"{d.Name} {d.VolumeLabel}: {Format.Bytes(d.TotalFreeSpace)} free of {Format.Bytes(d.TotalSize)}";
                _rows[key].Value.ToolTip = tip;
                if (_rows[key].Bar is { } db) db.ToolTip = tip;
                _rows[key].Value.Foreground = (System.Windows.Media.Brush)FindResource(used > 90 ? "BadBrush" : used > 80 ? "WarnBrush" : "TextBrush");
            }
            catch { Set(key, "–"); }
        }
    }

    // ---------- click-through ----------

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int index, int value);
    private const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80;

    public bool ClickThrough { get; private set; }

    /// <summary>When on, Windows hit-tests past the gadget, so the mouse reaches the window behind it.</summary>
    public void SetClickThrough(bool on)
    {
        if (on) QuickPopup.IsOpen = false;
        ClickThrough = on;
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_LAYERED | WS_EX_TOOLWINDOW;
        ex = on ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
        SetWindowLong(hwnd, GWL_EXSTYLE, ex);
        Opacity = on ? 0.8 : 1.0;
        // nothing on the gadget can be clicked while click-through is on, so hide the buttons too
        FullGrip.Visibility = CompactGrip.Visibility = DockGrip.Visibility = TabPass.Visibility = TabEdit.Visibility = FullQuick.Visibility = CompactQuick.Visibility = CompactEdge.Visibility = Buttons.Visibility = HeaderButtons.Visibility = CompactPinBtn.Visibility = CompactBackBtn.Visibility = MoreBtn.Visibility = Corner.Visibility
            = on ? Visibility.Collapsed : Visibility.Visible;
        if (!on && Collapsed) Corner.Visibility = Visibility.Collapsed;
        ClickThroughNote.Text = $"Click-through on · {AppSettings.Current.HotkeyClickThrough} or tray icon to turn off";
        ClickThroughNote.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClickThrough_Click(object sender, RoutedEventArgs e) => App.Instance.SetGadgetClickThrough(true);

    // ---------- hot-temperature warning ----------

    private void Mood_Click(object sender,RoutedEventArgs e)
    {
        var settings=AppSettings.Current;
        if(sender is not Button {Content:string choice})return;
        var prompt=choice=="Off"?"Disable load colors?":$"Use {choice.ToLowerInvariant()} coloring for CPU load, memory use and heat? Thermal warnings take priority.";
        if(SkinDialog.Show(this,prompt,"Gadget appearance",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        settings.MoodRing=choice!="Off";
        if(settings.MoodRing)settings.MoodSurface=choice;
        ShowMoodSelection();
        settings.Save();
    }
    private double? _moodTemp;
    private bool _moodActive;
    private void UpdateMood(double cpu,uint ram)
    {
        var settings=AppSettings.Current;
        bool panel=settings.MoodSurface is "Panel" or "Both";
        bool edge=settings.MoodSurface!="Panel";
        MoodTint.Visibility=settings.MoodRing&&panel&&!_hot?Visibility.Visible:Visibility.Collapsed;
        MoodGlow.Visibility=settings.MoodRing&&edge&&!_hot?Visibility.Visible:Visibility.Collapsed;
        if(_hot)return;
        if(!AppSettings.Current.MoodRing)
        {
            if(_moodActive)Frame.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
            _moodActive=false;
            return;
        }
        _moodActive=true;
        var level=Math.Clamp(Math.Max(Math.Max(cpu/100,(ram-45.0)/55),((_moodTemp??35)-35)/55),0,1);
        var color=level<.5?System.Windows.Media.Color.FromRgb(48,(byte)(145+level*190),(byte)(255-level*145)):
            System.Windows.Media.Color.FromRgb((byte)(48+(level-.5)*414),(byte)(240-(level-.5)*320),(byte)(182-(level-.5)*195));
        var pad=Frame.Padding;
        MoodGlow.Margin=new Thickness(-pad.Left,-pad.Top,-pad.Right,-pad.Bottom);
        MoodTint.Margin=MoodGlow.Margin;
        if(panel){
            var previous=(MoodTint.Background as System.Windows.Media.SolidColorBrush)?.Color??color;
            var tint=new System.Windows.Media.SolidColorBrush(color);
            MoodTint.Background=tint;
            MoodTint.Opacity=.035+.135*level;
            if(!_background && Aurora.Level>=2)tint.BeginAnimation(System.Windows.Media.SolidColorBrush.ColorProperty,new System.Windows.Media.Animation.ColorAnimation(previous,color,TimeSpan.FromMilliseconds(650)));
        }
        if(!edge){Frame.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");return;}
        MoodShadow.Color=color;
        var old=(Frame.BorderBrush as System.Windows.Media.SolidColorBrush)?.Color??color;
        var brush=new System.Windows.Media.SolidColorBrush(color);
        Frame.BorderBrush=brush;
        if(!_background && Aurora.Level>=2)
            brush.BeginAnimation(System.Windows.Media.SolidColorBrush.ColorProperty,new System.Windows.Media.Animation.ColorAnimation(old,color,TimeSpan.FromMilliseconds(650)));
    }
    private bool _hot;
    public static event Action<double>? HotWarning;

    /// <summary>Red border + pulsing banner at/above the Fans &amp; Thermals threshold; clears 5 °C below it.</summary>
    private void UpdateHotWarning(double? t)
    {
        int limit = AppSettings.Current.ThermalThreshold;
        bool hot = t is { } c && (c >= limit || (_hot && c > limit - 5));
        if (hot) HotText.Text = $"🔥 Hot: {t:0} °C (limit {limit} °C)";
        if (hot == _hot) return;
        _hot = hot;
        HotBanner.Visibility = hot ? Visibility.Visible : Visibility.Collapsed;
        Frame.BorderBrush = (System.Windows.Media.Brush)FindResource(hot ? "BadBrush" : "BorderBrush");
        Frame.BorderThickness = new Thickness(hot ? 2 : 1);
        if (hot)
        {
            var pulse = new System.Windows.Media.Animation.DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever };
            MoodTint.Visibility=MoodGlow.Visibility=Visibility.Collapsed;
            if(Aurora.Level>=2)HotBanner.BeginAnimation(OpacityProperty, pulse);
            ActivityLog.Add("Gadget", $"Hot-temperature warning: {t:0} °C");
            HotWarning?.Invoke(t!.Value);
        }
        else HotBanner.BeginAnimation(OpacityProperty, null);
    }

    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (QuickPopup.IsOpen || ClickThrough || _resizing || TabPass.IsMouseOver || TabEdit.IsMouseOver) return;
        if (Collapsed || movingGrip) return;
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
            ApplyLayout();
            FitWindow();
            AppSettings.Current.Save();
        }
    }

    private void Hide_Click(object sender, RoutedEventArgs e) => App.Instance.SetGadgetVisible(false);
    private void Open_Click(object sender, RoutedEventArgs e) => App.Instance.ShowMainWindow();

    private async void Dns_Click(object sender, RoutedEventArgs e)
    {
        await NetworkService.FlushDnsAsync();
        ShowStatus("DNS cache flushed.");
    }

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        // quick clean = the low-risk categories only
        var scan = await JunkReport.Get();
        if (JunkReport.Busy || JunkReport.Error.Length>0) { ShowStatus("Scan unavailable. Try again later."); return; }
        var quick = scan.Where(c =>
            c.Name is "User temporary files" or "Windows temporary files" or "Error reports" or "DirectX / GPU shader cache").ToList();
        // the Junk cleaner's ticks count here too: only chosen files go, and a category with nothing chosen is left alone
        var cats = quick.Where(c => c.IsSelected && c.ChosenBytes > 0).ToList();
        var leftOut = quick.Where(c => c.SizeBytes > 0 && !cats.Contains(c)).Select(c => c.Name).ToList();
        long size = cats.Sum(c => c.ChosenBytes);
        if (size == 0) { ShowStatus(leftOut.Count > 0 ? "Nothing chosen to clean. Pick files in the Junk cleaner." : "Nothing to clean."); return; }
        var note = leftOut.Count > 0 ? $"\n\nLeft alone (nothing chosen in the Junk cleaner): {string.Join(", ", leftOut)}." : "";
        if (SkinDialog.Show($"Quick clean will delete {Format.Bytes(size)} of temporary files and caches you chose.{note}\nContinue?", "Quick clean",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) { ShowStatus("Cancelled."); return; }
        var result=await JunkReport.Clean(cats);
        if(result==null){ShowStatus("Report changed. Try again.");return;}
        var freed=result.BytesFreed;
        ActivityLog.Add("Gadget", $"Quick clean freed {Format.Bytes(freed)}");
        ShowStatus($"Freed {Format.Bytes(freed)}.");
    }

    private void ShowStatus(string text)
    {
        Status.Text = text;
        Status.Visibility = Visibility.Visible;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        t.Tick += (_, _) => { Status.Visibility = Visibility.Collapsed; t.Stop(); };
        t.Start();
    }
}
