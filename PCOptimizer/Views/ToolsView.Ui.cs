using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace PCOptimizer.Views;

/// <summary>True when a size in bytes (long) is at least ConverterParameter bytes – drives the "worth a look" pills.</summary>
public sealed class AtLeastBytes : IValueConverter
{
    public static readonly AtLeastBytes Instance = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is long n && long.TryParse(parameter as string, out var min) && n >= min;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>True when a file date is more than a year ago (unknown dates are false).</summary>
public sealed class OverAYear : IValueConverter
{
    public static readonly OverAYear Instance = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DateTime d && d.Year >= 1990 && (d.Kind == DateTimeKind.Utc ? d.ToLocalTime() : d) < DateTime.Now.AddYears(-1);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>
/// Clickable column titles: each header Button carries its sort key in Tag and its title in Content.
/// The active one gets ▲ (ascending) or ▼ (descending) and the accent colour.
/// </summary>
internal sealed class SortHeads
{
    private readonly Button[] _heads;
    private readonly Dictionary<Button, string> _titles = new();
    public string Key { get; private set; }
    public bool Descending { get; private set; }

    public SortHeads(string key, bool descending, params Button[] heads)
    {
        _heads = heads;
        foreach (var h in heads) _titles[h] = h.Content as string ?? "";
        Key = key; Descending = descending;
        Paint();
    }

    /// <summary>A header was clicked: same column flips the direction, a new column starts with its natural direction.</summary>
    public void Click(object sender, bool firstDescending = false)
    {
        if (sender is not Button { Tag: string key }) return;
        if (key == Key) Descending = !Descending;
        else { Key = key; Descending = firstDescending; }
        Paint();
    }

    public void Set(string key, bool descending) { Key = key; Descending = descending; Paint(); }

    private void Paint()
    {
        foreach (var h in _heads)
        {
            bool on = (h.Tag as string) == Key;
            h.Content = _titles[h] + (on ? (Descending ? "  ▼" : "  ▲") : "");
            if (on) h.SetResourceReference(Control.ForegroundProperty, "AccentLightBrush");
            else h.SetResourceReference(Control.ForegroundProperty, "SubTextBrush");
            System.Windows.Automation.AutomationProperties.SetName(h, $"Sort by {_titles[h].ToLowerInvariant()}" + (on ? (Descending ? ", descending" : ", ascending") : ""));
            h.ToolTip = on ? (Descending ? "Sorted high to low / Z to A – click to reverse" : "Sorted low to high / A to Z – click to reverse") : "Click to sort by this column";
        }
    }

    public IEnumerable<T> Apply<T, TKey>(IEnumerable<T> items, Func<T, TKey> key, IComparer<TKey>? cmp = null) =>
        Descending ? items.OrderByDescending(key, cmp) : items.OrderBy(key, cmp);
}
