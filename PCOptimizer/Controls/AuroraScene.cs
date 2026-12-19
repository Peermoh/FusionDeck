using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PCOptimizer.Services;

namespace PCOptimizer.Controls;

public sealed class LightWave:FrameworkElement
{
    readonly DispatcherTimer timer=new(DispatcherPriority.Background);
    public bool Sky{get;set;}
    public Appearance? Preview{get;set;}
    public int? PreviewLevel{get;set;}
    public static double LastUsage;
    static long resumeAt;
    internal static void PauseForLayout()=>resumeAt=Environment.TickCount64+350;
    double phase;
    bool paused;
    public LightWave()
    {
        ClipToBounds=true;IsHitTestVisible=false;
        timer.Tick+=(_,_)=>Tick();
        Loaded+=(_,_)=>{timer.Interval=TimeSpan.FromMilliseconds(80);timer.Start();};
        Unloaded+=(_,_)=>timer.Stop();
        IsVisibleChanged+=(_,_)=>{if(IsVisible)timer.Start();else timer.Stop();};
    }
    int Level=>SystemParameters.ClientAreaAnimation?(PreviewLevel??Aurora.Level):0;
    void Tick()
    {
        if(Environment.TickCount64<resumeAt){timer.Interval=TimeSpan.FromMilliseconds(90);return;}
        var level=Level;
        bool stop=level<2||!IsVisible||Window.GetWindow(this) is {WindowState:WindowState.Minimized} or {IsVisible:false};
        timer.Interval=TimeSpan.FromMilliseconds(stop?800:level==3?42:Sky?135:75);
        if(stop){if(!paused)InvalidateVisual();paused=true;return;}
        paused=false;phase+=timer.Interval.TotalSeconds*(Preview??Aurora.Style).Speed;
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        double w=ActualWidth,h=ActualHeight;
        if(w<3||h<3)return;
        var look=Preview??Aurora.Style;
        var a=(TryFindResource("AccentBrush") as SolidColorBrush)?.Color??Colors.Aquamarine;
        var b=(TryFindResource("LabelBrush") as SolidColorBrush)?.Color??Colors.MediumPurple;
        if(Sky)
        {
            if(look.Background is "Solid" or "Photo" or "Windows wallpaper" or "Slideshow")return;
            if(look.Background=="Dusk"){a=Colors.DarkOrange;b=Colors.DeepPink;}
            if(look.Background=="Glacier"){a=Colors.Turquoise;b=Colors.DodgerBlue;}
            if(look.Background=="Nebula"){a=Colors.BlueViolet;b=Colors.Orchid;}
            dc.PushOpacity(look.Brightness/100d);
            for(int i=0;i<2;i++){
                var color=i==0?a:b;
                var brush=new RadialGradientBrush(Color.FromArgb(107,color.R,color.G,color.B),Color.FromArgb(0,color.R,color.G,color.B));
                dc.DrawEllipse(brush,null,new Point(w*(i==0?.85:.18)+w*.13*Math.Sin(phase*.23+i),h*(i==0?.19:.78)+h*.1*Math.Cos(phase*.24+i)),w*.58,h*.7);
            }
            dc.Pop();return;
        }
        int n=Level==3?23:14;
        var gradient=new LinearGradientBrush(a,b,0);
        for(int i=0;i<n;i++)
        {
            double t=(double)i/n,move=Math.Sin(phase*.82+t*2);
            var g=new StreamGeometry();
            using(var ctx=g.Open()){
                ctx.BeginFigure(new Point(-1,h*(.45+t*.46)),false,false);
                ctx.BezierTo(new Point(.21*w,h*(-.25+t*.66+move*.19)),new Point(w*.31,h*(1.35-t*.4)),new Point(w*.56,h*(.46-t*.3+move*.16)),true,true);
                ctx.BezierTo(new Point(w*.74,h*(-.1+t*.5-move*.14)),new Point(w*.87,h*(.6+move*.21)),new Point(w+2,h*(.52+t*.32)),true,true);
            }
            g.Freeze();dc.PushOpacity(.14+.5*Math.Sin(Math.PI*t));dc.DrawGeometry(null,new Pen(gradient,i==6?1.8:.9),g);dc.Pop();
        }
        if(Level>=3)for(int i=0;i<10;i++)dc.DrawEllipse(gradient,null,new Point(w*((phase*.09+i*.173)%1),h*(.5+.31*Math.Sin(phase+i))),1.5,1.5);
    }
}
public sealed class AuroraScene:Grid
{
    readonly Image image=new(){Stretch=Stretch.UniformToFill};
    readonly LightWave sky=new(){Sky=true};
    string cache="";
    int generation;
    internal Color? Sample;
    internal string Error="";
    public AuroraScene()
    {
        IsHitTestVisible=false;ClipToBounds=true;
        Children.Add(image);Children.Add(sky);
        RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
    }
    internal async Task Display(Appearance style,int index=0,int? level=null)
    {
        sky.Preview=style;sky.PreviewLevel=level;sky.InvalidateVisual();
        int attempt=++generation;
        image.Opacity=style.Brightness*.01;
        try
        {
            string path=style.Background switch{
                "Windows wallpaper"=>Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop","WallPaper","") as string??"",
                "Photo" or "Slideshow"=>style.Pictures.Length>0?style.Pictures[index%style.Pictures.Length]:"",
                _=>""};
            if(path==""){
                image.Source=null;cache="";Sample=null;
                Error=style.Background is "Photo" or "Slideshow" or "Windows wallpaper"?"Choose a readable local image.":"";
                return;
            }
            var id=path+"|"+style.Blur;
            if(cache==id&&image.Source!=null){Error="";return;}
            var decoded=await Task.Run(()=>Aurora.Decode(path,style.Blur));
            if(attempt!=generation)return;
            BitmapSource result=decoded.Image;
            if(style.Blur>0)
            {
                int w=960,h=Math.Clamp((int)(960d*result.PixelHeight/result.PixelWidth),120,1800);
                var visual=new DrawingVisual();
                using(var dc=visual.RenderOpen())dc.DrawImage(result,new Rect(-35,-35,w+70,h+70));
                visual.Effect=new BlurEffect{Radius=style.Blur*.6,KernelType=KernelType.Gaussian};
                var target=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
                target.Render(visual);target.Freeze();result=target;
            }
            image.Source=result;cache=id;Sample=decoded.Accent;Error="";
        }
        catch{if(attempt==generation){image.Source=null;Sample=null;cache="";Error="Cannot read this wallpaper. Try a local JPEG or PNG. WebP needs a Windows decoder.";}}
    }
}
