using System.Windows;
using System.Windows.Threading;

namespace PCOptimizer;

// Only for presentation. Safety checks, capture and user jobs own their own lifetimes.
internal static class DisplayTimer
{
    internal static Action Bind(FrameworkElement view, DispatcherTimer timer, Func<bool>? enabled = null)
    {
        Window? host = null;
        void Sync()
        {
            timer.IsEnabled = view.IsLoaded && view.IsVisible &&
                host is { IsVisible: true, WindowState: not WindowState.Minimized } &&
                (enabled?.Invoke() ?? true);
        }
        void Changed(object? sender, EventArgs e) => Sync();
        void Connect()
        {
            if (host != null) host.StateChanged -= Changed;
            host = Window.GetWindow(view);
            if (host != null) host.StateChanged += Changed;
            Sync();
        }
        view.Loaded += (_, _) => Connect();
        view.Unloaded += (_, _) =>
        {
            timer.Stop();
            if (host != null) host.StateChanged -= Changed;
            host = null;
        };
        view.IsVisibleChanged += (_, _) => Sync();
        if (view.IsLoaded) Connect();
        return Sync;
    }
}
