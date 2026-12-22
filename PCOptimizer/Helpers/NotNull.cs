using System.Globalization;
using System.Windows.Data;

namespace PCOptimizer.Helpers;

/// <summary>True when the bound value is set – e.g. a "… selected" button is enabled only while something is selected.</summary>
public sealed class NotNull : IValueConverter
{
    public static readonly NotNull Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value != null;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
