using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace PCOptimizer.Services;
public static class DeviceTools
{
    public static readonly int[] Timeouts = {0,30,60,300};
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    private static DispatcherTimer? timer;
    private static int restore;
    public static string Conflict()
    {
        foreach (var name in new[]{"GHelper","G-Helper","ArmouryCrate","ArmouryCrateService","AsusSmartDisplayControl"})
        {
            using var p = Process.GetProcessesByName(name).FirstOrDefault();
            if (p != null) return $"{name} is running. Use only one utility for automatic display and keyboard changes.";
        }
        return "";
    }
    public static string Keyboard(int level)
    {
        if (!AsusControl.HasKeyboard || level is < 0 or > 3) return "Keyboard control unavailable.";
        restore = 0;
        AsusControl.SetKeyboard(level);
        return AsusControl.KeyboardLevel == level ? $"Backlight level {level}" : "Firmware did not confirm the new level.";
    }
    public static void RestoreLight()
    {
        if (restore > 0 && AsusControl.KeyboardLevel == 0)
            AsusAcpi.Instance?.Set(AsusControl.KbdBacklight, 0x80 | restore);
        restore = 0;
    }
    public static void ConfigureIdle()
    {
        timer?.Stop();
        RestoreLight();
        if (AppSettings.Current.KeyboardIdleSeconds <= 0 || !AsusControl.HasKeyboard) return;
        timer ??= new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_,_) => {
            var info = new LastInput { Size = 8 };
            if (!GetLastInputInfo(ref info)) return;
            var idle = unchecked((uint)Environment.TickCount - info.Time);
            if (idle < AppSettings.Current.KeyboardIdleSeconds * 1000) { RestoreLight(); return; }
            if (restore != 0) return;
            restore = AsusControl.KeyboardLevel;
            if (restore > 0) AsusAcpi.Instance?.Set(AsusControl.KbdBacklight, 0x80);
        }, System.Windows.Application.Current.Dispatcher);
        timer.Start();
    }
}

