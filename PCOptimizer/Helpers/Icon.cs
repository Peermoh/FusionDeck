using System.Windows;

namespace PCOptimizer.Helpers;

/// <summary>Attached "Icon.Glyph" (a Segoe Fluent / MDL2 Assets character) shown by the nav and button templates.</summary>
public static class Icon
{
    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.RegisterAttached("Glyph", typeof(string), typeof(Icon), new FrameworkPropertyMetadata(null));
    public static string? GetGlyph(DependencyObject o) => (string?)o.GetValue(GlyphProperty);
    public static void SetGlyph(DependencyObject o, string? v) => o.SetValue(GlyphProperty, v);
}
