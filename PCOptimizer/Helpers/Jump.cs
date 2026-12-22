using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PCOptimizer.Services;

namespace PCOptimizer.Helpers;

/// <summary>Opens a feature found by the global search: switches page, picks the tab, unfolds its section and highlights the option.</summary>
public static class Jump
{
    public static void To(Feature f)
    {
        // not Application.MainWindow: that is whichever window opened first (often the gadget)
        var mw = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
        if (mw == null) return;
        if (!mw.IsVisible) { App.Instance.ShowMainWindow(); if (!mw.IsVisible) return; }
        if (mw.WindowState == WindowState.Minimized) mw.WindowState = WindowState.Normal;
        mw.Activate();
        if(f.Route is {} route){mw.OpenEntry(route.Group,route.Tool);return;}
        mw.Navigate(f.Page);
        var page = mw.PageHost.Content as DependencyObject;
        if (page == null) return;
        if(page is Views.DashboardView home){
            int index=Array.IndexOf(new[]{"Why is my PC slow right now?","Bag mode & quiet hours","Before & after","Mood ring"},f.Title);
            if(index>=0){home.OpenInsight(index);return;}
        }
        Within(page,f);
    }
    internal static void Within(DependencyObject page,Feature f){
        if(f.Anchor is {} option && ToolSelection.For(page)?.Select(option)==true)return;
        var mw=page;
        if (f.Tab != null && FindTab(page, f.Tab) is RadioButton tab) tab.IsChecked = true;
        if (f.Anchor == null) return;
        // after the tab switch has laid out
        mw.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (FindByText(page, f.Anchor) is not FrameworkElement target) return;
            for (DependencyObject? p = target; p != null; p = LogicalTreeHelper.GetParent(p) ?? (p is Visual ? VisualTreeHelper.GetParent(p) : null))
                if (p is Expander ex) ex.IsExpanded = true;
            mw.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                target.UpdateLayout();
                ScrollViewer? host=null;
                for(DependencyObject? p=target;p!=null;p=VisualTreeHelper.GetParent(p)){
                    if(p is ScrollViewer scroll && scroll.ScrollableHeight>0){host=scroll;break;}
                }
                if(host!=null && !host.CanContentScroll){
                    var y=target.TransformToAncestor(host).Transform(new Point()).Y;
                    host.ScrollToVerticalOffset(Math.Max(0,host.VerticalOffset+y-12));
                }else target.BringIntoView();
                Flash(target);
                if (target is Control c && c.Focusable) c.Focus();
            });
        });
    }

    /// <summary>The first heading, tab, button or tick box whose text is exactly <paramref name="text"/> (visible or not).</summary>
    internal static DependencyObject? FindByText(DependencyObject root, string text)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        var seen = new HashSet<DependencyObject>();
        while (queue.Count > 0)
        {
            var d = queue.Dequeue();
            // The page heading is renamed to the opened tool, so it can share a tab's text: never match it.
            if (!seen.Add(d)||d is PCOptimizer.Controls.Shortcuts or PCOptimizer.Controls.PageHeader or Button {Tag:MainWindow.LaunchItem}) continue;
            if(d is FrameworkElement {Tag:string tag} && tag=="Jump:"+text)return d;
            switch (d)
            {
                case TextBlock tb when string.Equals(tb.Text,text,StringComparison.OrdinalIgnoreCase): return tb;
                case ContentControl cc when cc.Content is string s && string.Equals(s,text,StringComparison.OrdinalIgnoreCase) && d is ButtonBase or HeaderedContentControl: return d;
                case HeaderedContentControl hc when hc.Header is string h && h == text: return d;
            }
            foreach (var child in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) queue.Enqueue(child);
        }
        return null;
    }

    /// <summary>The tab (radio button) whose caption is exactly <paramref name="text"/>, ignoring headings and labels with the same words.</summary>
    internal static RadioButton? FindTab(DependencyObject root, string text)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        var seen = new HashSet<DependencyObject>();
        while (queue.Count > 0)
        {
            var d = queue.Dequeue();
            if (!seen.Add(d)) continue;
            if (d is RadioButton { Content: string s } rb && string.Equals(s, text, StringComparison.OrdinalIgnoreCase)) return rb;
            foreach (var child in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) queue.Enqueue(child);
        }
        return null;
    }

    private static void Flash(FrameworkElement el)
    {
        var accent = (Application.Current.TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? Colors.DodgerBlue;
        var glow = new System.Windows.Media.Effects.DropShadowEffect { Color = accent, BlurRadius = 18, ShadowDepth = 0, Opacity = 0 };
        var old = el.Effect;
        el.Effect = glow;
        var anim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(350)) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(3) };
        anim.Completed += (_, _) => el.Effect = old;
        glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, anim);
    }
}
