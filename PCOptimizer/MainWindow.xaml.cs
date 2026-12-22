using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;
using PCOptimizer.Views;

namespace PCOptimizer;

public partial class MainWindow : Window
{
    // Pages are created once and kept, so scan results survive switching tabs.
    private readonly Dictionary<string, UserControl> _pages = new();

    // Keep controls clear of a narrow docked gadget on the same monitor.
    internal void FitEdgeTab()
    {
        if(!IsLoaded || PageHost==null || !IsVisible || !Workspace.IsVisible || WindowState==WindowState.Minimized)return;
        double left=0,right=0;
        var tab=Application.Current?.Windows.OfType<Windows.GadgetWindow>().FirstOrDefault(w=>w.IsVisible && w.IsLoaded && w.ActualWidth is >0 and <=120);
        if(tab!=null && Workspace.ActualWidth>400 && PresentationSource.FromVisual(tab)!=null && PresentationSource.FromVisual(Workspace)!=null){
            var start=Workspace.PointFromScreen(tab.PointToScreen(new Point(0,0)));
            var end=Workspace.PointFromScreen(tab.PointToScreen(new Point(tab.ActualWidth,tab.ActualHeight)));
            if(end.Y>0 && start.Y<Workspace.ActualHeight){
                double overlap=Workspace.ActualWidth-start.X;
                if(overlap>0 && overlap<=125)right=overlap+6;
                else if(end.X>0 && end.X<=125)left=end.X+6;
            }
        }
        PageHost.Margin=new Thickness(left,0,right,0);
        PageToolbar.Margin=new Thickness(left,0,12+right,10);
    }

    public MainWindow()
    {
        InitializeComponent();
        LocationChanged+=(_,_)=>FitEdgeTab();
        SizeChanged+=(_,_)=>FitEdgeTab();
        Activated+=(_,_)=>FitEdgeTab();
        Title="FusionDeck "+Services.BuildInfo.Version.TrimStart('v');
        BuildCaption.Text=Services.BuildInfo.Version+"   /   Windows x64";
        PrepareGroups();
        ApplySkinShell();
        SetupAurora();
        SetupShell();
        // big Windows scaling (175–200 %) on a 1080p screen: never open larger than the screen
        var work = SystemParameters.WorkArea;
        if (Width > work.Width) Width = Math.Max(MinWidth, work.Width);
        if (Height > work.Height) Height = Math.Max(MinHeight, work.Height);
        if (MinWidth > work.Width) MinWidth = Math.Max(480, work.Width);
        if (MinHeight > work.Height) MinHeight = Math.Max(400, work.Height);
        ApplyVaultMenu();
        App.Instance.VaultMenuToggled += OnVaultToggled;
        Closed += (_, _) => App.Instance.VaultMenuToggled -= OnVaultToggled;
        Navigate("dashboard"); // the XAML IsChecked fires before PageHost exists
        AsusNav.Visibility = Visibility.Visible;
        UpdateGroups();
        PreviewKeyDown += (_, e) =>
        {
            if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Control) return;
            switch (e.Key)
            {
                case System.Windows.Input.Key.K or System.Windows.Input.Key.F: FocusSearch(); e.Handled = true; break;
                case System.Windows.Input.Key.OemPlus or System.Windows.Input.Key.Add: Zoom(+0.1); e.Handled = true; break;
                case System.Windows.Input.Key.OemMinus or System.Windows.Input.Key.Subtract: Zoom(-0.1); e.Handled = true; break;
                case System.Windows.Input.Key.D0 or System.Windows.Input.Key.NumPad0: SetZoom(1.0); e.Handled = true; break;
                case System.Windows.Input.Key.B when PaneBtn.Visibility == Visibility.Visible: TogglePane(); e.Handled = true; break;
            }
        };
        PreviewMouseWheel += (_, e) =>
        {
            if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Control) return;
            Zoom(e.Delta > 0 ? 0.1 : -0.1);
            e.Handled = true;
        };
        ApplyZoom();
    }

    // ---------- zoom (text and icon size) ----------

    public const double MinZoom = 0.9, MaxZoom = 1.5;
    public static event Action? ZoomChanged;

    private void Zoom(double step) => SetZoom(AppSettings.Current.UiScale + step);

    /// <summary>Makes everything in the window bigger or smaller, like zoom in a browser (Settings → General, Ctrl + / −).</summary>
    public void SetZoom(double scale)
    {
        AppSettings.Current.UiScale = Math.Round(Math.Clamp(scale, MinZoom, MaxZoom), 2);
        AppSettings.Current.Save();
        ApplyZoom();
        ZoomChanged?.Invoke();
    }

    internal void ApplyZoom()
    {
        double z = Math.Clamp(AppSettings.Current.UiScale, MinZoom, MaxZoom);
        Root.LayoutTransform = Math.Abs(z - 1) < 0.01 ? null : new System.Windows.Media.ScaleTransform(z, z);
        // text stays sharp when scaled
        System.Windows.Media.TextOptions.SetTextFormattingMode(Root, Math.Abs(z - 1) < 0.01 ? System.Windows.Media.TextFormattingMode.Ideal : System.Windows.Media.TextFormattingMode.Display);
    }

    internal void FocusSearch()
    {
        if (SearchArea.Visibility != Visibility.Visible) SetPane(true, save: false);
        SearchBox.Focus(); SearchBox.SelectAll();
    }

    // ---------- menu ----------

    /// <summary>The panel holding the page buttons (a wrap panel for the top-tabs menu).</summary>
    private Panel NavPanel => _navPanel ?? Nav;
    private Panel? _navPanel;
    private IEnumerable<RadioButton> NavButtons => NavPanel.Children.OfType<RadioButton>().Concat(NavFooter.Children.OfType<RadioButton>());

    // ---------- menu pane (open = icons + names, closed = compact sidebar) ----------

    private bool _paneOpen;

    private bool HasPane => SkinService.Current.Nav is SkinService.NavKind.Sidebar or SkinService.NavKind.Rail;

    private void PaneBtn_Click(object sender, RoutedEventArgs e) => TogglePane();
    private void FocusSearchIcon(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        e.Handled = true;
        SearchBox.Focus();
    }
    private void SearchIcon_Click(object sender, RoutedEventArgs e) => FocusSearch();
    private void TogglePane() => SetPane(!_paneOpen);
    private Button? _expandBtn;
    /// <summary>The » "Expand menu" button at the bottom of the folded menu (made on first use).</summary>
    private Button ExpandButton()
    {
        if (_expandBtn != null) return _expandBtn;
        _expandBtn = new Button { Content = "\uE76C", ToolTip = "Expand menu (Ctrl+B)", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 14), Visibility = Visibility.Collapsed };
        _expandBtn.SetResourceReference(StyleProperty, "RailIconButton");
        System.Windows.Automation.AutomationProperties.SetName(_expandBtn, "Expand menu");
        _expandBtn.Click += (_, _) => SetPane(true);
        DockPanel.SetDock(_expandBtn, Dock.Bottom);
        SideDock.Children.Insert(Math.Max(0, SideDock.Children.IndexOf(NavScroll)), _expandBtn);
        return _expandBtn;
    }
    /// <summary>For the screen capture: whether the side menu is open, and a way to fold/unfold it without saving the choice.</summary>
    internal bool PaneOpen => _paneOpen;
    internal bool CanFoldPane => HasPane;
    internal void SetPaneForCapture(bool open) => SetPane(open, save: false, animate: false);

    private void SetPane(bool open, bool save = true, bool animate = true)
    {
        if (!HasPane) return;
        var skin = SkinService.Current;
        bool rail = skin.Nav == SkinService.NavKind.Rail;
        _paneOpen = open;
        if (save) { AppSettings.Current.NavPaneOpen[skin.Name] = open; AppSettings.Current.Save(); }

        foreach (var rb in NavButtons)
        {
            // folded: icons only, the page name as the tool tip (the settings gear keeps its own box)
            if (rb != SettingsNav) rb.SetResourceReference(StyleProperty, open ? "NavButton" : "NavIcon");
            else rb.SetResourceReference(StyleProperty, open ? "NavButton" : "NavRail");
            rb.ToolTip = rb==SettingsNav?"Settings":open ? null : rb.Content;
            Helpers.NavIcons.Apply(rb);
        }
        foreach (var t in NavPanel.Children.OfType<TextBlock>()) t.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        UpdateGroups();
        // icon rail: no scroll bar over the icons (the wheel still scrolls on small screens)
        NavScroll.VerticalScrollBarVisibility = open ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
        // sidebar skins keep brand + search in the pane; the rail keeps them in the header bar
        if (!rail)
        {
            BrandText.Visibility = AdminText.Visibility = SearchArea.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            SearchIconBtn.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        }
        SearchRow.HorizontalAlignment=open?HorizontalAlignment.Stretch:HorizontalAlignment.Center;
        SideTop.Margin = open ? new Thickness(18, 16, 14, 10) : new Thickness(0, 16, 0, 12);
        Brand.HorizontalAlignment = open ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        ((FrameworkElement)Brand.Children[0]).Margin = open ? new Thickness(0, 0, 10, 0) : new Thickness(0);
        PaneBtn.HorizontalAlignment = open ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        PaneBtn.Margin = open ? new Thickness(-6, -6, 0, 8) : new Thickness(0, -6, 0, 8);
        PaneBtn.ToolTip = open ? "Fold the menu to icons (Ctrl+B)" : "Expand menu (Ctrl+B)";
        // folded: the top button becomes a » chevron, and a second one sits at the bottom of the rail
        PaneBtn.Content = open ? "\uE700" : "\uE76C";
        System.Windows.Automation.AutomationProperties.SetName(PaneBtn, open ? "Fold menu" : "Expand menu");
        ExpandButton().Visibility = open ? Visibility.Collapsed : Visibility.Visible;

        double to = open ? (rail ? 250 : 264) : 132;
        Dispatcher.BeginInvoke(FitNav, System.Windows.Threading.DispatcherPriority.Loaded);
        if (!animate || !Helpers.Motion.Enabled) { SideBar.BeginAnimation(WidthProperty, null); SideBar.Width = to; return; }
        var a = new System.Windows.Media.Animation.DoubleAnimation(SideBar.ActualWidth > 0 ? SideBar.ActualWidth : SideBar.Width, to, TimeSpan.FromMilliseconds(160))
        { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
        a.Completed += (_, _) => { SideBar.BeginAnimation(WidthProperty, null); SideBar.Width = to; };
        SideBar.BeginAnimation(WidthProperty, a);
    }

    // ---------- skin shell ----------

    private static void Detach(FrameworkElement e)
    {
        switch (e.Parent)
        {
            case Panel p: p.Children.Remove(e); break;
            case Decorator d: d.Child = null; break;
            case ContentControl c: c.Content = null; break;
        }
    }

    /// <summary>Moves the brand, search box and page menu into the arrangement the skin asks for.</summary>
    private void ApplySkinShell()
    {
        var skin = SkinService.Current;
        Background = SkinService.WindowBackground;
        // the header areas move the window too
        TopBar.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource is not System.Windows.Controls.Primitives.TextBoxBase) Drag_MouseDown(s, e); };
        SideTop.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource is not System.Windows.Controls.Primitives.TextBoxBase) Drag_MouseDown(s, e); };
        TopHead.Margin = new Thickness(0, 0, 140, 0); // room for minimise / maximise / close
        TopHead.Background = System.Windows.Media.Brushes.Transparent;
        BrandName.Text = SkinService.Case("FusionDeck");
        string navStyle = skin.Nav switch
        {
            SkinService.NavKind.Rail => "NavRail",
            SkinService.NavKind.Top => "NavTop",
            SkinService.NavKind.Dock => "NavDock",
            SkinService.NavKind.Text => "NavText",
            _ => "NavButton",
        };
        foreach (var rb in NavButtons)
        {
            rb.SetResourceReference(StyleProperty, navStyle);
            if (skin.Nav == SkinService.NavKind.Rail) rb.ToolTip = rb.Content;
            Helpers.NavIcons.Apply(rb);
        }
        if (skin.Window != null) SideBar.Background = System.Windows.Media.Brushes.Transparent;
        // menu section titles only fit the wide menus (sidebar and text)
        if (skin.Nav is not (SkinService.NavKind.Sidebar or SkinService.NavKind.Text))
            foreach (var t in NavPanel.Children.OfType<TextBlock>()) t.Visibility = Visibility.Collapsed;
        foreach (var t in NavPanel.Children.OfType<TextBlock>()) t.Text = SkinService.Case(t.Text);

        switch (skin.Nav)
        {
            case SkinService.NavKind.Text:
                SideBar.Width = 264;
                break;

            case SkinService.NavKind.Rail:
                // narrow icon strip on the left; brand name and search move to a slim header bar
                SideBar.Width = 132;
                SideBar.SetResourceReference(Border.BackgroundProperty, "RailBrush");
                BrandText.Visibility = Visibility.Collapsed;
                AdminText.Visibility = Visibility.Collapsed;
                SideTop.Margin = new Thickness(0, 16, 0, 12);
                Brand.HorizontalAlignment = HorizontalAlignment.Center;
                ((FrameworkElement)Brand.Children[0]).Margin = new Thickness(0);
                Detach(SearchArea);
                Detach(NavFooter);DockPanel.SetDock(NavFooter,Dock.Right);NavFooter.Margin=new Thickness(6,0,0,0);TopHead.Children.Add(NavFooter);
                var title = new TextBlock { Text = SkinService.Case("FusionDeck"), FontSize = 16, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(title, Dock.Left);
                TopHead.Children.Add(title);
                PlaceSearch();
                TopBar.Visibility = Visibility.Visible;
                if (skin.Window != null) TopBar.Background = System.Windows.Media.Brushes.Transparent;
                NavScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
                DragStrip.Visibility = Visibility.Collapsed;
                Workspace.Margin = new Thickness(30, 18, 20, 12);
                break;

            case SkinService.NavKind.Top:
            case SkinService.NavKind.Dock:
                // no sidebar: brand + search in a header, the page menu runs sideways (top tabs or a floating dock)
                SideBar.Visibility = Visibility.Collapsed;
                Grid.SetColumn(TopBar, 0); Grid.SetColumnSpan(TopBar, 2);
                Grid.SetColumn(Workspace, 0); Grid.SetColumnSpan(Workspace, 2);
                Grid.SetColumn(DockBar, 0); Grid.SetColumnSpan(DockBar, 2);
                Detach(Brand); Detach(SearchArea); Detach(NavScroll);
                DockPanel.SetDock(Brand, Dock.Left);
                TopHead.Children.Add(Brand);
                PlaceSearch();
                Nav.Orientation = Orientation.Horizontal;
                NavScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                NavScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
                // Settings: a gear in the header, next to the search box, so it is never scrolled out of sight
                Detach(NavFooter);
                NavFooterLine.Visibility = Visibility.Collapsed;
                NavFooter.Orientation = Orientation.Horizontal;
                NavFooter.Margin = new Thickness(8, 0, 0, 0);
                NavFooter.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(NavFooter, Dock.Right);
                TopHead.Children.Add(NavFooter);
                SettingsNav.SetResourceReference(StyleProperty, "NavRail");
                SettingsNav.ToolTip = "Settings";
                Helpers.NavIcons.Apply(SettingsNav);
                if (skin.Nav == SkinService.NavKind.Top)
                {   // top tabs wrap onto a second line instead of running off the window
                    var wrap = new WrapPanel();
                    foreach (var c in Nav.Children.OfType<UIElement>().ToList()) { Nav.Children.Remove(c); wrap.Children.Add(c); }
                    NavScroll.Content = wrap;
                    NavScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                    _navPanel = wrap;
                }
                TopBar.Visibility = Visibility.Visible;
                if (skin.Window != null) TopBar.Background = System.Windows.Media.Brushes.Transparent;
                DragStrip.Visibility = Visibility.Collapsed;
                if (skin.Nav == SkinService.NavKind.Top)
                {
                    TopNavHost.Content = NavScroll;
                    TopNavHost.Visibility = Visibility.Visible;
                    Workspace.Margin = new Thickness(32, 20, 20, 12);
                }
                else
                {
                    DockBar.Child = NavScroll;
                    DockBar.Visibility = Visibility.Visible;
                    TopBar.BorderThickness = new Thickness(0);
                    Workspace.Margin = new Thickness(32, 14, 20, 4);
                }
                break;
        }

        if (HasPane)
        {
            PaneBtn.Visibility = Visibility.Visible;
            bool open = AppSettings.Current.NavPaneOpen.TryGetValue(skin.Name, out var o) ? o : skin.Nav == SkinService.NavKind.Sidebar;
            SetPane(open, save: false, animate: false);
        }
    }

    // ---------- own title bar ----------

    private void Drag_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { Max_Click(sender, e); return; }
        try { DragMove(); } catch (InvalidOperationException) { }
    }

    private void SimpleClick(object sender, RoutedEventArgs e) => (Application.Current as App)?.ShowSimpleWindow();
    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if(WindowState==WindowState.Minimized)return;
        Controls.LightWave.PauseForLayout();
        PageHost.BeginAnimation(OpacityProperty,null);
        PageHost.RenderTransform=System.Windows.Media.Transform.Identity;
        bool max = WindowState == WindowState.Maximized;
        // a borderless maximised window hangs a few pixels off each screen edge – pad it back in
        var f = SystemParameters.WindowResizeBorderThickness;
        Root.Margin = max ? new Thickness(f.Left + 4, f.Top + 4, f.Right + 4, f.Bottom + 4) : new Thickness(0);
        MaxBtn.Content = max ? "\uE923" : "\uE922";
        MaxBtn.ToolTip = max ? "Restore" : "Maximise";
    }

    private void PlaceSearch()
    {
        SearchArea.Margin = new Thickness(12, 0, 0, 0);
        SearchArea.Width = 300;
        SearchArea.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(SearchArea, Dock.Right);
        TopHead.Children.Add(SearchArea);
    }

    // a sideways menu (top tabs / dock) scrolls with the mouse wheel
    private void NavScroll_Wheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (NavPanel is not StackPanel { Orientation: Orientation.Horizontal }) return;
        NavScroll.ScrollToHorizontalOffset(NavScroll.HorizontalOffset - e.Delta / 2.0);
        e.Handled = true;
    }

    // ---------- global search ----------

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var hits = FeatureIndex.Search(SearchBox.Text);
        SearchResults.ItemsSource = hits;
        if (hits.Count > 0) SearchResults.SelectedIndex = 0;
        SearchPopup.IsOpen = hits.Count > 0;
    }

    private void Search_Key(object sender, System.Windows.Input.KeyEventArgs e)
    {
        int n = SearchResults.Items.Count;
        switch (e.Key)
        {
            case System.Windows.Input.Key.Down when n > 0: SearchResults.SelectedIndex = (SearchResults.SelectedIndex + 1) % n; e.Handled = true; break;
            case System.Windows.Input.Key.Up when n > 0: SearchResults.SelectedIndex = (SearchResults.SelectedIndex - 1 + n) % n; e.Handled = true; break;
            case System.Windows.Input.Key.Enter when SearchResults.SelectedItem is Feature f: Open(f); e.Handled = true; break;
            case System.Windows.Input.Key.Escape: SearchBox.Clear(); SearchPopup.IsOpen = false; e.Handled = true; break;
        }
        if (SearchResults.SelectedItem != null) SearchResults.ScrollIntoView(SearchResults.SelectedItem);
    }

    private void Search_LostFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is DependencyObject d && SearchPopup.Child is { } c && (c.IsAncestorOf(d))) return;
    }

    private void SearchResults_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<System.Windows.Controls.Primitives.ButtonBase>(d) != null) return; // the pin button
        if (FindParent<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is Feature f) Open(f);
    }

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T) d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not Feature f) return;
        FeatureIndex.TogglePin(f);
        var keep = SearchResults.SelectedIndex;
        SearchResults.Items.Refresh();
        SearchResults.SelectedIndex = keep;
    }

    private void Open(Feature f)
    {
        SearchPopup.IsOpen = false;
        SearchBox.Clear();
        Helpers.Jump.To(f);
    }

    private void OnVaultToggled()
    {
        _pages.Remove("protect");if(showing=="protect")Show("protect");
        ApplyVaultMenu();
        if (!AppSettings.Current.VaultMenuVisible && PageHost.Content is VaultView or PasswordsView) Navigate("dashboard");
    }

    private readonly HashSet<TextBlock> folded=new();
    private void GroupKey(object sender,System.Windows.Input.KeyEventArgs e)
    {
        if(e.Key is System.Windows.Input.Key.Space or System.Windows.Input.Key.Enter)
        {ToggleGroup((TextBlock)sender);e.Handled=true;}
    }
    private void GroupClick(object sender,System.Windows.Input.MouseButtonEventArgs e)
    {ToggleGroup((TextBlock)sender);e.Handled=true;}
    private void ToggleGroup(TextBlock heading)
    {
        if(!folded.Remove(heading))folded.Add(heading);
        UpdateGroups();
    }
    private void ApplyVaultMenu()=>UpdateGroups();
    private void UpdateGroups(string? reveal=null)
    {
        if(CompactNavigation())return;
        TextBlock? section=null;
        foreach(var child in NavPanel.Children)
        {
            if(child is TextBlock h) {section=h;continue;}
            if(child is RadioButton b && (string)b.Tag==reveal && section!=null)folded.Remove(section);
        }
        section=null;
        foreach(var child in NavPanel.Children)
        {
            if(child is TextBlock h)
            {
                section=h;
                h.Tag??=h.Text;
                h.Text=(folded.Contains(h)?"▸  ":"▾  ")+h.Tag;
                continue;
            }
            if(child is not RadioButton b)continue;
            bool hidden=(b==VaultNav || b==PasswordsNav) && !AppSettings.Current.VaultMenuVisible;
            bool closed=HasPane && _paneOpen && section!=null && folded.Contains(section);
            b.Visibility=hidden || closed ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag } || PageHost == null) return;
        var button=(RadioButton)sender;
        if(PCOptimizer.Helpers.Motion.Enabled && button.Template?.FindName("glyph",button) is TextBlock glyph)
        {
            var scale=new System.Windows.Media.ScaleTransform();
            glyph.RenderTransformOrigin=new System.Windows.Point(.5,.5);
            glyph.RenderTransform=scale;
            var pulse=new System.Windows.Media.Animation.DoubleAnimation(1,1.16,TimeSpan.FromMilliseconds(115))
                { AutoReverse=true, FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop };
            scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty,pulse);
            scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty,pulse);
        }
        Show(tag);
    }

    /// <summary>Switches page and highlights the matching menu entry.</summary>
    /// <summary>Tags of the pages in the menu that are shown on this PC (for the design check).</summary>
    public IEnumerable<string> PageTags() => NavButtons.Where(b => b.Visibility == Visibility.Visible).Select(b => (string)b.Tag);
    public string? CurrentTag => NavButtons.FirstOrDefault(b => b.IsChecked == true)?.Tag as string;
    public DependencyObject? PageRoot => PageHost.Content as DependencyObject;

    public void Navigate(string tag)
    {
        if(tag=="studio")foreach(var item in NavButtons)item.IsChecked=false;
        var button = NavButtons.FirstOrDefault(b => (string)b.Tag == tag);
        if (button != null && button.IsChecked != true) button.IsChecked = true; // raises Nav_Checked → Show
        else Show(tag);
    }

    /// <summary>After a reset: rebuild the page (or every page) so it shows the new values.</summary>
    public void ReloadPages(string? tag)
    {
        var current = _pages.FirstOrDefault(kv => kv.Value == PageHost.Content).Key ?? "dashboard";
        if (tag == null) _pages.Clear(); else _pages.Remove(tag);
        PageHost.Content = null;
        if(currentTool is {} active)OpenEntry(parent,active);
            else Show(current);
    }

    private void Show(string tag)
    {
        HideDrawer();UpdateGroups(tag);
        TrackPage(tag);UpdateBack(tag);BackCaption();
        if (!_pages.TryGetValue(tag, out var page))
        {
            page = tag switch
            {
                _ when ToolkitView.Pages.ContainsKey(tag) => new ToolkitView(tag,openingTool?.Tab),
                "studio" => new AppearanceView(),
                _ when Sections.ContainsKey(tag)=>SectionPage(tag),
                "cleaner" => new CleanerView(),
                "startup" => new StartupView(),
                "privacy" => new PrivacyView(),
                "tools" => new ToolsView(),
                "sysinfo" => new SystemInfoView(),
                "performance" => new PerformanceView(),
                "thermal" => new ThermalView(),
                "asus" => new AsusView(),
                "network" => new NetworkView(),
                "torvpn" => new TorVpnView(),
                "firewall" => new FirewallView(),
                "vault" => new VaultView(),
                "passwords" => new PasswordsView(),
                "log" => new LogView(),
                "selftest" => new SelfTestView(),
                "settings" => new SettingsView(),
                "insights" => new InsightsView(),
                _ => new DashboardView(),
            };
            _pages[tag] = page;
        }
        if(page is ToolkitView focused)focused.FocusTool(openingTool?.Label);
        if(page.FindName("FeatureTabs") is FrameworkElement tabs)
            tabs.Visibility=openingTool?.Tab==null?Visibility.Visible:Visibility.Collapsed;
        if(page.FindName("ToolPageHeading") is PCOptimizer.Controls.PageHeader heading)
            {
                heading.Title=openingTool?.Label??(string)heading.Tag;
                heading.Uid=heading.Uid.Length==0?heading.Glyph:heading.Uid;
                heading.Glyph=openingTool?.Glyph??heading.Uid;
                foreach(var reset in heading.Resets)
                    reset.Visibility=openingTool==null?Visibility.Visible:Visibility.Collapsed;
            }
        Helpers.ToolSelection.Mount(page);
        PageHost.Content = page;
        if(page is ThermalView thermal)thermal.UpdateMode();
        if(page is ToolkitView toolkit)toolkit.UpdateMode();
        PCOptimizer.Helpers.Motion.Enter(PageHost);
        PCOptimizer.Helpers.Motion.Stagger(page);
        if (page is VaultView v) v.Refresh();
        if (page is PasswordsView pv) pv.Refresh();
        ShellAfterShow(tag,page);
    }
}
