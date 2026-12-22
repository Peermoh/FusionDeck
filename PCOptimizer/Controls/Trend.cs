using System.Windows;
using System.Windows.Media;
namespace PCOptimizer.Controls;
public sealed class Trend:FrameworkElement
{
    double?[] first=[],second=[];
    double scale;
    public void Update(IEnumerable<double?> a,IEnumerable<double?> b,double ceiling=0){
        first=a.ToArray();second=b.ToArray();
        scale=ceiling>0?ceiling:Scale(first.Concat(second));
        InvalidateVisual();
    }
    /// <summary>One huge spike would flatten everything else to the bottom line; scale to the typical peak instead and let the spike touch the top.</summary>
    static double Scale(IEnumerable<double?> all)
    {
        var v=all.OfType<double>().Where(x=>x>0).Order().ToArray();
        if(v.Length==0)return 1;
        double max=v[^1],p95=v[(int)Math.Floor((v.Length-1)*0.95)];
        return Math.Max(1,max>8*p95&&p95>0?p95*1.25:max);
    }
    protected override void OnRender(DrawingContext dc){
        double w=ActualWidth-12,h=ActualHeight-12;
        if(w<=0||h<=0)return;
        var grid=new Pen(new SolidColorBrush(Color.FromArgb(55,126,148,173)),1);
        for(int i=0;i<=4;i++)dc.DrawLine(grid,new(6,6+h*i/4),new(w+6,6+h*i/4));
        void Plot(double?[] values,Brush brush){
            var pen=new Pen(brush,2);
            Point? prev=null;
            for(int i=0;i<values.Length;i++){
                if(values[i] is not double v){prev=null;continue;}
                Point pt=new(6+i*w/Math.Max(1,values.Length-1),6+h*(1-Math.Clamp(v/scale,0,1)));
                if(prev.HasValue)dc.DrawLine(pen,prev.Value,pt);
                if(values.Length<35||i==values.Length-1)dc.DrawEllipse(brush,null,pt,3,3);
                prev=pt;
            }
        }
        Plot(first,TryFindResource("AccentLightBrush") as Brush??Brushes.Teal);
        Plot(second,TryFindResource("WarnBrush") as Brush??Brushes.Orange);
    }
}