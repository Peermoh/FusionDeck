namespace PCOptimizer.Services;

/// <summary>Fan-curve rules that keep a hand-made curve from overheating the laptop.</summary>
public static class FanCurve
{
    public static readonly int[] DefaultTemps = { 30, 40, 50, 60, 70, 80, 90, 100 };
    public static readonly int[] DefaultCpuSpeeds = { 10, 20, 30, 45, 60, 75, 100, 100 };
    public static readonly int[] DefaultGpuSpeeds = { 10, 20, 30, 45, 60, 75, 100, 100 };

    public static int[] Default(bool gpu) => DefaultTemps.Concat(gpu ? DefaultGpuSpeeds : DefaultCpuSpeeds).ToArray();

    public static bool LooksValid(int[] c)
    {
        if (c.Length != 16) return false;
        for (int i = 0; i < 8; i++)
        {
            if (c[i] < 20 || c[i] > 110 || c[8 + i] > 100) return false;
            if (i > 0 && c[i] <= c[i - 1]) return false;
        }
        return true;
    }

    /// <summary>Minimum fan % allowed at a temperature.</summary>
    public static int Floor(int temp) => temp >= 90 ? 100 : temp >= 80 ? 60 : temp >= 70 ? 40 : 0;

    /// <summary>Fixes a curve so it is always safe. Returns the fixed curve and a list of what was changed.</summary>
    public static (int[] curve, List<string> changes) MakeSafe(int[] input)
    {
        var c = (int[])input.Clone();
        var changes = new List<string>();
        var temps = c[..8].Select(t => Math.Clamp(t, 20, 105)).ToArray();
        for (int i = 1; i < 8; i++) temps[i] = Math.Max(temps[i], temps[i - 1] + 1);   // strictly rising…
        temps[7] = Math.Min(temps[7], 105);
        for (int i = 6; i >= 0; i--) temps[i] = Math.Min(temps[i], temps[i + 1] - 1);  // …and still within 105 °C
        for (int i = 0; i < 8; i++)
        {
            if (temps[i] != c[i]) changes.Add($"point {i + 1}: temperature {c[i]}→{temps[i]} °C");
            c[i] = temps[i];
        }
        int prev = 0;
        for (int i = 0; i < 8; i++)
        {
            int s = Math.Clamp(c[8 + i], 0, 100);
            s = Math.Max(s, prev);            // never slow down as it gets hotter
            s = Math.Max(s, Floor(c[i]));     // safety floor
            if (i == 7) s = Math.Max(s, 80);  // beyond the last point the fan stays at this speed
            if (s != c[8 + i]) changes.Add($"point {i + 1} ({c[i]} °C): fan {c[8 + i]}→{s} %");
            c[8 + i] = s; prev = s;
        }
        return (c, changes);
    }

    /// <summary>Graph drag: moves point i keeping the curve safe – temperatures stay in order between
    /// neighbours (20–105 °C), speed stays at or above the safety minimum, later points are pushed up and
    /// earlier points pushed down so speed never drops as it gets hotter.</summary>
    public static void MovePoint(int[] c, int i, int t, int s)
    {
        int lo = i == 0 ? 20 : c[i - 1] + 1;
        int hi = i == 7 ? 105 : c[i + 1] - 1;
        t = Math.Clamp(t, lo, Math.Max(lo, hi));
        s = Math.Clamp(s, 0, 100);
        s = Math.Max(s, Floor(t));
        if (i == 7) s = Math.Max(s, 80);
        c[i] = t; c[8 + i] = s;
        for (int j = i + 1; j < 8; j++) c[8 + j] = Math.Max(c[8 + j], s);
        for (int j = 0; j < i; j++) c[8 + j] = Math.Min(c[8 + j], s);
    }

    /// <summary>Fan % for a temperature on a (safe) curve: flat before the first point, straight lines
    /// between points, flat after the last. Never below the safety minimum for that temperature.</summary>
    public static int SpeedAt(int[] c, double temp)
    {
        int v;
        if (temp <= c[0]) v = c[8];
        else if (temp >= c[7]) v = c[15];
        else
        {
            int i = 0;
            while (i < 6 && temp > c[i + 1]) i++;
            double f = (temp - c[i]) / Math.Max(1, c[i + 1] - c[i]);
            v = (int)Math.Ceiling(c[8 + i] + f * (c[9 + i] - c[8 + i]));
        }
        return Math.Clamp(Math.Max(v, Floor((int)Math.Floor(temp))), 0, 100);
    }
}
