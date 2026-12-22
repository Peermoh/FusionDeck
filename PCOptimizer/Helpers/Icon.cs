using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Globalization;
using System.Windows.Data;

namespace PCOptimizer.Helpers;

/// <summary>Attached "Icon.Glyph" (a Segoe Fluent / MDL2 Assets character) shown by the nav and button templates.</summary>
public static class Icon
{
    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.RegisterAttached("Glyph", typeof(string), typeof(Icon), new FrameworkPropertyMetadata(null));
    public static string? GetGlyph(DependencyObject o) => (string?)o.GetValue(GlyphProperty);
    public static void SetGlyph(DependencyObject o, string? v) => o.SetValue(GlyphProperty, v);

    public static readonly DependencyProperty SectionProperty=DependencyProperty.RegisterAttached(
        "Section",typeof(bool),typeof(Icon),new PropertyMetadata(false,(o,e)=>{
            if(o is not TextBlock text)return;
            text.Loaded-=Decorate;
            if((bool)e.NewValue){
                text.Loaded+=Decorate;
                if(!string.IsNullOrWhiteSpace(text.Text))Decorate(text,new RoutedEventArgs());
            }
        }));
    public static bool GetSection(DependencyObject o)=>(bool)o.GetValue(SectionProperty);
    public static void SetSection(DependencyObject o,bool value)=>o.SetValue(SectionProperty,value);
    static void Decorate(object sender,RoutedEventArgs e){
        var label=(TextBlock)sender;
        if(label.Tag is "Jump:Live app traffic" or "Jump:App bandwidth" or "Jump:Download with a speed limit")return;
        if(label.TryFindResource("IconFont") is not FontFamily font ||label.TryFindResource("AccentLightBrush") is not Brush accent)return;
        var glyph=new FormattedText(SectionGlyph.For(label.Text),CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
            new Typeface(font,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal),17,accent,VisualTreeHelper.GetDpi(label).PixelsPerDip);
        var drawing=new GeometryDrawing(accent,null,glyph.BuildGeometry(new Point()));
        label.Background=new DrawingBrush(drawing){Stretch=Stretch.Uniform,ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,3,17,17)};
        label.Padding=new Thickness(25,0,0,0);
    }
}
public sealed class SectionGlyph:IValueConverter
{
    static readonly (string word,string glyph)[] Icons=[
        ("everyday","\uE80F"),("expert","\uE9E9"),("full report","\uE9F9"),("cloud","\uE753"),("where backups","\uE753"),
        ("game history","\uE81C"),("cpu and ram","\uE9D2"),("fan control method","\uE713"),("fan curve","\uE9D2"),("fan mode","\uE7F8"),
        ("large files","\uEDA2"),("duplicate","\uE8C8"),("shred","\uE74D"),("uninstall","\uE74D"),
        ("right-click","\uE8A5"),("boot","\uE7E8"),("crash","\uE7BA"),("change history","\uE9D2"),
        ("services","\uE713"),("windows apps","\uE782"),("other apps","\uE71D"),("built-in","\uE71D"),
        ("compatib","\uE9D9"),("cooling","\uE7F8"),("usb","\uE88E"),("ssd","\uEDA2"),("camera","\uE714"),("wi-fi","\uE701"),
        ("sleep","\uE708"),("woke","\uE823"),("gaming","\uE7FC"),("shader","\uE7F4"),
        ("privacy eraser","\uE75C"),("privacy switches","\uE72E"),("log","\uE9D2"),("bandwidth","\uEC4A"),
        ("silent","\uE708"),("turbo","\uE945"),("eco","\uE945"),("balanced","\uEC4A"),("general","\uE713"),
        ("session","\uE7FC"),("hotkey","\uE765"),("recovery","\uE715"),("tweak","\uE90F"),
        ("advanced controls","\uE9E9"),("indexing","\uE721"),("background apps","\uE71D"),("recording","\uE714"),
        ("notification","\uEA8F"),("storage","\uEDA2"),("upload","\uE898"),("download","\uE896"),("traffic","\uE9D9"),
        ("stress","\uE9D9"),("temperature","\uE7A3"),("thermal","\uE7A3"),("fan","\uE7F8"),("battery","\uE83F"),("charge","\uE945"),
        ("power","\uE945"),("volt","\uE945"),("gpu","\uE7F4"),("screen","\uE7F4"),("cpu","\uE950"),("memory","\uE950"),
        ("keyboard","\uE765"),("game","\uE7FC"),("report","\uE9D9"),("speed","\uEC4A"),("performance","\uEC4A"),
        ("password","\uE8D7"),("login","\uE77B"),("lock","\uE72E"),("vault","\uE72E"),("email","\uE715"),
        ("skin","\uE790"),("theme","\uE790"),("gadget","\uE8A9"),("restore","\uE777"),("reset","\uE777"),
        ("update","\uE895"),("drive","\uEDA2"),("delete","\uE74D"),("shut","\uE823"),("vpn","\uE705"),("wireguard","\uE705"),
        ("tor ","\uE774"),("psiphon","\uE774"),("dns","\uE774"),("connection","\uE701"),("network","\uE701"),("output","\uE756"),
        ("app focus","\uE773"),("about","\uE946"),("profile","\uE77B"),("fix","\uE90F"),("manufacturer","\uE772"),
        ("apps","\uE71D"),("high","\uE706"),("medium","\uE706"),("low","\uE706"),("off","\uE711")];
    static readonly HashSet<string> WholeWord=new(StringComparer.OrdinalIgnoreCase){"low","off","high","apps","medium","eco"};
    static bool Hit(string text,string word)=>WholeWord.Contains(word)
        ?System.Text.RegularExpressions.Regex.IsMatch(text,@"\b"+System.Text.RegularExpressions.Regex.Escape(word)+@"\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase)
        :text.Contains(word,StringComparison.OrdinalIgnoreCase);
    internal static string For(string text)=>Icons.FirstOrDefault(p=>Hit(text,p.word)).glyph??"\uE713";
    public object Convert(object value,Type type,object parameter,CultureInfo culture)=>For(value?.ToString()??"");
    public object ConvertBack(object value,Type type,object parameter,CultureInfo culture)=>Binding.DoNothing;
}
