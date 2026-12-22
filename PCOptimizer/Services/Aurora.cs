using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace PCOptimizer.Services;

public sealed record Appearance
{
    public string Background {get;set;}="Aurora";
    public string[] Pictures {get;set;}=[];
    public int Blur {get;set;}=24;
    public int Brightness {get;set;}=48;
    public int Glass {get;set;}=16;
    public int Sidebar {get;set;}=15;
    public int Glow {get;set;}=45;
    public int Radius {get;set;}=17;
    public double Speed {get;set;}=1;
    public int Minutes {get;set;}=15;
    public string Font {get;set;}="";
    public string SidebarIcons {get;set;}="Medium";
    public string Layout {get;set;}="Balanced";
    public string Nav {get;set;}="Default";
    public string Accent {get;set;}="";
    public bool SampleAccent {get;set;}
    public bool Auto {get;set;}
    public string Day {get;set;}="Arctic";
    public string Night {get;set;}="Aurora";
    public bool Economy {get;set;}
    public string Icons {get;set;}="Theme";
    public void Validate()
    {
        if(Blur is <0 or >60||Brightness is <0 or >100||Glass is <0 or >100||Sidebar is <0 or >100||Glow is <0 or >100||
            Radius is <0 or >28||!double.IsFinite(Speed)||Speed is <.5 or >2||Minutes is <1 or >1440||Pictures==null||Pictures.Length>60||
            Pictures.Any(x=>!Aurora.Local(x))||Font==null||Font.Length>80||Font.IndexOfAny([':', '/', '\\','#'])>=0||
            Accent==null||Accent!=""&&!System.Text.RegularExpressions.Regex.IsMatch(Accent,@"\A#[a-fA-F0-9]{6}\z")||
            !Aurora.Backgrounds.Contains(Background)||!Aurora.Nav.Contains(Nav)||!Aurora.Names.Contains(Day)||!Aurora.Names.Contains(Night))
            throw new InvalidDataException("Unsupported appearance values or wallpaper location.");
    }
}
internal static class Aurora
{
    internal static readonly string[] Nav=["Default","Left","Right","Top","Floating"];
    internal static readonly string[] Backgrounds=["Aurora","Dusk","Glacier","Nebula","Solid","Photo","Windows wallpaper","Slideshow"];
    internal static readonly string[] Motions=["Off","Balanced","Cinematic","Minimal","Adaptive"];
    internal static Appearance Style=>AppSettings.Current.Look;
    static readonly (string Name,string Base,string Accent,string Second)[] Colors=[
        ("Aurora","#0B111E","#52E6D8","#AD96FF"),("Nebula","#140F25","#C3AAFF","#EA96D9"),
        ("Ocean","#071827","#57C9FF","#4EEBCB"),("Crimson","#1D1018","#FF7480","#FFA082"),
        ("Inferno","#1D1512","#FF985A","#F37061"),("Solar","#171710","#FFDA62","#FF905A"),
        ("Sakura","#FFF2F6","#A32969","#963FD1"),("Forest","#081B16","#61EBA5","#CAEF80"),
        ("Arctic","#F1F7FF","#125FBE","#26638C"),("Galaxy","#0B0C25","#9DA9FF","#F492FF"),
        ("Crystal","#102331","#85EBFF","#BBBCFF"),("OLED Black","#000000","#70ECBE","#81C8FF"),
        ("Cyberpunk","#150E22","#F78BE8","#54F4FF"),("Espresso","#1F1513","#ECB98F","#ED9681"),
        ("Titanium","#14171B","#BECEE3","#8EABFF"),("Windows Native","#131923","#73BCFF","#BDB2FF")];
    internal static string[] Names=>Colors.Select(x=>x.Name).ToArray();
    internal static Color Blend(Color a,Color b,double t)=>Color.FromRgb((byte)(a.R+(b.R-a.R)*t),(byte)(a.G+(b.G-a.G)*t),(byte)(a.B+(b.B-a.B)*t));
    internal static bool Light(Color a)=>a.R*.299+a.G*.587+a.B*.114>155;
    internal static bool Local(string? path)=>!string.IsNullOrWhiteSpace(path)&&path.Length<1024&&Path.IsPathFullyQualified(path)&&
        char.IsAsciiLetter(path[0])&&path[1]==':'&&!path[2..].Contains(':')&&Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp";
    internal static SkinService.Skin Palette(string name)
    {
        var p=Colors.First(x=>x.Name==name);
        Color bg=SkinService.C(p.Base),accent=SkinService.C(p.Accent),second=SkinService.C(p.Second);
        if(name=="Windows Native")
        {
            try
            {
                if(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",0) is 1)bg=SkinService.C("#F4F6FA");
                accent=SystemParameters.WindowGlassColor;
            }catch{}
        }
        bool light=Light(bg);
        Color ink=light?SkinService.C("#17243A"):SkinService.C("#EEF5FF");
        string Mix(double n)=>Blend(bg,ink,n).ToString();
        var shades=new Dictionary<string,string>{
            ["BgBrush"]=bg.ToString(),["SidebarBrush"]=Mix(.025),["CardBrush"]=Blend(bg,second,light?.065:.095).ToString(),["PanelBrush"]=Blend(bg,accent,light?.055:.075).ToString(),
            ["InputBrush"]=Mix(.025),["BorderBrush"]=Mix(.13),["TextBrush"]=ink.ToString(),["SubTextBrush"]=Mix(.68),
            ["ButtonBrush"]=Mix(.11),["ButtonHoverBrush"]=Mix(.17),["ButtonBorderBrush"]=Mix(.17),["CardHoverBrush"]=Mix(.095),
            ["SelectedBrush"]=Blend(bg,accent,.21).ToString(),["NavSelectedBrush"]=Blend(bg,accent,.16).ToString(),
            ["AccentBrush"]=accent.ToString(),["AccentLightBrush"]=Blend(accent,ink,.21).ToString(),["AccentHoverBrush"]=Blend(accent,ink,.1).ToString(),
            ["OnAccentBrush"]=Light(accent)?"#071B26":"#FFFFFF",["LabelBrush"]=second.ToString()};
        return SkinService.All[1] with{Name=name,Colors=shades,Base=light?"Light":"Dark",Window=null,Rail=null,
            Desc="Aurora collection – same layout, its own colours",Meter=SkinService.Lin(accent.ToString(),second.ToString())};
    }
    internal static string Scheduled(DateTime now)=>now.Hour is >=7 and <19?Style.Day:Style.Night;
    internal static int Level
    {
        get
        {
            var s=AppSettings.Current;
            if(!SystemParameters.ClientAreaAnimation||s.MotionMode==0)return 0;
            if(s.MotionMode==3||Style.Economy)return 1;
            if(s.MotionMode==4&&(Reports.Recording||FocusSession.Running||StressTest.Running||Busy||
                System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus!=System.Windows.Forms.PowerLineStatus.Online))return 1;
            return s.MotionMode==2?3:2;
        }
    }
    internal static bool Busy;
    internal static void Apply(ResourceDictionary resources,Appearance look,Color? sampled=null)
    {
        if(look.Font.Length>0)resources["AppFont"]=new FontFamily(look.Font);
        double size=look.SidebarIcons switch{"Compact"=>38,"Large"=>84,_=>56};
        resources["SidebarArtSize"]=size;
        resources["RailArtSize"]=Math.Min(64,size);
        resources["SurfacePadding"]=look.Layout switch{"Dense"=>new Thickness(14,10,14,10),"Spacious"=>new Thickness(30,26,30,26),_=>new Thickness(22,18,22,18)};
        resources["SurfaceEdge"]=look.Layout=="Spacious"?new Thickness(4,1,1,1):new Thickness(1);
        resources["CardRadius"]=new CornerRadius(look.Radius);
        resources["PanelRadius"]=new CornerRadius(look.Radius);
        resources["ButtonRadius"]=new CornerRadius(look.Radius*.58);
        foreach(string key in new[]{"CardBrush","PanelBrush","SidebarBrush"})
            if(resources[key] is SolidColorBrush brush)
                resources[key]=new SolidColorBrush(brush.Color){Opacity=1-(key=="SidebarBrush"?look.Sidebar:look.Glass)*.0075};
        if(look.SampleAccent&&sampled!=null||look.Accent.Length>0)
        {
            var c=look.SampleAccent&&sampled!=null?sampled.Value:SkinService.C(look.Accent);
            var ink=((SolidColorBrush)resources["TextBrush"]).Color;
            if(Light(c)!=Light(ink))c=Blend(c,ink,.55);
            resources["AccentBrush"]=new SolidColorBrush(c);
            resources["AccentLightBrush"]=new SolidColorBrush(Blend(c,ink,.15));
            resources["AccentHoverBrush"]=new SolidColorBrush(Blend(c,ink,.10));
            resources["OnAccentBrush"]=new SolidColorBrush(Light(c)?ColorsBlack:ColorsWhite);
            resources["MeterBrush"]=new LinearGradientBrush(c,((SolidColorBrush)resources["LabelBrush"]).Color,0);
        }
        EnsureEdge(resources);
    }
    /// <summary>
    /// "ControlEdgeBrush": the outline of off-switches and text boxes. Skins often make it very faint (about 1.4 : 1),
    /// so it is pushed toward the text colour until it stands out at least 3 : 1 against the card behind it.
    /// </summary>
    internal static void EnsureEdge(ResourceDictionary resources)
    {
        try
        {
            if(resources["ButtonBorderBrush"] is not SolidColorBrush edge||resources["TextBrush"] is not SolidColorBrush text)return;
            var behind=resources["CardBrush"] is SolidColorBrush card?card.Color:resources["BgBrush"] is SolidColorBrush bg?bg.Color:System.Windows.Media.Colors.Black;
            if(behind.A<255&&resources["BgBrush"] is SolidColorBrush under)behind=Blend(under.Color,Color.FromRgb(behind.R,behind.G,behind.B),behind.A/255.0);
            var c=Color.FromRgb(edge.Color.R,edge.Color.G,edge.Color.B);
            for(int i=0;i<10&&Contrast(c,behind)<3;i++)c=Blend(c,text.Color,.15);
            var brush=new SolidColorBrush(c);
            resources["ControlEdgeBrush"]=brush;
        }
        catch{}
        EnsurePopup(resources);
    }
    /// <summary>
    /// "PopupBrush": a fully opaque version of the card colour for drop-down lists, menus, tool tips and dialogs.
    /// Cards may be see-through (card transparency in Appearance, or skins with translucent cards), and a
    /// see-through drop-down lets the page behind show through the list, which makes it hard to read.
    /// "PopupBorderBrush" is its outline, strong enough to separate it from the page.
    /// </summary>
    internal static void EnsurePopup(ResourceDictionary resources)
    {
        try
        {
            var under=resources["BgBrush"] is SolidColorBrush bg?bg.Color:System.Windows.Media.Colors.Black;
            under=Color.FromRgb(under.R,under.G,under.B);
            var card=resources["CardBrush"] is SolidColorBrush cb?cb.Color:under;
            var c=Blend(under,Color.FromRgb(card.R,card.G,card.B),card.A/255.0);
            var ink=resources["TextBrush"] is SolidColorBrush t?t.Color:System.Windows.Media.Colors.White;
            // a touch lighter (dark skins) or whiter (light skins) than the card, so it floats above the page
            c=Light(c)?Blend(c,System.Windows.Media.Colors.White,.35):Blend(c,ink,.035);
            resources["PopupBrush"]=new SolidColorBrush(c);
            var edge=resources["ButtonBorderBrush"] is SolidColorBrush e?Color.FromRgb(e.Color.R,e.Color.G,e.Color.B):Blend(c,ink,.2);
            for(int i=0;i<8&&Contrast(edge,c)<1.6;i++)edge=Blend(edge,ink,.12);
            resources["PopupBorderBrush"]=new SolidColorBrush(edge);
        }
        catch{}
    }
    static double Contrast(Color a,Color b){
        static double L(Color c){static double f(byte v){double s=v/255.0;return s<=.03928?s/12.92:Math.Pow((s+.055)/1.055,2.4);}return .2126*f(c.R)+.7152*f(c.G)+.0722*f(c.B);}
        double x=L(a),y=L(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }
    static readonly Color ColorsBlack=Color.FromRgb(7,17,27),ColorsWhite=Color.FromRgb(255,255,255);
    internal static (BitmapSource Image,Color Accent) Decode(string path,int blur)
    {
        if(!Local(path))throw new IOException("Select a local JPEG, PNG, BMP or WebP image.");
        using var file=File.OpenRead(path);
        if(file.Length>64*1024*1024)throw new IOException("Use a wallpaper below 64 MB.");
        var src=new BitmapImage();
        src.BeginInit();src.StreamSource=file;src.CacheOption=BitmapCacheOption.OnLoad;src.DecodePixelWidth=blur==0?1920:Math.Clamp(3600/blur,80,1440);src.EndInit();
        if(src.PixelHeight>8192)throw new IOException("Wallpaper is too tall.");
        src.Freeze();
        var small=new TransformedBitmap(src,new ScaleTransform(24d/src.PixelWidth,24d/src.PixelHeight));
        var rgb=new FormatConvertedBitmap(small,PixelFormats.Bgra32,null,0);
        byte[] pixels=new byte[rgb.PixelWidth*rgb.PixelHeight*4];rgb.CopyPixels(pixels,rgb.PixelWidth*4,0);
        double best=-1;Color pick=SkinService.C("#52E6D8");
        for(int i=0;i<pixels.Length;i+=4){
            var c=Color.FromRgb(pixels[i+2],pixels[i+1],pixels[i]);
            var score=Math.Max(c.R,Math.Max(c.G,c.B))-Math.Min(c.R,Math.Min(c.G,c.B));
            if(score>best){best=score;pick=c;}
        }
        return (src,pick);
    }
}
